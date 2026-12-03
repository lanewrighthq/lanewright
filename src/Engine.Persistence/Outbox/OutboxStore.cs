using System.Data;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Engine.Persistence.Outbox;

/// <summary>The history rows waiting in the outbox.</summary>
/// <param name="Rows">How many there are, counted up to 10 000.</param>
/// <param name="OldestAge">How long the oldest of those counted has waited; <c>null</c> if there is none.</param>
public sealed record OutboxBacklog(long Rows, TimeSpan? OldestAge);

/// <summary>What one round of dispatching did.</summary>
/// <param name="Rows">The outbox rows it took, those set aside included.</param>
/// <param name="Events">The history events it wrote.</param>
/// <param name="SetAside">
/// The rows that stay in the outbox under another kind: those whose content could not be read, and those the history
/// refused (<see cref="Failed"/>).
/// </param>
public sealed record DispatchResult(int Rows, int Events, int SetAside)
{
    /// <summary>The rows set aside as <see cref="OutboxStore.FailedKind"/>, with why the history refused each.</summary>
    public IReadOnlyList<FailedOutboxRow> Failed { get; init; } = [];
}

/// <summary>A row whose events could not be written.</summary>
/// <param name="Id">The id of the row as it was set aside.</param>
public sealed record FailedOutboxRow(long Id, string TenantId, Exception Failure);

/// <summary>
/// The history waiting in the outbox, moved into <c>history_event</c> a batch at a time. The outbox and the history
/// of one batch change in one transaction, so every event is written exactly once: a batch that fails leaves the
/// outbox as it was.
/// </summary>
/// <remarks>
/// If the history refuses what a batch holds (an error about the data, such as a broken constraint), the batch is
/// done again with its rows written one at a time, and only the refused rows are set aside: one bad row does not
/// hold up the history of every tenant. Any other failure (the database away, a lock, a table not as expected) is
/// no row's fault, and leaves the whole batch for later.
/// </remarks>
public sealed class OutboxStore(NpgsqlDataSource dataSource)
{
    /// <summary>The kind of an outbox row whose content could not be read. It stays for a person to look at.</summary>
    public const string SetAsideKind = "history_unreadable";

    /// <summary>The kind of an outbox row whose events the history refused. It stays for a person to look at.</summary>
    public const string FailedKind = "history_failed";

    /// <summary>Adds an outbox row: tenant <c>$1</c>, kind <c>$2</c>, payload <c>$3</c>, created at <c>$4</c>.</summary>
    internal const string InsertSql = "INSERT INTO outbox (tenant_id, kind, payload, created_at) VALUES ($1, $2, $3, $4)";

    private const int BacklogCountLimit = 10_000;

    // The rows are chosen once, in the order they were written, and locked: another dispatcher skips them. A CTE the
    // planner may not run again, where a subquery could be and take more rows than the limit.
    private const string TakeSql = """
        WITH taken AS MATERIALIZED (
            SELECT id FROM outbox WHERE kind = $1 ORDER BY id LIMIT $2 FOR UPDATE SKIP LOCKED)
        DELETE FROM outbox o USING taken WHERE o.id = taken.id
        RETURNING o.id, o.tenant_id, o.payload, o.created_at
        """;

    private const string CopySql = """
        COPY history_event (tenant_id, instance_id, instance_version, ordinal, kind, element_id, token_id, at, data)
        FROM STDIN (FORMAT BINARY)
        """;

    // One of the scans across tenants: maintenance and monitoring (F20). Rows set aside wait for no one.
    private const string BacklogSql = """
        SELECT count(*), min(created_at)
        FROM (SELECT created_at FROM outbox WHERE kind = $1 ORDER BY id LIMIT $2) AS waiting
        """;

    /// <summary>
    /// Moves up to <paramref name="batchSize"/> of the oldest history rows into the history. The rows that cannot be
    /// read are re-inserted as <see cref="SetAsideKind"/>, those the history refuses as <see cref="FailedKind"/>.
    /// All or nothing.
    /// </summary>
    public async Task<DispatchResult> DispatchHistoryAsync(int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        try
        {
            return await DispatchAsync(batchSize, rowByRow: false, ct);
        }
        catch (PostgresException refusal) when (IsAboutTheData(refusal))
        {
            return await DispatchAsync(batchSize, rowByRow: true, ct);
        }
    }

