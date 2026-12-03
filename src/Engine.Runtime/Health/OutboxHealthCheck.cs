using Engine.Persistence.Outbox;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Health;

/// <summary>
/// How far behind the history is: the age of the oldest history row waiting in the outbox. Rows set aside are not
/// waiting (F16); the dispatcher logs them.
/// </summary>
internal sealed class OutboxHealthCheck(OutboxStore outbox, TimeProvider time, IOptions<HealthOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        HealthProbe.RunAsync(
            "The outbox cannot be read.",
            async ct =>
            {
                var backlog = await outbox.GetBacklogAsync(time.GetUtcNow(), ct);
                return LagResult.Of(
                    "The oldest history row in the outbox",
                    backlog.OldestAge ?? TimeSpan.Zero,
                    options.Value.OutboxLagDegraded,
                    options.Value.OutboxLagUnhealthy);
            },
            cancellationToken);
}
