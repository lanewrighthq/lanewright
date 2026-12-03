using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Engine.Api.Telemetry;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Api.Problems;

/// <summary>
/// The one place that gives every problem its shape and counts it (K66): the ones the API writes through
/// <see cref="ApiProblem"/> and the ones ASP.NET Core writes (validation, status pages).
/// </summary>
internal static class ProblemShaping
{
    private const string TypePrefix = "urn:bpmn-engine:error:";

    /// <summary>Shapes and counts a problem; <see cref="ProblemWriter"/> calls it for every problem it writes.</summary>
    public static void Customize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var http = context.HttpContext;
        var problem = context.ProblemDetails;
        var status = problem.Status ?? http.Response.StatusCode;
        var code = problem.Extensions.TryGetValue(ApiProblem.CodeMember, out var given) && given is string text
            ? text
            : ProblemCatalog.CodeForStatus(status);
        var entry = ProblemCatalog.For(code);

        problem.Status = status;
        problem.Type = TypePrefix + code;
        problem.Title = entry.Title;
        if (status >= StatusCodes.Status500InternalServerError)
        {
            // Nothing of the server leaves on a 5xx: no detail and no extension but the code and the trace id.
            problem.Detail = null;
            problem.Instance = null;
            problem.Extensions.Clear();
            if (problem is HttpValidationProblemDetails validation)
            {
                validation.Errors.Clear();
            }
        }
        else if (problem is HttpValidationProblemDetails invalid)
        {
            invalid.Errors = CamelCased(invalid.Errors);
        }

        problem.Extensions[ApiProblem.CodeMember] = code;
        problem.Extensions[ApiProblem.TraceIdMember] = Activity.Current?.Id ?? http.TraceIdentifier;
        if (entry.RetryAfterSeconds is { } seconds)
        {
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        http.RequestServices.GetRequiredService<ApiMetrics>().ProblemWritten(status, code);
    }

    // Validation names a member by its C# name (G5); the client wrote the JSON name, which is the same in camel case.
    private static Dictionary<string, string[]> CamelCased(IDictionary<string, string[]> errors)
    {
        var renamed = new Dictionary<string, string[]>(errors.Count, StringComparer.Ordinal);
        foreach (var (key, messages) in errors)
        {
            var name = string.Join('.', key.Split('.').Select(CamelCaseSegment));
            renamed[name] = renamed.TryGetValue(name, out var existing) ? [.. existing, .. messages] : messages;
        }

        return renamed;
    }

    // "Items[0]" is the member "Items" at an index: only the member name changes.
    private static string CamelCaseSegment(string segment)
    {
        var bracket = segment.IndexOf('[', StringComparison.Ordinal);
        return bracket < 0
            ? JsonNamingPolicy.CamelCase.ConvertName(segment)
            : JsonNamingPolicy.CamelCase.ConvertName(segment[..bracket]) + segment[bracket..];
    }
}
