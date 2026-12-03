using Engine.Persistence.Paging;
using Npgsql;

namespace Engine.Persistence.Incidents;

/// <summary>An open incident, as the API reads it.</summary>
/// <param name="JobId">The failed job; <c>null</c> for an incident that no job caused.</param>
public sealed record IncidentView(
    Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message, DateTimeOffset CreatedAt);

/// <summary>The open incidents: what the API lists. Raising and resolving them is the engine's.</summary>
public sealed class IncidentStore(NpgsqlDataSource dataSource)
{
    // Served by incident_created (tenant_id, created_at, id). The first page starts before everything, so one SQL text
    // serves every page.
    private const string ListSql = """
        SELECT id, instance_id, element_id, job_id, code, message, created_at FROM incident
        WHERE tenant_id = $1 AND (created_at, id) > ($2, $3)
        ORDER BY created_at, id
        LIMIT $4
        """;

    /// <summary>The tenant's open incidents, oldest first.</summary>
    /// <param name="after">The last incident of the previous page; <c>null</c> for the first page.</param>
    /// <param name="limit">At least 1.</param>
    public async Task<Page<IncidentView>> ListAsync(string tenantId, TimeKey? after, int limit, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        var start = after ?? Paging.Paging.Start;
        await using var command = dataSource.CreateCommand(ListSql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Timestamp(start.At));
        command.Parameters.Add(Pg.Uuid(start.Id));
        return await Paging.Paging.ReadAsync(command, limit, ReadView, ct);
    }

    private static IncidentView ReadView(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetString(2),
        reader.GetGuidOrNull(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetFieldValue<DateTimeOffset>(6));
}
