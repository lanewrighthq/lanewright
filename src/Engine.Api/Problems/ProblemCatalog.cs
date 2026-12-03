using System.Collections.Frozen;
using System.Data.Common;
using Engine.Api.Auth;
using Engine.Core.Execution;
using Engine.Runtime;
using Microsoft.AspNetCore.Http;

namespace Engine.Api.Problems;

/// <summary>What the catalog says about one code: how it answers.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Code">One of <see cref="ApiErrors"/>.</param>
/// <param name="Title">A short, fixed summary of the kind of problem; the same for every occurrence.</param>
/// <param name="RetryAfterSeconds">When set, the response carries <c>Retry-After</c> with these seconds.</param>
internal sealed record ApiError(int Status, string Code, string Title, int? RetryAfterSeconds = null);

/// <summary>
/// The one table from a failure to its problem: the status, code and title of every <see cref="ApiErrors"/> code, and
/// the mappings from the runtime's and the core's error codes, from exceptions and from a bare status (K64, K65).
/// </summary>
internal static class ProblemCatalog
{
    private const int RetryConflictSeconds = 1;
    private const int RetryDatabaseSeconds = 5;

    // What a client is told of a request the framework refused (K65, Q8): never the framework's message, which names
    // parameters and types of the code and can echo the input.
    private const string BadRequestDetail = "The request is not valid.";
    private const string TooLargeDetail = "The request body is too large.";
    private const string UnsupportedMediaDetail = "The content type is not supported.";

    private static readonly FrozenDictionary<string, ApiError> Entries = new ApiError[]
    {
        new(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "The request is not valid."),
        new(StatusCodes.Status400BadRequest, ApiErrors.InvalidInput, "An input of the request is not valid."),
        new(StatusCodes.Status400BadRequest, ApiErrors.InvalidVariables, "The variables are not valid."),
        new(StatusCodes.Status401Unauthorized, ApiErrors.Unauthenticated, "The caller is not authenticated."),
        new(StatusCodes.Status403Forbidden, ApiErrors.Forbidden, "The caller is not allowed to do this."),
        new(StatusCodes.Status403Forbidden, ApiErrors.InvalidIdentity, "The identity in the token cannot be used."),
        new(StatusCodes.Status404NotFound, ApiErrors.NotFound, "The resource does not exist."),
        new(StatusCodes.Status404NotFound, ApiErrors.DefinitionNotFound, "The process definition does not exist."),
        new(StatusCodes.Status404NotFound, ApiErrors.InstanceNotFound, "The process instance does not exist."),
        new(StatusCodes.Status404NotFound, ApiErrors.TaskNotFound, "The task does not exist."),
        new(StatusCodes.Status404NotFound, ApiErrors.IncidentNotFound, "The incident does not exist."),
        new(StatusCodes.Status405MethodNotAllowed, ApiErrors.MethodNotAllowed, "The method is not allowed for this resource."),
        new(StatusCodes.Status409Conflict, ApiErrors.InstanceNotActive, "The process instance is not active."),
        new(StatusCodes.Status409Conflict, ApiErrors.InstanceAlreadyStarted, "The process instance has already started."),
        new(StatusCodes.Status409Conflict, ApiErrors.TaskClaimed, "The task is claimed by someone else."),
        new(
            StatusCodes.Status409Conflict,
            ApiErrors.TooManyConflicts,
            "The instance kept changing; nothing was stored, try again.",
            RetryConflictSeconds),
        new(StatusCodes.Status413PayloadTooLarge, ApiErrors.RequestTooLarge, "The request is too large."),
        new(StatusCodes.Status415UnsupportedMediaType, ApiErrors.UnsupportedMediaType, "The media type is not supported."),
        new(StatusCodes.Status422UnprocessableEntity, ApiErrors.InvalidDefinition, "The process definition is not valid."),
        new(StatusCodes.Status422UnprocessableEntity, ApiErrors.UnknownStartEvent, "The start event is not one of the process."),
        new(StatusCodes.Status422UnprocessableEntity, ApiErrors.StateTooLarge, "The state of the instance would grow too large."),
        new(
            StatusCodes.Status422UnprocessableEntity,
            ApiErrors.IdempotencyKeyReused,
            "The idempotency key was used for another request."),
        new(
            StatusCodes.Status503ServiceUnavailable,
            ApiErrors.DatabaseUnavailable,
            "The database is busy or unavailable.",
            RetryDatabaseSeconds),
        new(StatusCodes.Status500InternalServerError, ApiErrors.InternalError, "An internal error occurred."),
    }.ToFrozenDictionary(entry => entry.Code, StringComparer.Ordinal);

