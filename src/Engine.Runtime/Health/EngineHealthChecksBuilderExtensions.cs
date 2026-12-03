using Microsoft.Extensions.DependencyInjection;

namespace Engine.Runtime.Health;

public static class EngineHealthChecksBuilderExtensions
{
    /// <summary>
    /// Adds the engine's checks: <c>engine-database</c>, <c>engine-jobs</c>, <c>engine-outbox</c> and
    /// <c>engine-partitions</c>. They need the services of <c>AddEngineRuntime</c>; the lag thresholds are
    /// <see cref="HealthOptions"/>.
    /// </summary>
    public static IHealthChecksBuilder AddEngineChecks(this IHealthChecksBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddValidatedOptions<HealthOptions>(options => options.Validated());
        return builder
            .AddCheck<DatabaseHealthCheck>("engine-database")
            .AddCheck<JobLagHealthCheck>("engine-jobs")
            .AddCheck<OutboxHealthCheck>("engine-outbox")
            .AddCheck<PartitionHealthCheck>("engine-partitions");
    }
}
