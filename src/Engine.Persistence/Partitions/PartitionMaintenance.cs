using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace Engine.Persistence.Partitions;

/// <param name="NextMonthExists">Whether every partitioned table has its partition for the month after this one.</param>
/// <param name="DefaultHasRows">Whether a default partition holds a row, which means some month had no partition.</param>
public sealed record PartitionStatus(bool NextMonthExists, bool DefaultHasRows);

/// <summary>
/// Some monthly partitions could not be created or dropped. A partition is not created when rows of its month are
/// already in the default partition, which have to be moved out by hand, or when its table stayed locked; it is not
/// dropped when its table stayed locked. A later run tries the locked ones again. The message names the partitions
/// and why; the inner exception is the database's.
/// </summary>
public sealed class BlockedPartitionsException : InvalidOperationException
{
    public BlockedPartitionsException()
    {
    }

    public BlockedPartitionsException(string message)
        : base(message)
    {
    }

    public BlockedPartitionsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The monthly partitions of the history and the instance summaries, bounded by UTC months. A row of a month without
/// a partition goes to the table's default partition, so writing never fails for a missing one.
/// </summary>
/// <remarks>
/// This is the only class that builds table names into SQL, and only from the two table names and from the numbers
/// of a year and a month. Every call that changes partitions holds the advisory lock <see cref="AdvisoryLockKey"/>,
/// so the maintenance of several nodes takes its turns.
/// </remarks>
public sealed class PartitionMaintenance(NpgsqlDataSource dataSource)
{
    /// <summary>The PostgreSQL advisory lock that one partition change at a time holds.</summary>
    public const long AdvisoryLockKey = 724_002;

    private const string DefaultSuffix = "_default";

    private const string LockTimeoutSql = "SET LOCAL lock_timeout = '500ms'";

    /// <summary>The tables partitioned by month.</summary>
    public static readonly IReadOnlyList<string> Tables = ["history_event", "instance_summary"];

    /// <summary>The name of the table's partition for a month, such as <c>history_event_y2026m11</c>.</summary>
    /// <exception cref="ArgumentException">The table is not partitioned by month, or there is no such month.</exception>
    public static string PartitionName(string table, int year, int month)
    {
        if (!Tables.Contains(table))
        {
            throw new ArgumentException($"'{table}' is not a table partitioned by month.", nameof(table));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(year, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, 9999);
        ArgumentOutOfRangeException.ThrowIfLessThan(month, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(month, 12);
        return string.Create(CultureInfo.InvariantCulture, $"{table}_y{year:0000}m{month:00}");
    }

    /// <summary>
    /// Makes sure every table has the partitions of the current month and of the <paramref name="monthsAhead"/>
    /// months after it. Each is created on its own, so that one that cannot be does not keep the others away.
    /// Creating one waits at most half a second for its table, so that no writer queues behind the wait for long.
    /// </summary>
    /// <exception cref="BlockedPartitionsException">
    /// Some partitions could not be created; it names them and why. The others were created.
    /// </exception>
    public async Task EnsureAsync(DateTimeOffset now, int monthsAhead, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(monthsAhead);

        var first = MonthOf(now);
        var blocked = new List<string>();
        PostgresException? lastRefusal = null;
        await using var session = await BeginLockedAsync(ct);
        var (connection, transaction) = (session.Connection, session.Transaction);
        foreach (var table in Tables)
        {
            for (var ahead = 0; ahead <= monthsAhead; ahead++)
            {
                var month = first.AddMonths(ahead);
                var name = PartitionName(table, month.Year, month.Month);
                await transaction.SaveAsync("partition", ct);
                try
                {
                    await ExecuteAsync(connection, transaction, CreateSql(table, name, month), ct);
                    await transaction.ReleaseAsync("partition", ct);
                }
                catch (PostgresException refusal) when (refusal.SqlState
                    is PostgresErrorCodes.CheckViolation or PostgresErrorCodes.LockNotAvailable)
                {
                    // A row of this month is in the default partition, which PostgreSQL will not take it out of; or
                    // a transaction holds the table.
                    await transaction.RollbackAsync("partition", ct);
                    blocked.Add(refusal.SqlState == PostgresErrorCodes.CheckViolation
                        ? $"{name} (rows of its month are in the default partition)"
                        : $"{name} (its table stayed locked)");
                    lastRefusal = refusal;
                }
            }
        }

        await transaction.CommitAsync(ct);
        if (lastRefusal is not null)
        {
            throw new BlockedPartitionsException(
                $"These partitions could not be created: {string.Join(", ", blocked)}.", lastRefusal);
        }
    }

    /// <summary>
    /// Drops the monthly partitions of months before the current month minus <paramref name="retentionMonths"/>; the
    /// default partitions are never dropped. A partition that cannot be locked within half a second is not waited
    /// for: nothing is dropped, and a later call tries again.
    /// </summary>
    /// <returns>The names of the partitions dropped.</returns>
    /// <exception cref="BlockedPartitionsException">A table stayed locked; nothing was dropped.</exception>
    public async Task<IReadOnlyList<string>> DropExpiredAsync(
        DateTimeOffset now, int retentionMonths, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(retentionMonths);

        var cutoff = MonthOf(now).AddMonths(-retentionMonths);
        var dropped = new List<string>();
        await using var session = await BeginLockedAsync(ct);
        var (connection, transaction) = (session.Connection, session.Transaction);
        foreach (var table in Tables)
        {
            foreach (var partition in await PartitionsOfAsync(connection, transaction, table, ct))
            {
                if (MonthOfPartition(table, partition) is { } month && month < cutoff)
                {
                    try
                    {
                        // The name is one of the form PartitionName makes, matched whole.
                        await ExecuteAsync(connection, transaction, $"DROP TABLE {partition}", ct);
                    }
                    catch (PostgresException locked) when (locked.SqlState == PostgresErrorCodes.LockNotAvailable)
                    {
                        // The transaction is aborted and rolls back: nothing was dropped, not even the partitions before this one.
                        throw new BlockedPartitionsException(
                            $"The expired partition {partition} could not be dropped: its table stayed locked.", locked);
                    }

                    dropped.Add(partition);
                }
            }
        }

        await transaction.CommitAsync(ct);
        return dropped;
    }

    /// <summary>What a health check needs to know: is next month ready, and has anything missed its partition.</summary>
    public async Task<PartitionStatus> GetStatusAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var next = MonthOf(now).AddMonths(1);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var nextMonthExists = true;
        foreach (var table in Tables)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_inherits WHERE inhrelid = to_regclass($1) AND inhparent = to_regclass($2)",
                connection);
            command.Parameters.Add(Pg.Text(PartitionName(table, next.Year, next.Month)));
            command.Parameters.Add(Pg.Text(table));
            nextMonthExists &= (long)(await command.ExecuteScalarAsync(ct))! == 1;
        }

