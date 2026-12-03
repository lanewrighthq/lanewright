using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Engine.Runtime.Health;

/// <summary>What a wait says about health: from the degraded threshold on, degraded; from the other one, unhealthy.</summary>
internal static class LagResult
{
    public static HealthCheckResult Of(string what, TimeSpan lag, TimeSpan degraded, TimeSpan unhealthy)
    {
        var description = $"{what} has waited {lag.TotalSeconds:0.#} s (degraded from {degraded.TotalSeconds:0.#} s, "
            + $"unhealthy from {unhealthy.TotalSeconds:0.#} s).";
        return lag >= unhealthy ? HealthCheckResult.Unhealthy(description)
            : lag >= degraded ? HealthCheckResult.Degraded(description)
            : HealthCheckResult.Healthy(description);
    }
}
