namespace Engine.Api.Problems;

/// <summary>
/// The stable codes of the API's problems: the <c>code</c> of every problem body. They are API contract; renaming one is a
/// breaking change. <see cref="ProblemCatalog"/> maps each to its status and title.
/// </summary>
public static class ApiErrors
{
    public const string InvalidRequest = "invalid-request";
    public const string InvalidInput = "invalid-input";
    public const string InvalidVariables = "invalid-variables";
    public const string Unauthenticated = "unauthenticated";
    public const string Forbidden = "forbidden";
    public const string InvalidIdentity = "invalid-identity";
    public const string NotFound = "not-found";
    public const string DefinitionNotFound = "definition-not-found";
    public const string InstanceNotFound = "instance-not-found";
    public const string TaskNotFound = "task-not-found";
    public const string IncidentNotFound = "incident-not-found";
    public const string MethodNotAllowed = "method-not-allowed";
    public const string InstanceNotActive = "instance-not-active";
    public const string InstanceAlreadyStarted = "instance-already-started";
    public const string TaskClaimed = "task-claimed";
    public const string TooManyConflicts = "too-many-conflicts";
    public const string RequestTooLarge = "request-too-large";
    public const string UnsupportedMediaType = "unsupported-media-type";
    public const string InvalidDefinition = "invalid-definition";
    public const string UnknownStartEvent = "unknown-start-event";
    public const string StateTooLarge = "state-too-large";
    public const string IdempotencyKeyReused = "idempotency-key-reused";
    public const string DatabaseUnavailable = "database-unavailable";
    public const string InternalError = "internal-error";

    /// <summary>Every code above.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        InvalidRequest, InvalidInput, InvalidVariables,
        Unauthenticated, Forbidden, InvalidIdentity,
        NotFound, DefinitionNotFound, InstanceNotFound, TaskNotFound, IncidentNotFound, MethodNotAllowed,
        InstanceNotActive, InstanceAlreadyStarted, TaskClaimed, TooManyConflicts,
        RequestTooLarge, UnsupportedMediaType,
        InvalidDefinition, UnknownStartEvent, StateTooLarge, IdempotencyKeyReused,
        DatabaseUnavailable, InternalError,
    ];
}
