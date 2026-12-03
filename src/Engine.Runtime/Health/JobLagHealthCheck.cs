using Engine.Persistence.Jobs;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Health;

/// <summary>How far behind the workers are: the age of the oldest due job that no worker holds, of every tenant.</summary>
internal sealed class JobLagHealthCheck(JobStore jobs, TimeProvider time, IOptions<HealthOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        HealthProbe.RunAsync(
            "The job lag cannot be read.",
            async ct =>
            {
                var now = time.GetUtcNow();
                var lag = await jobs.GetOldestDueAsync(now, ct) is { } due ? now - due : TimeSpan.Zero;
                return LagResult.Of("The oldest due job", lag, options.Value.JobLagDegraded, options.Value.JobLagUnhealthy);
            },
            cancellationToken);
}
