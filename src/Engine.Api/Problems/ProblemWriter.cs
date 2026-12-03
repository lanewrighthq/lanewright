using Engine.Api.Telemetry;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Engine.Api.Problems;

/// <summary>
/// The API's own <see cref="IProblemDetailsWriter"/> (Q8). Error bodies ignore content negotiation: it takes every
/// request, shapes and counts the problem with <see cref="ProblemShaping"/> and writes <c>application/problem+json</c>,
/// whatever the request's <c>Accept</c> says. The framework's default writer, which refuses a client that lists no JSON
/// type, never runs.
/// </summary>
internal sealed class ProblemWriter(IOptions<JsonOptions> json) : IProblemDetailsWriter
{
    private const string ContentType = "application/problem+json";

    /// <summary>Adds this writer, ahead of the default one, and what <see cref="ProblemShaping"/> needs.</summary>
    public static IServiceCollection AddEngineProblems(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMetrics();
        services.TryAddSingleton<ApiMetrics>();

        // The service asks the writers in the order they were added.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProblemDetailsWriter, ProblemWriter>());
        services.AddProblemDetails();
        return services;
    }

    public bool CanWrite(ProblemDetailsContext context) => true;

    public async ValueTask WriteAsync(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        ProblemShaping.Customize(context);
        var http = context.HttpContext;
        var problem = context.ProblemDetails;
        http.Response.StatusCode = problem.Status ?? http.Response.StatusCode;
        await http.Response.WriteAsJsonAsync(
            problem, problem.GetType(), json.Value.SerializerOptions, ContentType, http.RequestAborted);
    }
}
