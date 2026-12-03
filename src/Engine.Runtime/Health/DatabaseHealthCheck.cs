using Engine.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Engine.Runtime.Health;

/// <summary>Whether the database answers.</summary>
internal sealed class DatabaseHealthCheck(DatabaseProbe database) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        HealthProbe.RunAsync(
            "The database does not answer.",
            async ct =>
            {
                await database.PingAsync(ct);
                return HealthCheckResult.Healthy("The database answers.");
            },
            cancellationToken);
}
