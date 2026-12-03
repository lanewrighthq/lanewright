using Engine.Core.Expressions;
using Engine.Core.Timers;

namespace Engine.Core.Model;

/// <summary>An immutable element of a process that a token can be on.</summary>
/// <param name="Id">Unique in the process.</param>
/// <param name="Name">The label drawn in the modeler.</param>
/// <param name="ScopeId">The id of the enclosing sub-process; <c>null</c> in the process itself.</param>
public abstract record FlowNode(string Id, string? Name, string? ScopeId)
{
    /// <summary>The ids of the sequence flows that end here, in document order.</summary>
    public IReadOnlyList<string> Incoming { get; init; } = [];

    /// <summary>The ids of the sequence flows that start here, in document order.</summary>
    public IReadOnlyList<string> Outgoing { get; init; } = [];
}

/// <summary>A none start event, or a timer start event if <see cref="Timer"/> is set.</summary>
public sealed record StartEvent(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    public TimerSpec? Timer { get; init; }
}

public sealed record EndEvent(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    /// <summary>Whether reaching this event ends everything else that runs in its scope.</summary>
    public bool IsTerminate { get; init; }
}

public sealed record UserTask(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    public ValueTemplate? Assignee { get; init; }

    public ValueTemplate? CandidateGroups { get; init; }

    public string? FormKey { get; init; }
}

public sealed record ServiceTask(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    public const int DefaultRetries = 3;

    /// <summary>The fewest tries a job can be given: one, with no retry.</summary>
    public const int MinRetries = 1;

    /// <summary>The most tries a job can be given.</summary>
    public const int MaxRetries = 100;

    /// <summary>Names the handler that does the work.</summary>
    public required string HandlerType { get; init; }

    /// <summary>How often the runtime tries the job before it fails it, from <see cref="MinRetries"/> to <see cref="MaxRetries"/>.</summary>
    public int Retries { get; init; } = DefaultRetries;
}

public sealed record ExclusiveGateway(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    /// <summary>The flow to take when no condition holds.</summary>
    public string? DefaultFlowId { get; init; }
}

public sealed record ParallelGateway(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId);

public sealed record IntermediateTimerCatchEvent(string Id, string? Name, string? ScopeId)
    : FlowNode(Id, Name, ScopeId)
{
    public required TimerSpec Timer { get; init; }
}

public sealed record BoundaryTimerEvent(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    /// <summary>The id of the activity the event is drawn on.</summary>
    public required string AttachedToId { get; init; }

    /// <summary>Whether the timer interrupts the activity or runs beside it.</summary>
    public bool CancelActivity { get; init; } = true;

    public required TimerSpec Timer { get; init; }
}

/// <summary>An embedded sub-process; its content has its <see cref="FlowNode.Id"/> as scope id.</summary>
public sealed record SubProcess(string Id, string? Name, string? ScopeId) : FlowNode(Id, Name, ScopeId)
{
    /// <summary>The none start event inside the sub-process.</summary>
    public required string StartEventId { get; init; }
}
