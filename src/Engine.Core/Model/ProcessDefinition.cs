using System.Collections.Frozen;

namespace Engine.Core.Model;

/// <summary>
/// An executable process. It is immutable and thread-safe, so one instance serves every execution;
/// the lookups the engine needs are built once.
/// </summary>
public sealed class ProcessDefinition
{
    // The key of the process itself in the scope lookup; no element can have an empty id.
    private const string RootScope = "";

    private readonly FrozenDictionary<string, IReadOnlyList<FlowNode>> _nodesByScope;
    private readonly FrozenDictionary<string, IReadOnlyList<BoundaryTimerEvent>> _boundariesByActivity;

    /// <param name="key">The id of the process.</param>
    /// <param name="name">The name of the process.</param>
    /// <param name="nodes">Every node of every scope, in document order within a scope, with unique ids.</param>
    /// <param name="flows">Every sequence flow of every scope, with unique ids.</param>
    internal ProcessDefinition(
        string key, string? name, IReadOnlyList<FlowNode> nodes, IReadOnlyList<SequenceFlow> flows)
    {
        Key = key;
        Name = name;
        Nodes = nodes.ToFrozenDictionary(node => node.Id, StringComparer.Ordinal);
        Flows = flows.ToFrozenDictionary(flow => flow.Id, StringComparer.Ordinal);
        _nodesByScope = Group(nodes, node => node.ScopeId ?? RootScope);
        _boundariesByActivity = Group(nodes.OfType<BoundaryTimerEvent>(), boundary => boundary.AttachedToId);

        var rootStarts = NodesInScope(null).OfType<StartEvent>().ToList();
        NoneStartEventId = rootStarts.FirstOrDefault(start => start.Timer is null)?.Id;
        TimerStartEvents = [.. rootStarts.Where(start => start.Timer is not null)];
    }

    public string Key { get; }

    public string? Name { get; }

    /// <summary>The nodes of all scopes by id.</summary>
    public IReadOnlyDictionary<string, FlowNode> Nodes { get; }

    /// <summary>The sequence flows of all scopes by id.</summary>
    public IReadOnlyDictionary<string, SequenceFlow> Flows { get; }

    /// <summary>The none start event of the process; <c>null</c> if only timers start it.</summary>
    public string? NoneStartEventId { get; }

    /// <summary>The timer start events of the process, in document order.</summary>
    public IReadOnlyList<StartEvent> TimerStartEvents { get; }

    /// <summary>The boundary events attached to an activity, in document order.</summary>
    public IReadOnlyList<BoundaryTimerEvent> BoundariesOf(string activityId) =>
        _boundariesByActivity.GetValueOrDefault(activityId, []);

    /// <summary>The nodes directly in a scope, in document order.</summary>
    /// <param name="scopeId">The id of a sub-process, or <c>null</c> for the process itself.</param>
    public IReadOnlyList<FlowNode> NodesInScope(string? scopeId) =>
        _nodesByScope.GetValueOrDefault(scopeId ?? RootScope, []);

    private static FrozenDictionary<string, IReadOnlyList<T>> Group<T>(IEnumerable<T> items, Func<T, string> key) =>
        items.GroupBy(key, StringComparer.Ordinal)
            .ToFrozenDictionary(group => group.Key, group => (IReadOnlyList<T>)[.. group], StringComparer.Ordinal);
}
