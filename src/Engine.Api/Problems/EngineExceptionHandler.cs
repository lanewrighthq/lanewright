using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Engine.Api.Problems;

/// <summary>
/// Answers every exception that leaves an endpoint (and the binding of its parameters) with its problem. A client
/// error says what the engine said; a server error says nothing of the exception and is logged here, once.
/// </summary>
internal sealed class EngineExceptionHandler(IProblemDetailsService problems, ILogger<EngineExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        // The caller went away: there is nobody to answer, and it is no failure of ours.
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            return true;
        }

        var error = ProblemCatalog.ForException(exception);
        if (error.Status >= StatusCodes.Status500InternalServerError)
        {
            Log.UnexpectedFailure(logger, exception, httpContext.Request.Method, httpContext.Request.Path, error.Status, error.Code);
        }

        var detail = error.Status < StatusCodes.Status500InternalServerError ? ProblemCatalog.DetailFor(exception, error) : null;
        await new ApiProblem(error, detail).WriteAsync(httpContext, problems);
        return true;
    }
}
