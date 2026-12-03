using System.Text.Json.Nodes;
using Engine.Core.Timers;

namespace Engine.Core.Execution;

public enum InstanceStatus
{
    Active,
    Completed,
    Terminated,
    Cancelled,
}

/// <summary>What a token is waiting for.</summary>
public enum WaitKind
{
    /// <summary>Nothing: the token is moving, or will enter its element next.</summary>
    None,
    UserTask,
    Job,
    Timer,

    /// <summary>The scope that a sub-process token opened to complete.</summary>
    SubProcess,

    /// <summary>Tokens on the other incoming flows of a parallel gateway.</summary>
    Join,

    /// <summary>An incident to be resolved; <see cref="Token.WaitRefId"/> is its id.</summary>
    Incident,
}

/// <summary>A position in a running instance.</summary>
public sealed class Token
{
    public Guid Id { get; set; }

    /// <summary>The node the token is on.</summary>
    public required string ElementId { get; set; }

    /// <summary>The <see cref="ScopeInstance"/> the token runs in.</summary>
    public Guid ScopeInstanceId { get; set; }

    /// <summary>The sequence flow the token took to its node; <c>null</c> on a start event.</summary>
    public string? ArrivedViaFlowId { get; set; }

    public WaitKind Wait { get; set; }

    /// <summary>The id of the task, job, incident or sub-process scope instance the token waits for.</summary>
    public Guid? WaitRefId { get; set; }

    /// <summary>The timer jobs of the boundary events on the token's activity.</summary>
    public List<BoundaryTimerRef> Boundaries { get; set; } = [];

    /// <summary>
    /// Whether the boundary timers of the token's activity were scheduled for this activity instance; entering
    /// the activity again after an incident does not schedule them again. Cleared when the token leaves.
    /// </summary>
    public bool BoundariesScheduled { get; set; }

    internal Token Clone() => new()
    {
        Id = Id,
        ElementId = ElementId,
        ScopeInstanceId = ScopeInstanceId,
        ArrivedViaFlowId = ArrivedViaFlowId,
        Wait = Wait,
        WaitRefId = WaitRefId,
        Boundaries = [.. Boundaries],
        BoundariesScheduled = BoundariesScheduled,
    };
}

/// <param name="JobId">The scheduled timer job.</param>
/// <param name="BoundaryId">The boundary event the timer belongs to.</param>
/// <param name="RemainingRepetitions">
/// How many more times a cycle fires after this job (0 for a one-off timer); <c>null</c> for no limit.
/// </param>
public sealed record BoundaryTimerRef(Guid JobId, string BoundaryId, int? RemainingRepetitions)
{
    /// <summary>When the job is due; the next firing of a cycle counts from it, not from when it fired.</summary>
    public DateTimeOffset DueAt { get; init; }

    /// <summary>The cycle the timer belongs to, which gives its next firing; <c>null</c> for a one-off timer.</summary>
    public TimerCycle? Cycle { get; init; }
}

/// <summary>A running instance of the process itself or of a sub-process in it.</summary>
public sealed class ScopeInstance
{
    public Guid Id { get; set; }

    /// <summary>The sub-process; <c>null</c> for the process itself.</summary>
    public string? ElementId { get; set; }

    /// <summary>The token on the sub-process that waits for this scope; <c>null</c> for the process itself.</summary>
    public Guid? ParentTokenId { get; set; }

    internal ScopeInstance Clone() => new() { Id = Id, ElementId = ElementId, ParentTokenId = ParentTokenId };
}

/// <summary>A problem that stops a token until someone resolves it.</summary>
/// <param name="TokenId">The token that waits for the incident.</param>
/// <param name="ElementId">The node the token is on.</param>
/// <param name="JobId">The job that failed, if a job did.</param>
/// <param name="Code">One of <see cref="IncidentCodes"/>.</param>
/// <param name="ResumeAt">Where a retry picks the token up again.</param>
public sealed record IncidentRecord(
    Guid Id, Guid TokenId, string ElementId, Guid? JobId, string Code, string Message, IncidentResume ResumeAt);

/// <summary>Where a retried incident picks its token up again.</summary>
public enum IncidentResume
{
    /// <summary>The token enters its node again, as if it had just arrived.</summary>
    Enter,

    /// <summary>
    /// The node's work is done and only leaving it failed, so only leaving is tried again: entering would, for
    /// instance, create a second user task.
    /// </summary>
    Leave,
}

/// <summary>
/// The values of <see cref="IncidentRecord.Code"/>; stable, for programs to act on. Each says where a retry
/// resumes (<see cref="IncidentRecord.ResumeAt"/>).
/// </summary>
public static class IncidentCodes
{
    /// <summary>No outgoing flow of a node had its condition hold. Resumes at <see cref="IncidentResume.Leave"/>.</summary>
    public const string NoOutgoingFlowTaken = nameof(NoOutgoingFlowTaken);

