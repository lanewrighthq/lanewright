using System.Text.Json.Nodes;
using Engine.Core.Execution.Behaviors;
using Engine.Core.Expressions;
using Engine.Core.Model;

namespace Engine.Core.Execution;

/// <summary>
/// One command's run over a working copy of the state. Tokens enter their nodes one at a time, in the order
/// they were put on them, until each waits, ends or the run's node-entry budget is spent; everything the run
/// changes is recorded as effects. Behaviors change the state only through this class.
/// </summary>
internal sealed class RunContext
{
    private readonly IIdGenerator _ids;
    private readonly List<EngineEffect> _effects = [];
    // Each token with whether it entered its node before: then it enters again without a second activation.
    private readonly Queue<(Token Token, bool Entered)> _work = new();

    // The flows Leave takes, kept so that leaving a node does not allocate; Leave never runs inside itself.
    private readonly List<SequenceFlow> _taken = [];

    // Tokens taken off the state in this run, which must not enter a node if they are still queued.
    private HashSet<Token>? _removed;
    private int _nodeEntries;
    private EvaluationContext? _evaluation;

    /// <param name="state">The working copy; the run changes it.</param>
    public RunContext(ProcessDefinition definition, InstanceState state, DateTimeOffset now, IIdGenerator ids)
    {
        Definition = definition;
        State = state;
        Now = now;
        _ids = ids;
    }

    public ProcessDefinition Definition { get; }

    public InstanceState State { get; }

    /// <summary>The one time the whole command runs at.</summary>
    public DateTimeOffset Now { get; }

    /// <summary>What expressions see: the current variables and <see cref="Now"/>.</summary>
    public EvaluationContext Evaluation =>
        _evaluation is { } evaluation && ReferenceEquals(evaluation.Variables, State.Variables)
            ? evaluation
            : _evaluation = new EvaluationContext(State.Variables, Now);

    public Guid NewId() => _ids.NewId();

    public FlowNode NodeOf(Token token) => Definition.Nodes[token.ElementId];

    public void Emit(EngineEffect effect) => _effects.Add(effect);

    /// <summary>Records a history entry about a token on an element, or with neither, about the whole instance.</summary>
    public void RecordHistory(HistoryKind kind, string? elementId, Guid? tokenId, JsonObject? data = null) =>
        _effects.Add(new HistoryRecorded(kind, elementId, tokenId, Now, data));

    /// <summary>Puts a new token on a node; it enters the node when its turn in the run comes.</summary>
    public Token AddToken(string elementId, Guid scopeInstanceId, string? arrivedViaFlowId)
    {
        var token = new Token
        {
            Id = NewId(),
            ElementId = elementId,
            ScopeInstanceId = scopeInstanceId,
            ArrivedViaFlowId = arrivedViaFlowId,
        };
        State.Tokens.Add(token);
        _work.Enqueue((token, false));
        return token;
    }

    /// <summary>Enters queued tokens into their nodes until no token is left to move.</summary>
    public void Run()
    {
        while (_work.TryDequeue(out var item))
        {
            var token = item.Token;
            if (_removed?.Contains(token) == true)
            {
                continue;
            }

            if (_nodeEntries == ProcessExecutor.MaxNodeEntriesPerCommand)
            {
                StopRun(token);
                return;
            }

            _nodeEntries++;
            var node = NodeOf(token);
            if (!item.Entered)
            {
                RecordHistory(HistoryKind.ElementActivated, node.Id, token.Id);
            }

            FlowNodeBehaviors.For(node).Enter(this, token);
        }
    }

    /// <summary>
    /// Moves a token on along every outgoing flow that has no condition or one that holds, in document order.
    /// If no flow qualifies, or a condition cannot be decided, the token stays with an incident instead.
    /// </summary>
    public void Leave(Token token)
    {
        var node = NodeOf(token);
        _taken.Clear();
        foreach (var flowId in node.Outgoing)
        {
            var flow = Definition.Flows[flowId];
            if (flow.Condition is null)
            {
                _taken.Add(flow);
            }
            else if (EvaluateCondition(token, flow, IncidentResume.Leave) is not { } holds)
            {
                return;
            }
            else if (holds)
            {
                _taken.Add(flow);
            }
        }

        if (_taken.Count == 0)
        {
            RaiseIncident(
                token,
                IncidentCodes.NoOutgoingFlowTaken,
                $"No condition on the flows out of '{node.Id}' holds.",
                IncidentResume.Leave);
            return;
        }

        LeaveVia(token, _taken);
    }

