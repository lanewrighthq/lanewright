using Npgsql;

namespace Engine.Persistence;

/// <summary>Whether the engine's database answers, and what it allows; for health checks and the host's checks.</summary>
public sealed class DatabaseProbe(NpgsqlDataSource dataSource)
{
    // reserved_connections exists from PostgreSQL 16; where it does not, current_setting(…, true) is NULL.
    private const string LimitsSql = """
        SELECT current_setting('max_connections')::int,
               current_setting('superuser_reserved_connections')::int
                 + coalesce(current_setting('reserved_connections', true)::int, 0)
        """;

    /// <summary>Asks the database the simplest question there is.</summary>
    /// <exception cref="NpgsqlException">The database cannot be reached, or does not answer.</exception>
    public async Task PingAsync(CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("SELECT 1");
        await command.ExecuteScalarAsync(ct);
    }

    /// <summary>How many connections the server allows and how many of them are kept back.</summary>
    /// <exception cref="NpgsqlException">The database cannot be reached, or does not answer.</exception>
    public async Task<ConnectionLimits> GetConnectionLimitsAsync(CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(LimitsSql);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new ConnectionLimits(reader.GetInt32(0), reader.GetInt32(1));
    }
}