    private async Task<DispatchResult> DispatchAsync(int batchSize, bool rowByRow, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var taken = await TakeAsync(connection, transaction, batchSize, ct);
        if (taken.Count == 0)
        {
            return new DispatchResult(0, 0, 0);
        }

        var readable = new List<(TakenRow Row, IReadOnlyList<HistoryEntry> Events)>();
        var unreadable = new List<TakenRow>();
        foreach (var row in taken)
        {
            try
            {
                readable.Add((row, HistoryPayload.Read(row.Payload)));
            }
            catch (Exception failure) when (failure is JsonException or FormatException)
            {
                unreadable.Add(row);
            }
        }

        foreach (var row in unreadable)
        {
            await SetAsideAsync(connection, transaction, row, SetAsideKind, ct);
        }

        var events = 0;
        var failed = new List<FailedOutboxRow>();
        if (!rowByRow)
        {
            events = await CopyAsync(
                connection, readable.SelectMany(item => item.Events.Select(entry => (item.Row.TenantId, entry))), ct);
        }
        else
        {
            foreach (var (row, rowEvents) in readable)
            {
                await transaction.SaveAsync("history_row", ct);
                try
                {
                    events += await CopyAsync(connection, rowEvents.Select(entry => (row.TenantId, entry)), ct);
                    await transaction.ReleaseAsync("history_row", ct);
                }
                catch (PostgresException refusal) when (IsAboutTheData(refusal))
                {
                    await transaction.RollbackAsync("history_row", ct);
                    var id = await SetAsideAsync(connection, transaction, row, FailedKind, ct);
                    failed.Add(new FailedOutboxRow(id, row.TenantId, refusal));
                }
            }
        }

        await transaction.CommitAsync(ct);
        var result = new DispatchResult(taken.Count, events, unreadable.Count + failed.Count);
        return failed.Count == 0 ? result : result with { Failed = failed };
    }

    // Errors that come from the values written: data exceptions (class 22), broken constraints (23) and program
    // limits (54). Trying the same values again would fail the same way.
    private static bool IsAboutTheData(PostgresException failure) =>
        failure.SqlState.StartsWith("22", StringComparison.Ordinal)
        || failure.SqlState.StartsWith("23", StringComparison.Ordinal)
        || failure.SqlState.StartsWith("54", StringComparison.Ordinal);

    /// <summary>How much history, of every tenant, is waiting and for how long.</summary>
    public async Task<OutboxBacklog> GetBacklogAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(BacklogSql);
        command.Parameters.Add(Pg.Text(HistoryPayload.OutboxKind));
        command.Parameters.Add(Pg.Integer(BacklogCountLimit));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var rows = reader.GetInt64(0);
        if (reader.IsDBNull(1))
        {
            return new OutboxBacklog(rows, null);
        }

        // A node whose clock is ahead can have written a time after now.
        var age = now - reader.GetFieldValue<DateTimeOffset>(1);
        return new OutboxBacklog(rows, age > TimeSpan.Zero ? age : TimeSpan.Zero);
    }

    // The reader is closed when this returns: COPY needs the connection to itself.
    private static async Task<List<TakenRow>> TakeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, int batchSize, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(TakeSql, connection, transaction);
        command.Parameters.Add(Pg.Text(HistoryPayload.OutboxKind));
        command.Parameters.Add(Pg.Integer(batchSize));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<TakenRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new TakenRow(
                reader.GetInt64(0),
                reader.GetString(1),
                await reader.GetFieldValueAsync<byte[]>(2, ct),
                reader.GetFieldValue<DateTimeOffset>(3)));
        }

        // RETURNING keeps no order.
        rows.Sort((left, right) => left.Id.CompareTo(right.Id));
        return rows;
    }

    // Puts the row back under another kind, as it was written, and returns its new id.
    private static async Task<long> SetAsideAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, TakenRow row, string kind, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(InsertSql + " RETURNING id", connection, transaction);
        command.Parameters.Add(Pg.Text(row.TenantId));
        command.Parameters.Add(Pg.Text(kind));
        command.Parameters.Add(Pg.Jsonb(row.Payload));
        command.Parameters.Add(Pg.Timestamp(row.CreatedAt));
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    // Returns how many events it wrote. Disposed without CompleteAsync, the import is cancelled and writes nothing.
    private static async Task<int> CopyAsync(
        NpgsqlConnection connection, IEnumerable<(string TenantId, HistoryEntry Entry)> entries, CancellationToken ct)
    {
        await using var writer = await connection.BeginBinaryImportAsync(CopySql, ct);
        var count = 0;
        foreach (var (tenantId, entry) in entries)
        {
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(tenantId, NpgsqlDbType.Text, ct);
            await writer.WriteAsync(entry.InstanceId, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(entry.InstanceVersion, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(entry.Ordinal, NpgsqlDbType.Integer, ct);
            await writer.WriteAsync(entry.Kind, NpgsqlDbType.Text, ct);
            await WriteOrNullAsync(writer, entry.ElementId, NpgsqlDbType.Text, ct);
            if (entry.TokenId is { } tokenId)
            {
                await writer.WriteAsync(tokenId, NpgsqlDbType.Uuid, ct);
            }
            else
            {
                await writer.WriteNullAsync(ct);
            }

            await writer.WriteAsync(Pg.Utc(entry.At), NpgsqlDbType.TimestampTz, ct);
            await WriteOrNullAsync(writer, entry.DataJson, NpgsqlDbType.Jsonb, ct);
            count++;
        }

        await writer.CompleteAsync(ct);
        return count;
    }

    private static Task WriteOrNullAsync(NpgsqlBinaryImporter writer, string? value, NpgsqlDbType type, CancellationToken ct) =>
        value is null ? writer.WriteNullAsync(ct) : writer.WriteAsync(value, type, ct);

    private sealed record TakenRow(long Id, string TenantId, byte[] Payload, DateTimeOffset CreatedAt);
}
