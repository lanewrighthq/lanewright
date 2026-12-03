using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Api.Problems;

/// <summary>
/// A problem to answer with. The one way the API writes a problem: through <see cref="IProblemDetailsService"/>, so that
/// <see cref="ProblemShaping"/> shapes and counts it, whoever asked (an endpoint, the exception handler or an
/// authentication event).
/// </summary>
internal sealed class ApiProblem : IResult
{
    internal const string CodeMember = "code";
    internal const string TraceIdMember = "traceId";

    // The members of the body that the catalog and ProblemShaping own: an extension may not take their place.
    private static readonly string[] ReservedMembers =
        [CodeMember, TraceIdMember, "type", "title", "status", "detail", "instance"];

    private readonly ApiError _error;
    private readonly string? _detail;
    private readonly IReadOnlyDictionary<string, object?>? _extensions;

    /// <param name="code">One of <see cref="ApiErrors"/>.</param>
    /// <param name="detail">What went wrong for this request; only for a client error, and never text of the server's own.</param>
    /// <param name="extensions">More members of the body, such as <c>errors</c>; not the members the catalog owns.</param>
    /// <exception cref="ArgumentException">An extension has the name of a member of the problem itself.</exception>
    public ApiProblem(string code, string? detail = null, IReadOnlyDictionary<string, object?>? extensions = null)
        : this(ProblemCatalog.For(code), detail, extensions)
    {
    }

    /// <param name="error">A problem the catalog resolved, with the status it was resolved to.</param>
    /// <param name="detail">What went wrong for this request; only for a client error, and never text of the server's own.</param>
    /// <param name="extensions">More members of the body, such as <c>errors</c>; not the members the catalog owns.</param>
    /// <exception cref="ArgumentException">An extension has the name of a member of the problem itself.</exception>
    public ApiProblem(ApiError error, string? detail = null, IReadOnlyDictionary<string, object?>? extensions = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (extensions?.Keys.FirstOrDefault(name => ReservedMembers.Contains(name, StringComparer.OrdinalIgnoreCase)) is { } reserved)
        {
            throw new ArgumentException($"The extension '{reserved}' is a member of the problem itself.", nameof(extensions));
        }

        _error = error;
        _detail = detail;
        _extensions = extensions;
    }

    /// <summary>A 400 <see cref="ApiErrors.InvalidRequest"/> with the detail.</summary>
    public static ApiProblem Invalid(string detail) => new(ApiErrors.InvalidRequest, detail);

    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        return WriteAsync(httpContext, httpContext.RequestServices.GetRequiredService<IProblemDetailsService>());
    }

    /// <summary>Writes the problem with the given service; for the one that already holds it.</summary>
    public async Task WriteAsync(HttpContext httpContext, IProblemDetailsService problems)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(problems);

        httpContext.Response.StatusCode = _error.Status;
        var problem = new ProblemDetails { Status = _error.Status, Detail = _detail };
        if (_extensions is not null)
        {
            foreach (var (name, value) in _extensions)
            {
                problem.Extensions[name] = value;
            }
        }

        problem.Extensions[CodeMember] = _error.Code;

        // WriteAsync, not TryWriteAsync: the API's own writer takes every request, so a failure here is a failure.
        await problems.WriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem });
    }
}