    /// <summary>Leaves along one flow, as an exclusive gateway does; see <see cref="LeaveVia(Token, IReadOnlyList{SequenceFlow})"/>.</summary>
    public void LeaveVia(Token token, SequenceFlow flow)
    {
        _taken.Clear();
        _taken.Add(flow);
        LeaveVia(token, _taken);
    }

    /// <summary>Leaves along every outgoing flow, whatever their conditions, as a parallel gateway does.</summary>
    public void LeaveAlongAll(Token token)
    {
        _taken.Clear();
        foreach (var flowId in NodeOf(token).Outgoing)
        {
            _taken.Add(Definition.Flows[flowId]);
        }

        LeaveVia(token, _taken);
    }

    /// <summary>
    /// The one way a token leaves its node: completes the node, cancels the timers of the boundary events on it,
    /// and moves the token along the first flow; each further flow gets a new token. The tokens enter their nodes
    /// in the order of the flows.
    /// </summary>
    /// <param name="flows">At least one flow out of the token's node.</param>
    /// <remarks>
    /// A split that would give the instance more than <see cref="ProcessExecutor.MaxTokensPerInstance"/> tokens
    /// takes no flow: the token stays on its node with a <see cref="IncidentCodes.TokenLimitExceeded"/> incident
    /// that resumes by leaving again.
    /// </remarks>
    public void LeaveVia(Token token, IReadOnlyList<SequenceFlow> flows)
    {
        if (flows.Count > 1 && State.Tokens.Count + flows.Count - 1 > ProcessExecutor.MaxTokensPerInstance)
        {
            RaiseIncident(
                token,
                IncidentCodes.TokenLimitExceeded,
                $"Leaving '{token.ElementId}' along {flows.Count} flows would give the instance more than "
                + $"{ProcessExecutor.MaxTokensPerInstance} tokens.",
                IncidentResume.Leave);
            return;
        }

        RecordHistory(HistoryKind.ElementCompleted, token.ElementId, token.Id);
        foreach (var boundary in token.Boundaries)
        {
            Emit(new JobCancelled(boundary.JobId));
        }

        token.Boundaries.Clear();
        token.BoundariesScheduled = false;
        token.ElementId = flows[0].TargetId;
        token.ArrivedViaFlowId = flows[0].Id;
        token.Wait = WaitKind.None;
        token.WaitRefId = null;
        _work.Enqueue((token, false));

        for (var i = 1; i < flows.Count; i++)
        {
            AddToken(flows[i].TargetId, token.ScopeInstanceId, flows[i].Id);
        }
    }

    /// <summary>
    /// Completes the token's node and takes the token away, as an end event does. This completes the scope if
    /// the token was its last one.
    /// </summary>
    public void Consume(Token token)
    {
        RecordHistory(HistoryKind.ElementCompleted, token.ElementId, token.Id);
        RemoveToken(token);
        CompleteScopeIfEmpty(token.ScopeInstanceId);
    }

    /// <summary>
    /// Takes a token off the state; if it is queued, it does not enter its node. This never completes the
    /// scope, so a caller can remove tokens and add others (a join) before calling
    /// <see cref="CompleteScopeIfEmpty"/>.
    /// </summary>
    public void RemoveToken(Token token)
    {
        State.Tokens.Remove(token);
        (_removed ??= []).Add(token);
    }

