namespace Engine.Api.Contracts;

/// <summary>An open incident: a process instance that cannot go on until an administrator resolves it.</summary>
/// <param name="Id">The id of the incident.</param>
/// <param name="InstanceId">The instance that is stuck.</param>
/// <param name="ElementId">The element it is stuck at.</param>
/// <param name="JobId">The failed job; <c>null</c> if no job caused the incident.</param>
/// <param name="Code">What kind of incident it is, such as <c>NoMatchingCondition</c> or <c>JobFailed</c>.</param>
/// <param name="Message">What went wrong.</param>
/// <param name="CreatedAt">When the incident was raised.</param>
public sealed record IncidentResponse(
    Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message, DateTimeOffset CreatedAt);
