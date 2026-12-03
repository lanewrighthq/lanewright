using Engine.Persistence.Partitions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Engine.Runtime.Health;

/// <summary>
/// Whether the monthly partitions keep ahead: degraded when next month's are missing, or when a default partition holds
/// rows, which means some month had none. Writing still works; the rows have to be moved out by hand.
/// </summary>
internal sealed class PartitionHealthCheck(PartitionMaintenance partitions, TimeProvider time) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        HealthProbe.RunAsync(
            "The partitions cannot be read.",
            async ct =>
            {
                var status = await partitions.GetStatusAsync(time.GetUtcNow(), ct);
                var problems = new List<string>();
                if (!status.NextMonthExists)
                {
                    problems.Add("The partitions of next month are missing.");
                }

                if (status.DefaultHasRows)
                {
                    problems.Add("A default partition holds rows: some month had no partition.");
                }

                return problems.Count == 0
                    ? HealthCheckResult.Healthy("The partitions are ready.")
                    : HealthCheckResult.Degraded(string.Join(" ", problems));
            },
            cancellationToken);
}
