using Npgsql;

namespace Engine.Persistence.Instances;

/// <summary>The upkeep of the idempotency keys, which are only kept for a while.</summary>
public sealed class IdempotencyKeyStore(NpgsqlDataSource dataSource)
{
    // One of the scans across tenants: maintenance.
    private const string DeleteSql = """
        DELETE FROM idempotency_key
        WHERE ctid IN (SELECT ctid FROM idempotency_key WHERE created_at < $1 LIMIT $2)
        """;

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> keys, of every tenant, that were stored before the cutoff.
    /// </summary>
    /// <returns>How many keys this call deleted; 0 when none is left.</returns>
    public async Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        await using var command = dataSource.CreateCommand(DeleteSql);
        command.Parameters.Add(Pg.Timestamp(cutoff));
        command.Parameters.Add(Pg.Integer(batchSize));
        return await command.ExecuteNonQueryAsync(ct);
    }
}