        // Across tenants, as maintenance is (F20).
        var anyDefaultRow = string.Join(" OR ", Tables.Select(table => $"EXISTS (SELECT 1 FROM {table}{DefaultSuffix})"));
        await using var defaults = new NpgsqlCommand($"SELECT {anyDefaultRow}", connection);
        return new PartitionStatus(nextMonthExists, (bool)(await defaults.ExecuteScalarAsync(ct))!);
    }

    // The first instant of the UTC month the time is in.
    private static DateTimeOffset MonthOf(DateTimeOffset time)
    {
        var utc = Pg.Utc(time);
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    // The month a partition of the table is named for, or null if its name is not of the form of a monthly one.
    private static DateTimeOffset? MonthOfPartition(string table, string partition)
    {
        var match = Regex.Match(partition, $"^{table}_y([0-9]{{4}})m(0[1-9]|1[0-2])$", RegexOptions.CultureInvariant);
        return match.Success
            ? new DateTimeOffset(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                1, 0, 0, 0, TimeSpan.Zero)
            : null;
    }

    // The bounds are written with their offset, so the session's time zone plays no part.
    private static string CreateSql(string table, string name, DateTimeOffset month) => string.Create(
        CultureInfo.InvariantCulture,
        $"CREATE TABLE IF NOT EXISTS {name} PARTITION OF {table} FOR VALUES "
        + $"FROM ('{month:yyyy-MM-dd} 00:00:00+00') TO ('{month.AddMonths(1):yyyy-MM-dd} 00:00:00+00')");

    // A transaction that holds the maintenance lock, and then waits at most half a second for any table lock. The
    // timeout comes after the advisory lock, which another node's maintenance may hold for longer than that.
    private async Task<LockedSession> BeginLockedAsync(CancellationToken ct)
    {
        var connection = await dataSource.OpenConnectionAsync(ct);
        try
        {
            var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await LockAsync(connection, transaction, ct);
            await ExecuteAsync(connection, transaction, LockTimeoutSql, ct);
            return new LockedSession(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", connection, transaction);
        command.Parameters.Add(Pg.Bigint(AdvisoryLockKey));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<string>> PartitionsOfAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string table, CancellationToken ct) =>
        (await Pg.QueryAsync<string>(connection, new CommandDefinition(
            """
            SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = to_regclass(@table)
            ORDER BY c.relname
            """,
            new { table },
            transaction,
            cancellationToken: ct))).AsList();

    // The connection and its transaction; the transaction is rolled back unless it was committed.
    private sealed class LockedSession(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection { get; } = connection;

        public NpgsqlTransaction Transaction { get; } = transaction;

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
