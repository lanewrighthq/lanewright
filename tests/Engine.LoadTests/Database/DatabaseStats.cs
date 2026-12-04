using Engine.LoadTests.Results;
using Npgsql;

namespace Engine.LoadTests.Database;

internal sealed record StatementRow(long QueryId, string Query, long Calls, double TotalMs, long Rows, double WalBytes);

internal sealed record WalRow(long Records, long FullPageImages, double Bytes);

internal sealed record WalIoRow(long Writes, double WriteMs, long Syncs, double SyncMs);

internal sealed record CheckpointRow(long Timed, long Requested, double WriteMs, double SyncMs);

internal sealed record DatabaseRow(long Commits, long Rollbacks, long BlocksRead, long BlocksHit, long Deadlocks, long TempBytes);

/// <summary>The statistics of one table with its partitions summed under its name (J4).</summary>
internal sealed record TableRow(
    string Name, long Inserts, long Updates, long HotUpdates, long Deletes, long LiveRows, long DeadRows, long TotalBytes, long IndexBytes);

/// <summary>The cheap numbers of the timeline: one query.</summary>
internal sealed record DbSample(long WalBytes, long DeadRows, long OutboxInserts, long OutboxDeletes, long OutboxLive, int SessionsWaiting);

/// <param name="Statements">The statements of the database; <c>null</c> when <c>pg_stat_statements</c> is not installed here.</param>
internal sealed record DbSnapshot(
    DateTimeOffset At,
    IReadOnlyList<StatementRow>? Statements,
    WalRow Wal,
    WalIoRow WalIo,
    CheckpointRow Checkpoints,
    DatabaseRow Database,
    IReadOnlyList<TableRow> Tables)
{
    /// <summary>A snapshot of nothing: the edge of a window whose statistics could not be read at all.</summary>
    public static DbSnapshot Empty(DateTimeOffset at) =>
        new(at, null, new WalRow(0, 0, 0), new WalIoRow(0, 0, 0, 0), new CheckpointRow(0, 0, 0, 0), new DatabaseRow(0, 0, 0, 0, 0, 0), []);
}

internal sealed record StatementDelta(string Query, long Calls, double TotalMs, double MeanMs, long Rows, double WalBytes);

internal sealed record TableDelta(
    string Name,
    long Inserts,
    long Updates,
    long HotUpdates,
    long Deletes,
    long LiveRows,
    long DeadRows,
    long TotalBytesBefore,
    long TotalBytesAfter,
    long IndexBytesBefore,
    long IndexBytesAfter)
{
    /// <summary>The share of the updates that were HOT (no index entry): 1 is the best a table can do.</summary>
    public double HotRatio => Updates == 0 ? 0 : (double)HotUpdates / Updates;
}

/// <summary>What the database did between two snapshots, in total and per applied command. A number that needs the extension is <c>null</c> without it.</summary>
internal sealed record DbDelta(
    long Commands,
    IReadOnlyList<StatementDelta>? Statements,
    IReadOnlyList<StatementDelta>? ResetStatements,
    double? StatementsPerCommand,
    double? ResetStatementsPerCommand,
    double WalBytes,
    double? WalBytesPerCommand,
    long WalRecords,
    long WalFullPageImages,
    double? RowsWrittenPerCommand,
    IReadOnlyList<TableDelta> Tables,
    long Commits,
    long Rollbacks,
    long Deadlocks,
    long BlocksRead,
    long BlocksHit,
    double WalWriteMs,
    double WalSyncMs,
    long CheckpointsTimed,
    long CheckpointsRequested);

/// <summary>
/// Reads the server's statistics views and diffs two reads. Nothing is reset on the server: a second run, or someone else, can read
/// the same views. One connection at a time, from the tool's own named data source (J17).
/// </summary>
internal sealed class DatabaseStats(NpgsqlDataSource stats)
{
    // PostgreSQL's "the extension is created but not preloaded": the view exists and cannot be read.
    private const string ObjectNotInPrerequisiteState = "55000";

    private static readonly HashSet<string> OwnTexts = [.. StatSql.OwnStatements.Select(Normalize)];
    private static readonly HashSet<string> ResetTexts = [.. StatSql.ResetStatementTexts.Select(Normalize)];

