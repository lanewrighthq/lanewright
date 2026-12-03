using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Engine.Host;

/// <summary>The health endpoints of every role (K57); all of them answer without a token.</summary>
internal static class HealthEndpoints
{
    /// <summary>The path the health endpoints are under.</summary>
    public const string Prefix = "/health";

    // The name that the runtime's AddEngineChecks gives its database check.
    private const string DatabaseCheck = "engine-database";

    private static readonly string[] ReadyChecks = [DatabaseCheck, StartedHealthCheck.Name];

    /// <exception cref="InvalidOperationException">A check that decides readiness is not registered.</exception>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        // A renamed check would otherwise drop out of the ready answer without a sign.
        var registered = endpoints.ServiceProvider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Select(registration => registration.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (ReadyChecks.FirstOrDefault(name => !registered.Contains(name)) is { } missing)
        {
            throw new InvalidOperationException($"The readiness check '{missing}' is not registered.");
        }

        // Alive: the process answers; no check runs.
        endpoints.MapHealthChecks($"{Prefix}/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

        // Ready for traffic: the database answers and the host has started. The lag checks say how well the node
        // does, not whether it may serve.
        endpoints.MapHealthChecks($"{Prefix}/ready", new HealthCheckOptions { Predicate = check => ReadyChecks.Contains(check.Name) })
            .AllowAnonymous();

        endpoints.MapHealthChecks(Prefix, new HealthCheckOptions { ResponseWriter = WriteReportAsync }).AllowAnonymous();
    }

    // The report without the exceptions of the checks, which can name servers and paths.
    private static Task WriteReportAsync(HttpContext context, HealthReport report) => context.Response.WriteAsJsonAsync(
        new Report(
            report.Status.ToString(),
            report.Entries.ToDictionary(entry => entry.Key, entry => new Entry(entry.Value.Status.ToString(), entry.Value.Description))),
        context.RequestAborted);

    private sealed record Report(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("entries")] IReadOnlyDictionary<string, Entry> Entries);

    private sealed record Entry(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("description")] string? Description);
}
