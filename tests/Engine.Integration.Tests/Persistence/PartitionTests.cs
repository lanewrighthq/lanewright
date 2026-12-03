using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Partitions;
using Npgsql;

namespace Engine.Integration.Tests.Persistence;

public class PartitionTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private PartitionMaintenance? _partitions;

    private PartitionMaintenance Partitions => _partitions ??= new PartitionMaintenance(Db);

    // The partitions of the table, by name, as the catalog lists them.
    private Task<IReadOnlyList<string>> ChildrenAsync(string table) => QueryAsync<string>(
        """
        SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
        WHERE i.inhparent = to_regclass(@table) ORDER BY c.relname
        """,
        new { table });

    private Task<int> InsertHistoryAsync(DateTimeOffset at, int ordinal = 0) => ScalarAsync<int>(
        """
        INSERT INTO history_event (tenant_id, instance_id, instance_version, ordinal, kind, at)
        VALUES ('t1', @id, 1, @ordinal, 'X', @at) RETURNING 1
        """,
        new { id = Guid.NewGuid(), ordinal, at });

    private Task<IReadOnlyList<string>> PartitionsOfHistoryRowsAsync() => QueryAsync<string>(
        "SELECT tableoid::regclass::text FROM history_event ORDER BY at, ordinal");

    private static string[] Expected(string table, params (int Year, int Month)[] months) =>
        [.. months.Select(month => PartitionMaintenance.PartitionName(table, month.Year, month.Month)), table + "_default"];

    [Fact]
    public void Partition_names_carry_the_year_and_month()
    {
        Assert.Equal("history_event_y2026m11", PartitionMaintenance.PartitionName("history_event", 2026, 11));
        Assert.Equal("instance_summary_y2027m01", PartitionMaintenance.PartitionName("instance_summary", 2027, 1));
        Assert.Equal(["history_event", "instance_summary"], PartitionMaintenance.Tables);
    }

    [Theory]
    [InlineData("job", 2026, 1)]
    [InlineData("history_event; DROP TABLE job", 2026, 1)]
    [InlineData("history_event", 2026, 0)]
    [InlineData("history_event", 2026, 13)]
    public void A_name_is_built_only_for_a_partitioned_table_and_a_real_month(string table, int year, int month) =>
        Assert.ThrowsAny<ArgumentException>(() => PartitionMaintenance.PartitionName(table, year, month));

    [Fact]
    public async Task Ensure_creates_the_current_month_and_the_months_ahead()
    {
        await Partitions.EnsureAsync(Now, 2, Ct);

        foreach (var table in PartitionMaintenance.Tables)
        {
            Assert.Equal(Expected(table, (2026, 11), (2026, 12), (2027, 1)).Order(), await ChildrenAsync(table));
        }

        await Partitions.EnsureAsync(Now, 2, Ct);
        await InsertHistoryAsync(new DateTimeOffset(2026, 11, 30, 23, 59, 59, TimeSpan.Zero));
        await InsertHistoryAsync(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1);

        Assert.Equal(["history_event_y2026m11", "history_event_y2026m12"], await PartitionsOfHistoryRowsAsync());
    }

    // A month is the UTC month, whatever the offset of the clock or the database's time zone.
    [Fact]
    public async Task Partition_bounds_are_utc_months()
    {
        await ScalarAsync<int>("""
            DO $$ BEGIN EXECUTE format('ALTER DATABASE %I SET timezone = %L', current_database(), 'Europe/Istanbul'); END $$;
            SELECT 1
            """);
        Db.Clear();

        // 1 December 02:00 in Istanbul is still November in UTC.
        await Partitions.EnsureAsync(new DateTimeOffset(2026, 12, 1, 2, 0, 0, TimeSpan.FromHours(3)), 0, Ct);

        Assert.Equal(Expected("history_event", (2026, 11)).Order(), await ChildrenAsync("history_event"));
        await InsertHistoryAsync(new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero));
        await InsertHistoryAsync(new DateTimeOffset(2026, 10, 31, 23, 30, 0, TimeSpan.Zero), 1);
        Assert.Equal(["history_event_default", "history_event_y2026m11"], await PartitionsOfHistoryRowsAsync());
    }

    // The maintenance of every hour finds the partitions there: it must not take the table locks that would queue
    // the commands writing summaries and history behind it.
    [Fact]
    public async Task Ensure_of_existing_partitions_does_not_wait_for_writers()
    {
        await Partitions.EnsureAsync(Now, 2, Ct);
        await using var writing = await Db.OpenConnectionAsync(Ct);
        await using var transaction = await writing.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO history_event (tenant_id, instance_id, instance_version, ordinal, kind, at)
            VALUES ('t1', gen_random_uuid(), 1, 0, 'X', @at);
            INSERT INTO instance_summary (tenant_id, id, definition_id, status, started_at, ended_at)
            VALUES ('t1', gen_random_uuid(), gen_random_uuid(), 'Completed', @at, @at)
            """,
            writing,
            transaction))
        {
            command.Parameters.AddWithValue("at", Now);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Partitions.EnsureAsync(Now, 2, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // Creating a partition needs a strong lock on the table: behind a long transaction it gives up after half a
    // second, so the writers that would queue behind it are not held up (P15).
    [Fact]
    public async Task A_partition_that_cannot_be_locked_is_skipped_and_created_later()
    {
        await using (var writing = await Db.OpenConnectionAsync(Ct))
        {
            await using var transaction = await writing.BeginTransactionAsync(Ct);
            await using (var command = new NpgsqlCommand("LOCK TABLE history_event IN ROW EXCLUSIVE MODE", writing, transaction))
            {
                await command.ExecuteNonQueryAsync(Ct);
            }

            var error = await Assert.ThrowsAnyAsync<BlockedPartitionsException>(
                () => Partitions.EnsureAsync(Now, 1, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct));

            Assert.Contains("history_event_y2026m11", error.Message, StringComparison.Ordinal);
            Assert.Contains("history_event_y2026m12", error.Message, StringComparison.Ordinal);
            Assert.Equal(["history_event_default"], await ChildrenAsync("history_event"));
            Assert.Equal(Expected("instance_summary", (2026, 11), (2026, 12)).Order(), await ChildrenAsync("instance_summary"));
        }

        await Partitions.EnsureAsync(Now, 1, Ct);
        Assert.Equal(Expected("history_event", (2026, 11), (2026, 12)).Order(), await ChildrenAsync("history_event"));
    }

    [Fact]
    public async Task Drop_expired_keeps_twelve_full_months()
    {
        foreach (var month in new[] { 10, 12 })
        {
            await Partitions.EnsureAsync(new DateTimeOffset(2025, month, 15, 0, 0, 0, TimeSpan.Zero), 2, Ct);
        }

        await Partitions.EnsureAsync(new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.Zero), 2, Ct);

        var dropped = await Partitions.DropExpiredAsync(new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), 12, Ct);

        Assert.Equal(
            [
                "history_event_y2025m10", "history_event_y2025m11", "history_event_y2025m12",
                "instance_summary_y2025m10", "instance_summary_y2025m11", "instance_summary_y2025m12",
            ],
            dropped.Order());
        var history = await ChildrenAsync("history_event");
        Assert.Equal(
            Expected("history_event", (2026, 1), (2026, 2), (2026, 3), (2026, 4)).Order(),
            history);
        Assert.Contains("instance_summary_default", await ChildrenAsync("instance_summary"));
        Assert.Empty(await Partitions.DropExpiredAsync(new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), 12, Ct));
    }

    [Fact]
    public async Task Drop_never_touches_the_default_or_a_table_of_another_name()
    {
        await ScalarAsync<int>("""
            CREATE TABLE history_event_y1999archive PARTITION OF history_event
            FOR VALUES FROM ('1999-01-01 00:00:00+00') TO ('1999-02-01 00:00:00+00');
            SELECT 1
            """);

        var dropped = await Partitions.DropExpiredAsync(new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero), 1, Ct);

        Assert.Empty(dropped);
        Assert.Equal(["history_event_default", "history_event_y1999archive"], await ChildrenAsync("history_event"));
    }

    // A lock that is held keeps the DROP waiting for only half a second; the caller tries again later.
    [Fact]
    public async Task Drop_gives_up_when_the_table_is_locked()
    {
        await Partitions.EnsureAsync(new DateTimeOffset(2025, 1, 15, 0, 0, 0, TimeSpan.Zero), 0, Ct);
        await using var reading = await Db.OpenConnectionAsync(Ct);
        await using var transaction = await reading.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("SELECT count(*) FROM history_event", reading, transaction))
        {
            await command.ExecuteScalarAsync(Ct);
        }

        var error = await Assert.ThrowsAsync<BlockedPartitionsException>(
            () => Partitions.DropExpiredAsync(new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), 12, Ct));

        Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        Assert.Contains("history_event_y2025m01", error.Message, StringComparison.Ordinal);
        await transaction.RollbackAsync(Ct);
        Assert.Contains("history_event_y2025m01", await ChildrenAsync("history_event"));
        Assert.Equal(
            2, (await Partitions.DropExpiredAsync(new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), 12, Ct)).Count);
    }

    [Fact]
    public async Task Concurrent_maintenance_runs_do_not_fail()
    {
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await Partitions.EnsureAsync(Now, 2, Ct);
            await Partitions.DropExpiredAsync(Now, 12, Ct);
        }, Ct)));

        foreach (var table in PartitionMaintenance.Tables)
        {
            Assert.Equal(Expected(table, (2026, 11), (2026, 12), (2027, 1)).Order(), await ChildrenAsync(table));
        }
    }

    // A row in the default partition keeps its month's partition from being created; the others still are.
    [Fact]
    public async Task A_month_blocked_by_rows_in_default_is_skipped_and_the_others_are_created()
    {
        await InsertHistoryAsync(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Partitions.EnsureAsync(Now, 2, Ct));

        Assert.Contains("history_event_y2026m12", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("instance_summary_y2026m12", error.Message, StringComparison.Ordinal);
        Assert.Equal(Expected("history_event", (2026, 11), (2027, 1)).Order(), await ChildrenAsync("history_event"));
        Assert.Equal(
            Expected("instance_summary", (2026, 11), (2026, 12), (2027, 1)).Order(), await ChildrenAsync("instance_summary"));
        Assert.Equal(["history_event_default"], await PartitionsOfHistoryRowsAsync());
    }

    [Fact]
    public async Task Status_reports_missing_next_month_and_rows_in_default()
    {
        Assert.Equal(new PartitionStatus(false, false), await Partitions.GetStatusAsync(Now, Ct));

        await Partitions.EnsureAsync(Now, 2, Ct);
        Assert.Equal(new PartitionStatus(true, false), await Partitions.GetStatusAsync(Now, Ct));

        await InsertHistoryAsync(new DateTimeOffset(2031, 5, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(new PartitionStatus(true, true), await Partitions.GetStatusAsync(Now, Ct));
    }

    [Fact]
    public async Task Status_needs_the_next_month_of_every_partitioned_table_and_sees_both_defaults()
    {
        await Partitions.EnsureAsync(Now, 2, Ct);
        await ScalarAsync<int>("DROP TABLE instance_summary_y2026m12; SELECT 1");
        await ScalarAsync<int>(
            """
            INSERT INTO instance_summary (tenant_id, id, definition_id, status, started_at, ended_at)
            VALUES ('t1', @id, @id, 'Completed', @at, @at) RETURNING 1
            """,
            new { id = Guid.NewGuid(), at = new DateTimeOffset(2031, 5, 10, 0, 0, 0, TimeSpan.Zero) });

        Assert.Equal(new PartitionStatus(false, true), await Partitions.GetStatusAsync(Now, Ct));
    }
}