    /// <summary>
    /// The one way a token is cancelled: withdraws what it waits for, records that its element was cancelled
    /// (unless the token had not entered it yet) and takes it off the state without completing the scope.
    /// </summary>
    public void CancelToken(Token token)
    {
        // A token with nothing to wait for is queued: its element was never activated.
        var activated = token.Wait != WaitKind.None;
        switch (token.Wait)
        {
            case WaitKind.UserTask:
                Emit(new UserTaskCancelled(token.WaitRefId!.Value));
                break;
            case WaitKind.Job or WaitKind.Timer:
                Emit(new JobCancelled(token.WaitRefId!.Value));
                break;
            case WaitKind.Incident:
                activated = HadEntered(ResolveIncident(token));
                break;
            case WaitKind.Join:
                TakeBackArrival(token);
                break;
            case WaitKind.SubProcess:
                // Everything inside goes first, nested scopes included, then the scope itself.
                var scopeId = token.WaitRefId!.Value;
                CancelTokensIn(scopeId);
                State.Scopes.RemoveAt(ScopeIndexOf(scopeId));
                break;
        }

        foreach (var boundary in token.Boundaries)
        {
            Emit(new JobCancelled(boundary.JobId));
        }

        token.Boundaries.Clear();

        if (activated)
        {
            RecordHistory(HistoryKind.ElementCancelled, token.ElementId, token.Id);
        }

        RemoveToken(token);
    }

    /// <summary>
    /// Cancels every token that runs directly in a scope instance; sub-process tokens cancel what runs inside
    /// them. Tokens already taken off in this run are skipped.
    /// </summary>
    public void CancelTokensIn(Guid scopeInstanceId)
    {
        // A copy: cancelling a token takes it, and the tokens of the scopes inside it, off the list.
        foreach (var token in State.Tokens.ToArray())
        {
            if (token.ScopeInstanceId == scopeInstanceId && _removed?.Contains(token) != true)
            {
                CancelToken(token);
            }
        }
    }

    /// <summary>Cancels every token, closes every scope and ends the instance.</summary>
    /// <param name="status">How the instance ends.</param>
    /// <param name="data">Details for the history entry of the end.</param>
    public void CancelAllAndEnd(InstanceStatus status, JsonObject? data = null)
    {
        foreach (var token in State.Tokens.ToArray())
        {
            if (_removed?.Contains(token) != true)
            {
                CancelToken(token);
            }
        }

        State.Scopes.Clear();
        State.JoinArrivals.Clear();
        EndInstance(status, data);
    }

    /// <summary>
    /// Opens the scope of a sub-process that the token entered and makes the token wait for it.
    /// </summary>
    /// <returns>The new scope instance.</returns>
    public ScopeInstance OpenScope(Token token)
    {
        var scope = new ScopeInstance { Id = NewId(), ElementId = token.ElementId, ParentTokenId = token.Id };
        State.Scopes.Add(scope);
        WaitFor(token, WaitKind.SubProcess, scope.Id);
        return scope;
    }

    /// <summary>
    /// Completes the scope if no token is left in it. Completing a sub-process's scope removes it and moves the
    /// sub-process token on; completing the process's own scope ends the instance.
    /// </summary>
    /// <exception cref="InvalidOperationException">The instance has no such scope.</exception>
    public void CompleteScopeIfEmpty(Guid scopeInstanceId) => CompleteScopeIfEmpty(scopeInstanceId, InstanceStatus.Completed);

    /// <summary>
    /// What a terminate end event does: completes it, takes its token away, cancels everything else in its scope
    /// instance (nested scopes too), then completes the scope as usual. In the process's own scope the instance
    /// ends as <see cref="InstanceStatus.Terminated"/>.
    /// </summary>
    public void Terminate(Token token)
    {
        RecordHistory(HistoryKind.ElementCompleted, token.ElementId, token.Id);
        RemoveToken(token);
        CancelTokensIn(token.ScopeInstanceId);
        CompleteScopeIfEmpty(token.ScopeInstanceId, InstanceStatus.Terminated);
    }

    /// <summary>
    /// The only way the variables change: each top-level key of <paramref name="incoming"/> is set to a copy of
    /// its value, and a <see cref="HistoryKind.VariablesChanged"/> entry records a copy of what came in.
    /// Nothing happens for <c>null</c> or no variables.
    /// </summary>
    /// <param name="source">The token whose element the variables came from (a task); <c>null</c> for the instance.</param>
    public void MergeVariables(JsonObject? incoming, Token? source)
    {
        if (incoming is null || incoming.Count == 0)
        {
            return;
        }

        foreach (var (name, value) in incoming)
        {
            State.Variables[name] = value?.DeepClone();
        }

        RecordHistory(HistoryKind.VariablesChanged, source?.ElementId, source?.Id, incoming.DeepClone().AsObject());
    }

