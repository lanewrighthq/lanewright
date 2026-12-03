using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Engine.Runtime.Health;

/// <summary>The one shape of every engine health check: it never throws (F11).</summary>
internal static class HealthProbe
{
    /// <summary>
    /// The probe's result, or <c>Unhealthy</c> with <paramref name="unhealthy"/> and the exception it threw. Only the
    /// cancellation of the check itself passes through.
    /// </summary>
    public static async Task<HealthCheckResult> RunAsync(
        string unhealthy, Func<CancellationToken, Task<HealthCheckResult>> probe, CancellationToken ct)
    {
        try
        {
            return await probe(ct);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy(unhealthy, failure);
        }
    }
}