    /// <summary>
    /// A condition on a flow out of a node could not be evaluated, or did not give true or false. Raised while
    /// leaving a node, it resumes at <see cref="IncidentResume.Leave"/>; raised while an exclusive gateway
    /// chooses, at <see cref="IncidentResume.Enter"/> (choosing again has no side effects).
    /// </summary>
    public const string ConditionError = nameof(ConditionError);

    /// <summary>
    /// No condition on the flows out of an exclusive gateway holds and it has no default flow. Resumes at
    /// <see cref="IncidentResume.Enter"/>: the gateway chooses again with the current variables.
    /// </summary>
    public const string NoMatchingCondition = nameof(NoMatchingCondition);

    /// <summary>
    /// A timer of a node, or of a boundary event on an activity, could not be resolved to a due date. Raised on
    /// the token of the node or the activity; resumes at <see cref="IncidentResume.Enter"/>, and nothing was
    /// started.
    /// </summary>
    public const string TimerError = nameof(TimerError);

    /// <summary>
    /// The assignee or the candidate groups of a user task could not be evaluated. Resumes at
    /// <see cref="IncidentResume.Enter"/>: no task was created, so the node is entered again.
    /// </summary>
    public const string AssignmentError = nameof(AssignmentError);

    /// <summary>
    /// A service job used up its retries. Resumes at <see cref="IncidentResume.Enter"/>: the node is entered
    /// again, which schedules a new job.
    /// </summary>
    public const string JobFailed = nameof(JobFailed);

    /// <summary>
    /// Leaving a node along more than one flow would have given the instance more than
    /// <see cref="ProcessExecutor.MaxTokensPerInstance"/> tokens, so no flow was taken. Resumes at
    /// <see cref="IncidentResume.Leave"/>: the split is tried again.
    /// </summary>
    public const string TokenLimitExceeded = nameof(TokenLimitExceeded);

    /// <summary>
    /// One command entered <see cref="ProcessExecutor.MaxNodeEntriesPerCommand"/> nodes, and this token was to
    /// enter the next; the process probably loops without a wait state. Resumes at
    /// <see cref="IncidentResume.Enter"/>: the token never entered its node.
    /// </summary>
    public const string LoopLimitExceeded = nameof(LoopLimitExceeded);
}

/// <summary>
/// Everything about one process instance that a command can change. The executor works on a copy, so a state
/// that was handed to it is never changed.
/// </summary>
public sealed class InstanceState
{
    /// <summary>The <see cref="SchemaVersion"/> this version of the engine writes and reads.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The version of the stored shape of the state; a state stored without one is version 1.</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public Guid InstanceId { get; set; }

    /// <summary>The <see cref="Model.ProcessDefinition.Key"/> of the process.</summary>
    public required string DefinitionKey { get; set; }

    public string? BusinessKey { get; set; }

    public InstanceStatus Status { get; set; }

    /// <summary>The variables of the instance. The executor changes them in place and never replaces them.</summary>
    public JsonObject Variables { get; set; } = [];

    public List<ScopeInstance> Scopes { get; set; } = [];

    public List<Token> Tokens { get; set; } = [];

    public List<IncidentRecord> Incidents { get; set; } = [];

    /// <summary>
    /// Whether a token waits for the job: if none does, a command about the job is stale and its job row is only to
    /// be deleted. The engine and the runtime decide this the same way, here.
    /// </summary>
    public bool AwaitsJob(Guid jobId) => IndexOfJobWaiter(jobId) >= 0;

    /// <summary>The index in <see cref="Tokens"/> of the token that waits for the job, or -1.</summary>
    internal int IndexOfJobWaiter(Guid jobId) =>
        Tokens.FindIndex(token => token.Wait == WaitKind.Job && token.WaitRefId == jobId);

    /// <summary>
    /// The tokens waiting at parallel gateways: by <c>$"{scopeInstanceId:N}/{gatewayId}"</c>, then by incoming
    /// flow id, how many tokens came that way.
    /// </summary>
    public Dictionary<string, Dictionary<string, int>> JoinArrivals { get; set; } = [];

    /// <summary>A copy that shares nothing mutable with this state.</summary>
    public InstanceState DeepClone()
    {
        var joinArrivals = new Dictionary<string, Dictionary<string, int>>(JoinArrivals.Count, JoinArrivals.Comparer);
        foreach (var (key, arrivals) in JoinArrivals)
        {
            joinArrivals.Add(key, new Dictionary<string, int>(arrivals, arrivals.Comparer));
        }

        // The records in the lists are immutable, so the lists are copied but the records are shared.
        return new InstanceState
        {
            SchemaVersion = SchemaVersion,
            InstanceId = InstanceId,
            DefinitionKey = DefinitionKey,
            BusinessKey = BusinessKey,
            Status = Status,
            Variables = Variables.DeepClone().AsObject(),
            Scopes = Scopes.ConvertAll(scope => scope.Clone()),
            Tokens = Tokens.ConvertAll(token => token.Clone()),
            Incidents = [.. Incidents],
            JoinArrivals = joinArrivals,
        };
    }
}