    /// <summary>Makes a token stay on its node until what it waits for happens.</summary>
    /// <param name="refId">The id of the task, job or incident waited for, if one has an id.</param>
    public static void WaitFor(Token token, WaitKind kind, Guid? refId)
    {
        token.Wait = kind;
        token.WaitRefId = refId;
    }

    /// <summary>Removes the incident a token waits for, so that the token waits for nothing.</summary>
    /// <returns>The incident that was resolved.</returns>
    /// <exception cref="InvalidOperationException">The token waits for no open incident.</exception>
    public IncidentRecord ResolveIncident(Token token)
    {
        var index = token.Wait == WaitKind.Incident
            ? State.Incidents.FindIndex(incident => incident.Id == token.WaitRefId)
            : -1;
        if (index < 0)
        {
            throw new InvalidOperationException($"Token {token.Id} waits for no open incident.");
        }

        var resolved = State.Incidents[index];
        State.Incidents.RemoveAt(index);
        WaitFor(token, WaitKind.None, null);
        Emit(new IncidentResolved(resolved.Id));
        return resolved;
    }

    /// <summary>
    /// Whether the token of a resolved incident had entered its node. Only the loop guard stops tokens before
    /// they do.
    /// </summary>
    public static bool HadEntered(IncidentRecord incident) => incident.Code != IncidentCodes.LoopLimitExceeded;

    /// <summary>Puts a token that waits for nothing back in the queue, so that it enters its node (again).</summary>
    /// <param name="entered">
    /// Whether the token entered the node before: then it runs the node's behavior again without a second
    /// <see cref="HistoryKind.ElementActivated"/>, so the history still pairs per token.
    /// </param>
    /// <exception cref="InvalidOperationException">The token waits for something.</exception>
    public void EnterAgain(Token token, bool entered)
    {
        if (token.Wait != WaitKind.None)
        {
            throw new InvalidOperationException(
                $"Token {token.Id} waits for {token.Wait} and cannot enter '{token.ElementId}' again.");
        }

        _work.Enqueue((token, entered));
    }

    /// <summary>The key of <see cref="InstanceState.JoinArrivals"/> for a parallel gateway in a scope instance.</summary>
    public static string JoinKey(Guid scopeInstanceId, string gatewayId) => $"{scopeInstanceId:N}/{gatewayId}";

    /// <summary>
    /// Makes a token wait at its parallel gateway and counts its arrival on the flow it came by.
    /// </summary>
    /// <returns>How many tokens wait at the gateway, by incoming flow.</returns>
    public IReadOnlyDictionary<string, int> RecordArrival(Token token)
    {
        var flowId = ArrivalFlowOf(token);
        var key = JoinKey(token.ScopeInstanceId, token.ElementId);
        if (!State.JoinArrivals.TryGetValue(key, out var arrivals))
        {
            arrivals = new Dictionary<string, int>(StringComparer.Ordinal);
            State.JoinArrivals.Add(key, arrivals);
        }

        arrivals[flowId] = arrivals.GetValueOrDefault(flowId) + 1;
        WaitFor(token, WaitKind.Join, null);
        return arrivals;
    }

    /// <summary>
    /// Undoes the arrival of a token that waits at a parallel gateway: the count of its flow goes down, and
    /// counts and gateways that reach zero are removed. The token itself is left to the caller.
    /// </summary>
    /// <exception cref="InvalidOperationException">No arrival of the token is counted.</exception>
    public void TakeBackArrival(Token token)
    {
        var flowId = ArrivalFlowOf(token);
        var key = JoinKey(token.ScopeInstanceId, token.ElementId);
        if (!State.JoinArrivals.TryGetValue(key, out var arrivals) || !arrivals.TryGetValue(flowId, out var count))
        {
            throw new InvalidOperationException($"No arrival at '{token.ElementId}' by '{flowId}' is counted.");
        }

        if (count > 1)
        {
            arrivals[flowId] = count - 1;
        }
        else if (arrivals.Remove(flowId) && arrivals.Count == 0)
        {
            State.JoinArrivals.Remove(key);
        }
    }

