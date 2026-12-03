using Engine.Persistence.Outbox;
using Engine.Persistence.Paging;
using Npgsql;

namespace Engine.Persistence.History;

/// <summary>The history of the instances, as the outbox dispatcher has written it so far.</summary>
public sealed class HistoryStore(NpgsqlDataSource dataSource)
{
    // One text for the whole history and for a page of it: ReadAsync starts before the first event (version 0, no
    // ordinal below -1 exists) and has no limit (LIMIT NULL).
    // The order is total only because the dispatcher writes each (version, ordinal) of an instance once: history_event
    // has no unique index for it (it is partitioned by at).
    private const string ReadSql = """
        SELECT instance_version, ordinal, kind, element_id, token_id, at, data::text FROM history_event
        WHERE tenant_id = $1 AND instance_id = $2 AND (instance_version, ordinal) > ($3, $4)
        ORDER BY instance_version, ordinal
        LIMIT $5
        """;

    private static readonly HistoryKey BeforeFirst = new(0, -1);

    /// <summary>The instance's events in the order they happened: by version, then by their place in the command.</summary>
    public async Task<IReadOnlyList<HistoryEntry>> ReadAsync(string tenantId, Guid instanceId, CancellationToken ct = default)
    {
        await using var command = Command(tenantId, instanceId, BeforeFirst);
        command.Parameters.Add(Pg.Integer((int?)null));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var entries = new List<HistoryEntry>();
        while (await reader.ReadAsync(ct))
        {
            entries.Add(ReadEntry(reader, instanceId));
        }

        return entries;
    }

    /// <summary>One page of the same events, in the same order.</summary>
    /// <param name="after">The last event of the previous page; <c>null</c> for the first page.</param>
    /// <param name="limit">At least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is below 1.</exception>
    public async Task<Page<HistoryEntry>> ReadPageAsync(
        string tenantId, Guid instanceId, HistoryKey? after, int limit, CancellationToken ct = default)
    {
        await using var command = Command(tenantId, instanceId, after ?? BeforeFirst);
        return await Paging.Paging.ReadAsync(command, limit, reader => ReadEntry(reader, instanceId), ct);
    }

    // The command with its first four parameters; the fifth, the limit, is the caller's.
    private NpgsqlCommand Command(string tenantId, Guid instanceId, HistoryKey after)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        var command = dataSource.CreateCommand(ReadSql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Uuid(instanceId));
        command.Parameters.Add(Pg.Bigint(after.InstanceVersion));
        command.Parameters.Add(Pg.Integer(after.Ordinal));
        return command;
    }

    private static HistoryEntry ReadEntry(NpgsqlDataReader reader, Guid instanceId) => new(
        instanceId,
        reader.GetInt64(0),
        reader.GetInt32(1),
        reader.GetString(2),
        reader.GetStringOrNull(3),
        reader.GetGuidOrNull(4),
        reader.GetFieldValue<DateTimeOffset>(5),
        reader.GetStringOrNull(6));
}
