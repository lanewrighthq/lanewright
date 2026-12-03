using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Runtime.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Engine.Integration.Tests.Runtime;

public class MaintenanceTests(PostgresFixture fixture)
{
    private static readonly DateTimeOffset T0 = RuntimeHarness.StartTime;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EngineMaintenance Maintenance(RuntimeHarness h) => h.Services.GetRequiredService<EngineMaintenance>();

    private static Task<int> InsertKeyAsync(RuntimeHarness h, string key, DateTimeOffset createdAt, string tenant = "t1") =>
        h.ScalarAsync<int>(
            """
            INSERT INTO idempotency_key (tenant_id, key, instance_id, created_at)
            VALUES (@tenant, @key, @id, @createdAt) RETURNING 1
            """,
            new { tenant, key, id = Guid.NewGuid(), createdAt });

    private static Task<string?> KeysAsync(RuntimeHarness h) =>
        h.ScalarAsync<string?>("SELECT string_agg(key, ',' ORDER BY key) FROM idempotency_key");

    private static Task<long> ExistsAsync(RuntimeHarness h, string table) => h.ScalarAsync<long>(
        "SELECT count(*) FROM pg_class WHERE oid = to_regclass(@table)", new { table });

    [Fact]
    public async Task RunOnce_ensures_partitions_and_deletes_old_keys()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await InsertKeyAsync(h, "old", T0.AddHours(-25));
        await InsertKeyAsync(h, "fresh", T0.AddHours(-23));

        await Maintenance(h).RunOnceAsync(Ct);

        Assert.Equal("fresh", await KeysAsync(h));
        foreach (var month in new[] { "01", "02", "03" })
        {
            Assert.Equal(1, await ExistsAsync(h, $"history_event_y2026m{month}"));
            Assert.Equal(1, await ExistsAsync(h, $"instance_summary_y2026m{month}"));
        }