    /// <summary>Stops a token until the incident is resolved.</summary>
    /// <param name="resumeAt">Where a retry picks the token up: entering its node again, or leaving it.</param>
    public void RaiseIncident(Token token, string code, string message, IncidentResume resumeAt, Guid? jobId = null)
    {
        var id = NewId();
        State.Incidents.Add(new IncidentRecord(id, token.Id, token.ElementId, jobId, code, message, resumeAt));
        WaitFor(token, WaitKind.Incident, id);
        Emit(new IncidentRaised(id, token.ElementId, jobId, code, message));
    }

    public void EndInstance(InstanceStatus status, JsonObject? data = null)
    {
        State.Status = status;
        RecordHistory(HistoryKind.InstanceEnded, null, null, data);
        Emit(new InstanceEnded(status, Now));
    }

    public ExecutionResult ToResult() => new(State, _effects);

    /// <summary>Evaluates the condition of a flow out of the token's node.</summary>
    /// <param name="resumeAt">Where a retry resumes if the condition cannot be decided.</param>
    /// <returns>
    /// Whether the condition holds; <c>null</c> if it could not be decided, and the token now has a
    /// <see cref="IncidentCodes.ConditionError"/> incident naming the flow.
    /// </returns>
    public bool? EvaluateCondition(Token token, SequenceFlow flow, IncidentResume resumeAt)
    {
        object? value;
        try
        {
            value = flow.Condition!.Evaluate(Evaluation);
        }
        catch (ExpressionEvaluationException exception)
        {
            RaiseIncident(
                token,
                IncidentCodes.ConditionError,
                $"The condition on flow '{flow.Id}' failed: {exception.Message}",
                resumeAt);
            return null;
        }

        if (value is bool holds)
        {
            return holds;
        }

        RaiseIncident(
            token,
            IncidentCodes.ConditionError,
            $"The condition on flow '{flow.Id}' gave {value?.GetType().Name ?? "null"}, not true or false.",
            resumeAt);
        return null;
    }

    // The budget is spent: this token and every one still queued get an incident, so that no token is left
    // that neither moves nor waits for something. Retrying an incident moves its token on.
    private void StopRun(Token token)
    {
        var message =
            $"The command entered {ProcessExecutor.MaxNodeEntriesPerCommand} nodes without reaching a wait state; the process may loop.";
        RaiseIncident(token, IncidentCodes.LoopLimitExceeded, message, IncidentResume.Enter);
        while (_work.TryDequeue(out var queued))
        {
            if (_removed?.Contains(queued.Token) != true)
            {
                RaiseIncident(queued.Token, IncidentCodes.LoopLimitExceeded, message, IncidentResume.Enter);
            }
        }
    }

    // rootEnd: how the instance ends if this is the process's own scope.
    private void CompleteScopeIfEmpty(Guid scopeInstanceId, InstanceStatus rootEnd)
    {
        var index = ScopeIndexOf(scopeInstanceId);
        foreach (var token in State.Tokens)
        {
            if (token.ScopeInstanceId == scopeInstanceId)
            {
                return;
            }
        }

        var scope = State.Scopes[index];
        State.Scopes.RemoveAt(index);
        if (scope.ParentTokenId is not { } parentId)
        {
            EndInstance(rootEnd);
            return;
        }

        var parent = State.Tokens.Find(candidate => candidate.Id == parentId);
        if (parent is not { Wait: WaitKind.SubProcess } || parent.WaitRefId != scope.Id)
        {
            throw new InvalidOperationException($"No token waits for the scope {scope.Id} of '{scope.ElementId}'.");
        }

        Leave(parent);
    }

    private int ScopeIndexOf(Guid scopeInstanceId)
    {
        var index = State.Scopes.FindIndex(candidate => candidate.Id == scopeInstanceId);
        return index >= 0 ? index : throw new InvalidOperationException($"The instance has no scope {scopeInstanceId}.");
    }

    private static string ArrivalFlowOf(Token token) =>
        token.ArrivedViaFlowId
        ?? throw new InvalidOperationException($"Token {token.Id} came to '{token.ElementId}' by no flow.");
}