    public async Task<DbSnapshot> SnapshotAsync(CancellationToken ct) => new(
        DateTimeOffset.UtcNow,
        await StatementsAsync(ct),
        (await QueryAsync(StatSql.Wal, [], row => new WalRow(row.GetInt64(0), row.GetInt64(1), row.GetDouble(2)), ct)).Single(),
        (await QueryAsync(StatSql.WalIo, [], row => new WalIoRow(row.GetInt64(0), row.GetDouble(1), row.GetInt64(2), row.GetDouble(3)), ct)).Single(),
        (await QueryAsync(StatSql.Checkpoints, [], row => new CheckpointRow(row.GetInt64(0), row.GetInt64(1), row.GetDouble(2), row.GetDouble(3)), ct)).Single(),
        (await QueryAsync(
            StatSql.DatabaseCounters,
            [],
            row => new DatabaseRow(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4), row.GetInt64(5)),
            ct)).Single(),
        await QueryAsync(
            StatSql.Tables,
            [new NpgsqlParameter<string[]> { TypedValue = StatSql.ReportedTables }],
            row => new TableRow(
                row.GetString(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4), row.GetInt64(5), row.GetInt64(6), row.GetInt64(7), row.GetInt64(8)),
            ct));

    /// <summary>The cheap numbers of one timeline point.</summary>
    public async Task<DbSample> SampleAsync(CancellationToken ct) => (await QueryAsync(
        StatSql.Sample,
        [new NpgsqlParameter<string[]> { TypedValue = StatSql.ChurnedTables }],
        row => new DbSample(row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4), row.GetInt32(5)),
        ct)).Single();

    /// <returns>Whether <c>pg_stat_statements</c> is installed in this database.</returns>
    public async Task<bool> StatementsInstalledAsync(CancellationToken ct) =>
        (await QueryAsync(StatSql.StatementsInstalled, [], row => row.GetBoolean(0), ct)).Single();

    /// <returns>The settings the server reports, by name, for the ones this server has.</returns>
    public async Task<IReadOnlyDictionary<string, string>> SettingsAsync(CancellationToken ct) =>
        (await QueryAsync(
            StatSql.ServerSettings,
            [new NpgsqlParameter<string[]> { TypedValue = StatSql.ReportedSettings }],
            row => (Name: row.GetString(0), Value: row.GetString(1)),
            ct)).ToDictionary(setting => setting.Name, setting => setting.Value);

    /// <param name="commands">The commands applied between the snapshots, by the nodes' own counters.</param>
    public static DbDelta Diff(DbSnapshot before, DbSnapshot after, long commands)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var tables = after.Tables.Select(table => Delta(table, before.Tables.FirstOrDefault(other => other.Name == table.Name))).ToList();
        var rowsWritten = tables.Where(table => StatSql.CommandTables.Contains(table.Name)).Sum(table => table.Inserts + table.Updates + table.Deletes);
        var wal = after.Wal.Bytes - before.Wal.Bytes;
        var statements = StatementDeltas(before.Statements, after.Statements);
        var engine = statements?.Where(row => !IsReset(row.Query) && !IsOwn(row.Query)).ToList();
        var reset = statements?.Where(row => IsReset(row.Query)).ToList();
        return new DbDelta(
            commands,
            engine?.OrderByDescending(row => row.TotalMs).Take(RunRules.StatementCount).ToList(),
            reset,
            PerCommand(engine?.Sum(row => row.Calls), commands),
            PerCommand(reset?.Sum(row => row.Calls), commands),
            wal,
            PerCommand(wal, commands),
            after.Wal.Records - before.Wal.Records,
            after.Wal.FullPageImages - before.Wal.FullPageImages,
            PerCommand(rowsWritten, commands),
            tables,
            after.Database.Commits - before.Database.Commits,
            after.Database.Rollbacks - before.Database.Rollbacks,
            after.Database.Deadlocks - before.Database.Deadlocks,
            after.Database.BlocksRead - before.Database.BlocksRead,
            after.Database.BlocksHit - before.Database.BlocksHit,
            after.WalIo.WriteMs - before.WalIo.WriteMs,
            after.WalIo.SyncMs - before.WalIo.SyncMs,
            after.Checkpoints.Timed - before.Checkpoints.Timed,
            after.Checkpoints.Requested - before.Checkpoints.Requested);
    }

    private static double? PerCommand(double? total, long commands) => total is { } value && commands > 0 ? value / commands : null;

    private static TableDelta Delta(TableRow after, TableRow? before) => new(
        after.Name,
        after.Inserts - (before?.Inserts ?? 0),
        after.Updates - (before?.Updates ?? 0),
        after.HotUpdates - (before?.HotUpdates ?? 0),
        after.Deletes - (before?.Deletes ?? 0),
        after.LiveRows,
        after.DeadRows,
        before?.TotalBytes ?? 0,
        after.TotalBytes,
        before?.IndexBytes ?? 0,
        after.IndexBytes);

    private static List<StatementDelta>? StatementDeltas(IReadOnlyList<StatementRow>? before, IReadOnlyList<StatementRow>? after)
    {
        if (before is null || after is null)
        {
            return null;
        }

        var earlier = before.ToDictionary(row => (row.QueryId, row.Query));
        return
        [
            .. after
                .Select(row =>
                {
                    earlier.TryGetValue((row.QueryId, row.Query), out var was);
                    var calls = row.Calls - (was?.Calls ?? 0);
                    var total = row.TotalMs - (was?.TotalMs ?? 0);
                    return new StatementDelta(row.Query, calls, total, calls > 0 ? total / calls : 0, row.Rows - (was?.Rows ?? 0), row.WalBytes - (was?.WalBytes ?? 0));
                })
                .Where(row => row.Calls > 0),
        ];
    }

    private static bool IsReset(string query) => ResetTexts.Contains(Normalize(query));

    private static bool IsOwn(string query) => OwnTexts.Contains(Normalize(query));

    // The server stores the text as it was sent: compare without the white space and the closing semicolon.
    private static string Normalize(string query) => QueryText.OneLine(query).TrimEnd(';').Trim().ToUpperInvariant();

    private async Task<IReadOnlyList<StatementRow>?> StatementsAsync(CancellationToken ct)
    {
        if (!await StatementsInstalledAsync(ct))
        {
            return null;
        }

        try
        {
            return await QueryAsync(
                StatSql.Statements,
                [],
                row => new StatementRow(row.GetInt64(0), row.GetString(1), row.GetInt64(2), row.GetDouble(3), row.GetInt64(4), row.IsDBNull(5) ? 0 : row.GetDouble(5)),
                ct);
        }
        catch (PostgresException failure) when (failure.SqlState == ObjectNotInPrerequisiteState)
        {
            // The extension is created and the library is not preloaded: the same as not installed.
            return null;
        }
    }

    private Task<IReadOnlyList<T>> QueryAsync<T>(string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read, CancellationToken ct) =>
        StatQuery.RowsAsync(stats, sql, parameters, read, ct);
}
