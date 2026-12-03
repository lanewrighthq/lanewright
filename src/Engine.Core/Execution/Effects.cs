using System.Text.Json.Nodes;

namespace Engine.Core.Execution;

/// <summary>Something the runtime has to do because a command ran: store a task, schedule a job, write history.</summary>
public abstract record EngineEffect;

public sealed record UserTaskCreated(
    Guid TaskId,
    Guid TokenId,
    string ElementId,
    string? Assignee,
    IReadOnlyList<string> CandidateGroups,
    string? FormKey,
    DateTimeOffset CreatedAt) : EngineEffect;

public sealed record UserTaskCompleted(Guid TaskId, string CompletedBy) : EngineEffect;

public sealed record UserTaskCancelled(Guid TaskId) : EngineEffect;

public enum JobKind
{
    Service,
    Timer,
}

/// <param name="HandlerType">The handler that does a service job; <c>null</c> for a timer.</param>
/// <param name="Retries">How often the runtime tries a service job before it fails it.</param>
public sealed record JobScheduled(
    Guid JobId, JobKind Kind, string ElementId, DateTimeOffset DueAt, string? HandlerType, int Retries) : EngineEffect;

/// <summary>A job is no longer needed. The job a command names is never cancelled: the runtime consumes it.</summary>
public sealed record JobCancelled(Guid JobId) : EngineEffect;

public sealed record IncidentRaised(Guid IncidentId, string ElementId, Guid? JobId, string Code, string Message) : EngineEffect;

public sealed record IncidentResolved(Guid IncidentId) : EngineEffect;

public enum HistoryKind
{
    InstanceStarted,
    ElementActivated,
    ElementCompleted,
    ElementCancelled,
    VariablesChanged,
    InstanceEnded,
}

/// <summary>
/// One entry of the instance's history. Element entries pair per token: each <see cref="HistoryKind.ElementActivated"/>
/// of an element by a token is followed by at most one <see cref="HistoryKind.ElementCompleted"/> or
/// <see cref="HistoryKind.ElementCancelled"/> of that element by that token.
/// </summary>
/// <param name="ElementId">The element; <c>null</c> for an entry about the whole instance.</param>
/// <param name="TokenId">The token the entry is about; <c>null</c> for an entry about the whole instance.</param>
/// <param name="Data">Details of the entry, owned by the effect.</param>
public sealed record HistoryRecorded(HistoryKind Kind, string? ElementId, Guid? TokenId, DateTimeOffset At, JsonObject? Data)
    : EngineEffect;

public sealed record InstanceEnded(InstanceStatus FinalStatus, DateTimeOffset At) : EngineEffect;