        Assert.Equal(0, await ExistsAsync(h, "history_event_y2026m04"));
    }

    [Fact]
    public async Task RunOnce_deletes_old_keys_in_batches_until_none_is_left()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture, services => services.Configure<MaintenanceOptions>(options => options.DeleteBatchSize = 2));
        for (var i = 0; i < 5; i++)
        {
            await InsertKeyAsync(h, $"k{i}", T0.AddDays(-2), i % 2 == 0 ? "t1" : "t2");
        }

        await InsertKeyAsync(h, "fresh", T0);

        await Maintenance(h).RunOnceAsync(Ct);

        Assert.Equal("fresh", await KeysAsync(h));
    }

    [Fact]
    public async Task The_key_store_deletes_at_most_one_batch_of_keys_older_than_the_cutoff()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        for (var i = 0; i < 3; i++)
        {
            await InsertKeyAsync(h, $"old{i}", T0.AddDays(-1));
        }

        await InsertKeyAsync(h, "at-cutoff", T0);
        var keys = h.Services.GetRequiredService<IdempotencyKeyStore>();

        Assert.Equal(2, await keys.DeleteOlderThanAsync(T0, 2, Ct));
        Assert.Equal(1, await keys.DeleteOlderThanAsync(T0, 2, Ct));
        Assert.Equal(0, await keys.DeleteOlderThanAsync(T0, 2, Ct));
        Assert.Equal("at-cutoff", await KeysAsync(h));
    }

    [Fact]
    public async Task RunOnce_drops_expired_partitions()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await Maintenance(h).RunOnceAsync(Ct);
        h.Time.SetUtcNow(T0.AddYears(2));

        await Maintenance(h).RunOnceAsync(Ct);

        Assert.Equal(0, await ExistsAsync(h, "history_event_y2026m01"));
        Assert.Equal(1, await ExistsAsync(h, "history_event_y2028m01"));
        var message = Assert.Single(h.Logs.Named("PartitionsDropped")).Message;
        Assert.Matches(@"^Dropped the expired partitions \w+(, \w+)+$", message);
        Assert.Contains("history_event_y2026m01", message, StringComparison.Ordinal);
    }

    // A month blocked by rows in the default partition is reported and the rest of the round still runs (F5).
    [Fact]
    public async Task RunOnce_carries_on_past_a_blocked_partition()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.ScalarAsync<int>(
            """
            INSERT INTO history_event (tenant_id, instance_id, instance_version, ordinal, kind, at)
            VALUES ('t1', @id, 1, 0, 'X', @at) RETURNING 1
            """,
            new { id = Guid.NewGuid(), at = T0.AddDays(40) });
        await InsertKeyAsync(h, "old", T0.AddHours(-25));

        await Maintenance(h).RunOnceAsync(Ct);

        Assert.Null(await KeysAsync(h));
        Assert.Equal(0, await ExistsAsync(h, "history_event_y2026m02"));
        Assert.Equal(1, await ExistsAsync(h, "history_event_y2026m03"));
        var logged = Assert.Single(h.Logs.Named("PartitionsBlocked"));
        Assert.Contains("history_event_y2026m02", logged.Exception!.Message, StringComparison.Ordinal);
    }

    // A DROP that cannot lock its table is left for the next round; the keys are still cleaned up (P15).
    [Fact]
    public async Task RunOnce_deletes_old_keys_even_when_a_drop_cannot_get_its_lock()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await Maintenance(h).RunOnceAsync(Ct);
        h.Time.SetUtcNow(T0.AddYears(2));
        await Maintenance(h).RunOnceAsync(Ct);
        await h.ScalarAsync<int>(
            """
            CREATE TABLE history_event_y2025m01 PARTITION OF history_event
            FOR VALUES FROM ('2025-01-01 00:00:00+00') TO ('2025-02-01 00:00:00+00');
            SELECT 1
            """);
        await InsertKeyAsync(h, "old", h.Time.GetUtcNow().AddDays(-3));
        await using var reading = await h.Db.OpenConnectionAsync(Ct);
        await using var transaction = await reading.BeginTransactionAsync(Ct);
        await using (var command = new Npgsql.NpgsqlCommand("SELECT count(*) FROM history_event", reading, transaction))
        {
            await command.ExecuteScalarAsync(Ct);
        }

        await Maintenance(h).RunOnceAsync(Ct);

        Assert.Null(await KeysAsync(h));
        Assert.Equal(1, await ExistsAsync(h, "history_event_y2025m01"));
        Assert.Single(h.Logs.Named("PartitionDropDeferred"));
    }

    [Fact]
    public async Task Maintenance_loop_runs_at_the_start_and_survives_a_failing_round()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture,
            services => services.Configure<MaintenanceOptions>(options => options.Interval = TimeSpan.FromMilliseconds(20)),
            realTime: true);
        // The key deletion fails until the table is back.
        await h.ScalarAsync<int>("ALTER TABLE idempotency_key RENAME COLUMN created_at TO created_at_x; SELECT 1");
        var service = ActivatorUtilities.CreateInstance<MaintenanceService>(h.Services);
        await service.StartAsync(Ct);
        await Eventually.AssertAsync(() => Task.FromResult(h.Logs.Named("MaintenanceRoundFailed").Count > 0));

        await h.ScalarAsync<int>("ALTER TABLE idempotency_key RENAME COLUMN created_at_x TO created_at; SELECT 1");
        await InsertKeyAsync(h, "old", DateTimeOffset.UtcNow.AddDays(-3));

        await Eventually.AssertAsync(async () => await KeysAsync(h) is null);
        await service.StopAsync(Ct);
        service.Dispose();
    }

    [Theory]
    [InlineData(nameof(MaintenanceOptions.Interval))]
    [InlineData(nameof(MaintenanceOptions.MonthsAhead))]
    [InlineData(nameof(MaintenanceOptions.RetentionMonths))]
    [InlineData(nameof(MaintenanceOptions.IdempotencyRetention))]
    [InlineData(nameof(MaintenanceOptions.DeleteBatchSize))]
    public async Task Every_maintenance_option_is_checked(string option)
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        var options = new MaintenanceOptions();
        switch (option)
        {
            case nameof(MaintenanceOptions.Interval): options.Interval = TimeSpan.Zero; break;
            case nameof(MaintenanceOptions.MonthsAhead): options.MonthsAhead = -1; break;
            case nameof(MaintenanceOptions.RetentionMonths): options.RetentionMonths = 0; break;
            case nameof(MaintenanceOptions.IdempotencyRetention): options.IdempotencyRetention = TimeSpan.Zero; break;
            default: options.DeleteBatchSize = 0; break;
        }

        var error = Assert.Throws<ArgumentException>(
            () => ActivatorUtilities.CreateInstance<EngineMaintenance>(h.Services, Options.Create(options)));
        Assert.Contains(option, error.Message, StringComparison.Ordinal);
    }
}
