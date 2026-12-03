using Dapper;
using Engine.Core.Execution;
using Npgsql;

namespace Engine.Persistence.Instances;

/// <summary>What the instance reads share: the one query for an instance, active or ended, and its row.</summary>
internal static class InstanceSql
{
    /// <summary>
    /// The instance, active or ended. One statement sees one moment, in which an instance that is ending is in exactly
    /// one of the two tables. <c>Variables</c> is the <c>variables</c> member of the stored state, as JSON text; <c>NULL</c>
    /// for an ended instance, which keeps a summary only.
    /// </summary>
    /// <remarks>
    /// The member name is the one <see cref="InstanceStateSerializer"/> writes for schema version 1: this text reads the
    /// layout of the state itself, outside the serializer's version check. <c>InstanceQueriesTests</c> guards it.
    /// </remarks>
    public const string Find =
        """
        -- Variables reads the state's JSON layout: the member InstanceStateSerializer writes as 'variables' in
        -- schemaVersion 1. Outside the serializer's version check; InstanceQueriesTests guards it.
        SELECT id AS Id, definition_id AS DefinitionId, business_key AS BusinessKey, @active AS Status,
               started_at AS StartedAt, NULL::timestamptz AS EndedAt, (state -> 'variables')::text AS Variables
        FROM process_instance WHERE tenant_id = @tenantId AND id = @instanceId
        UNION ALL
        SELECT id, definition_id, business_key, status, started_at, ended_at, NULL::text
        FROM instance_summary WHERE tenant_id = @tenantId AND id = @instanceId
        """;

    /// <summary>Whether the tenant has the instance, active or ended; reads no state.</summary>
    public const string Exists =
        """
        SELECT EXISTS (SELECT 1 FROM process_instance WHERE tenant_id = @tenantId AND id = @instanceId)
            OR EXISTS (SELECT 1 FROM instance_summary WHERE tenant_id = @tenantId AND id = @instanceId)
        """;

    /// <summary>The row of <see cref="Find"/>, or <c>null</c> if the tenant has no such instance.</summary>
    public static async Task<InstanceRow?> FindAsync(
        NpgsqlDataSource dataSource, string tenantId, Guid instanceId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await Pg.QuerySingleOrDefaultAsync<InstanceRow>(connection, new CommandDefinition(
            Find, new { tenantId, instanceId, active = nameof(InstanceStatus.Active) }, cancellationToken: ct));
    }

    /// <summary><see cref="Exists"/>, run.</summary>
    public static async Task<bool> ExistsAsync(NpgsqlDataSource dataSource, string tenantId, Guid instanceId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await Pg.QuerySingleOrDefaultAsync<bool>(connection, new CommandDefinition(
            Exists, new { tenantId, instanceId }, cancellationToken: ct));
    }
}

/// <summary>One row of <see cref="InstanceSql.Find"/>.</summary>
internal sealed record InstanceRow(
    Guid Id,
    Guid DefinitionId,
    string? BusinessKey,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string? Variables)
{
    public InstanceView ToView() => new(Id, DefinitionId, BusinessKey, Enum.Parse<InstanceStatus>(Status), StartedAt, EndedAt);
}
