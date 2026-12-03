using Npgsql;

namespace Engine.Persistence.Instances;

/// <summary>What the API reads of an instance.</summary>
/// <param name="VariablesJson">The variables as a JSON object; <c>null</c> once the instance has ended.</param>
public sealed record InstanceDetails(InstanceView View, string? VariablesJson);

/// <summary>Reads of single instances for the API; the engine's own reads are <see cref="IInstanceStore"/>.</summary>
public sealed class InstanceQueries(NpgsqlDataSource dataSource)
{
    /// <returns>The instance, active or ended, or <c>null</c> if the tenant has no such instance.</returns>
    public async Task<InstanceDetails?> GetAsync(string tenantId, Guid instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        return await InstanceSql.FindAsync(dataSource, tenantId, instanceId, ct) is { } row
            ? new InstanceDetails(row.ToView(), row.Variables)
            : null;
    }

    /// <summary>Whether the tenant has the instance, active or ended. Reads no state, so a poll may ask it.</summary>
    public Task<bool> ExistsAsync(string tenantId, Guid instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        return InstanceSql.ExistsAsync(dataSource, tenantId, instanceId, ct);
    }
}