    /// <exception cref="ArgumentException">The code is not one of <see cref="ApiErrors.All"/>.</exception>
    public static ApiError For(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Entries.TryGetValue(code, out var entry) ? entry : throw new ArgumentException($"Unknown API code '{code}'.", nameof(code));
    }

    public static ApiError For(EngineErrorCode code) => For(code switch
    {
        EngineErrorCode.DefinitionNotFound => ApiErrors.DefinitionNotFound,
        EngineErrorCode.InstanceNotFound => ApiErrors.InstanceNotFound,
        EngineErrorCode.StateTooLarge => ApiErrors.StateTooLarge,
        EngineErrorCode.TooManyConflicts => ApiErrors.TooManyConflicts,
        EngineErrorCode.InvalidInput => ApiErrors.InvalidInput,
        EngineErrorCode.IdempotencyKeyReused => ApiErrors.IdempotencyKeyReused,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "The engine error code has no problem."),
    });

    public static ApiError For(ExecutionErrorCode code) => For(code switch
    {
        ExecutionErrorCode.InstanceNotActive => ApiErrors.InstanceNotActive,
        ExecutionErrorCode.InstanceAlreadyStarted => ApiErrors.InstanceAlreadyStarted,
        ExecutionErrorCode.TaskNotFound => ApiErrors.TaskNotFound,
        ExecutionErrorCode.IncidentNotFound => ApiErrors.IncidentNotFound,
        ExecutionErrorCode.UnknownStartEvent => ApiErrors.UnknownStartEvent,
        ExecutionErrorCode.InvalidVariables => ApiErrors.InvalidVariables,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "The execution error code has no problem."),
    });

    /// <summary>The code of a response that has only a status: a route that does not exist, a method, a bare 401.</summary>
    public static string CodeForStatus(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => ApiErrors.Unauthenticated,
        StatusCodes.Status403Forbidden => ApiErrors.Forbidden,
        StatusCodes.Status404NotFound => ApiErrors.NotFound,
        StatusCodes.Status405MethodNotAllowed => ApiErrors.MethodNotAllowed,
        StatusCodes.Status413PayloadTooLarge => ApiErrors.RequestTooLarge,
        StatusCodes.Status415UnsupportedMediaType => ApiErrors.UnsupportedMediaType,
        >= 500 => ApiErrors.InternalError,
        _ => ApiErrors.InvalidRequest,
    };

    /// <summary>
    /// What a client is told about an exception that has a client error: the engine's own message (it holds only the
    /// caller's values), but a fixed text for a request the framework refused.
    /// </summary>
    public static string DetailFor(Exception exception, ApiError error)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(error);

        return exception is not Microsoft.AspNetCore.Http.BadHttpRequestException
            ? exception.Message
            : error.Status switch
            {
                StatusCodes.Status413PayloadTooLarge => TooLargeDetail,
                StatusCodes.Status415UnsupportedMediaType => UnsupportedMediaDetail,
                _ => BadRequestDetail,
            };
    }

    /// <summary>The problem of an exception; an exception nothing here knows is an internal error.</summary>
    public static ApiError ForException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            EngineException engine => For(engine.Code),
            ExecutionException execution => For(execution.Code),
            CallerRejectedException => For(ApiErrors.InvalidIdentity),
            Microsoft.AspNetCore.Http.BadHttpRequestException bad => For(CodeForStatus(bad.StatusCode)) with { Status = bad.StatusCode },
            DbException { IsTransient: true } => For(ApiErrors.DatabaseUnavailable),
            _ => For(ApiErrors.InternalError),
        };
    }
}
