using System.Collections.Frozen;
using System.Text.Json.Nodes;
using Engine.Core.Execution.Handlers;
using Engine.Core.Model;

namespace Engine.Core.Execution;

/// <summary>
/// Runs commands against process instances as a pure function: state and command in, new state and effects
/// out. It keeps no state of its own, so one executor serves every instance and thread.
/// </summary>
/// <remarks>
/// The runtime that calls it must keep the caller contract in <c>src/Engine.Core/CONTRACT.md</c>: apply the
/// effects in order in the state's transaction, delete the job a job or timer command names even when nothing
/// changed, re-execute on a version conflict, treat a returned state as read-only, and pass the definition
/// version the instance started on.
/// </remarks>
public sealed class ProcessExecutor(TimeProvider time, IIdGenerator ids)
{
    /// <summary>How many nodes one command may enter before the run stops with an incident.</summary>
    public const int MaxNodeEntriesPerCommand = 1000;

    /// <summary>
    /// How many tokens an instance may have. A split that would make more creates none and stops its token
    /// with a <see cref="IncidentCodes.TokenLimitExceeded"/> incident.
    /// </summary>
    public const int MaxTokensPerInstance = 1000;

    /// <summary>
    /// How deeply the variables a command brings may nest objects and arrays, the variables object itself
    /// counted. Deeper variables are refused with <see cref="ExecutionErrorCode.InvalidVariables"/>.
    /// </summary>
    public const int MaxVariableDepth = 32;

    /// <summary>How long the error message of a <see cref="FailJob"/> may be in the incident; a longer one is cut.</summary>
    public const int MaxErrorMessageLength = 4000;

    // The handler of each command other than StartInstance.
    private static readonly FrozenDictionary<Type, ICommandHandler> Handlers =
        new Dictionary<Type, ICommandHandler>
        {
            [typeof(CompleteUserTask)] = new CompleteUserTaskHandler(),
            [typeof(CompleteJob)] = new CompleteJobHandler(),
            [typeof(FailJob)] = new FailJobHandler(),
            [typeof(RetryIncident)] = new RetryIncidentHandler(),
            [typeof(FireTimer)] = new FireTimerHandler(),
            [typeof(SetVariables)] = new SetVariablesHandler(),
            [typeof(CancelInstance)] = new CancelInstanceHandler(),
        }.ToFrozenDictionary();

    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly IIdGenerator _ids = ids ?? throw new ArgumentNullException(nameof(ids));

    /// <summary>
    /// Applies a command and moves the tokens on until each one waits or the instance ends. A run that stops
    /// with incidents still returns its state: what happened before the incidents is kept. A stale command
    /// (its job or timer is already gone, even because the instance ended) returns the given state and no
    /// effects.
    /// </summary>
    /// <param name="definition">
    /// The process the instance started on, in the version it started on: every element a token of the state is on
    /// must be one of its nodes.
    /// </param>
    /// <param name="state">The instance; <c>null</c> for <see cref="StartInstance"/>. It is not changed.</param>
    /// <exception cref="ArgumentException">
    /// The state is of another process, or a token is on an element the definition does not have (another version).
    /// </exception>
    /// <exception cref="ExecutionException">The command does not apply to this instance.</exception>
    public ExecutionResult Execute(ProcessDefinition definition, InstanceState? state, EngineCommand command)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(command);

        if (command is StartInstance start)
        {
            return state is null
                ? Start(definition, start)
                : throw new ExecutionException(
                    ExecutionErrorCode.InstanceAlreadyStarted, $"Instance {state.InstanceId} has already started.");
        }

        ArgumentNullException.ThrowIfNull(state);
        if (state.DefinitionKey != definition.Key)
        {
            throw new ArgumentException(
                $"The state is of process '{state.DefinitionKey}', not of '{definition.Key}'.", nameof(state));
        }

        var handler = HandlerFor(command);
        foreach (var token in state.Tokens)
        {
            if (!definition.Nodes.ContainsKey(token.ElementId))
            {
                throw new ArgumentException(
                    $"A token is on '{token.ElementId}', which process '{definition.Key}' does not have; "
                    + "the state belongs to another version of it.",
                    nameof(state));
            }
        }

        if (state.Status != InstanceStatus.Active)
        {
            return handler.IgnoredOnceEnded
                ? new ExecutionResult(state, [])
                : throw new ExecutionException(
                    ExecutionErrorCode.InstanceNotActive, $"Instance {state.InstanceId} is {state.Status}, not active.");
        }

        return Run(definition, state, command, handler);
    }

    /// <summary>
    /// Runs a command on an active instance of the definition in two steps: the handler resolves the command's
    /// target on the given state, so an unknown target throws and a stale one returns that state, both without
    /// a copy; only then is the state copied and the command applied and run.
    /// </summary>
    internal ExecutionResult Run(
        ProcessDefinition definition, InstanceState state, EngineCommand command, ICommandHandler handler)
    {
        if (handler.Resolve(state, command) is not { } target)
        {
            return new ExecutionResult(state, []);
        }

        var ctx = new RunContext(definition, state.DeepClone(), _time.GetUtcNow(), _ids);
        handler.Apply(ctx, command, target);
        ctx.Run();
        return ctx.ToResult();
    }

    private static ICommandHandler HandlerFor(EngineCommand command) =>
        Handlers.GetValueOrDefault(command.GetType())
        ?? throw new NotSupportedException($"{command.GetType().Name} commands do not run yet.");

    private ExecutionResult Start(ProcessDefinition definition, StartInstance command)
    {
        var startEventId = StartEventOf(definition, command.StartEventId);
        IncomingVariables.Validate(command.Variables);
        var state = new InstanceState
        {
            InstanceId = command.InstanceId,
            DefinitionKey = definition.Key,
            BusinessKey = command.BusinessKey,
            Status = InstanceStatus.Active,
            Variables = command.Variables?.DeepClone().AsObject() ?? [],
        };
        var root = new ScopeInstance { Id = _ids.NewId() };
        state.Scopes.Add(root);

        var ctx = new RunContext(definition, state, _time.GetUtcNow(), _ids);
        // Finished instances leave the runtime's tables, so the history keeps how this one began.
        ctx.RecordHistory(HistoryKind.InstanceStarted, null, null, new JsonObject
        {
            ["businessKey"] = command.BusinessKey,
            ["startEventId"] = startEventId,
            ["variables"] = state.Variables.DeepClone(),
        });
        ctx.AddToken(startEventId, root.Id, null);
        ctx.Run();
        return ctx.ToResult();
    }

    private static string StartEventOf(ProcessDefinition definition, string? requested)
    {
        if (requested is null)
        {
            return definition.NoneStartEventId ?? throw new ExecutionException(
                ExecutionErrorCode.UnknownStartEvent,
                $"Process '{definition.Key}' has no none start event; name the start event to start at.");
        }

        return definition.Nodes.GetValueOrDefault(requested) is StartEvent { ScopeId: null }
            ? requested
            : throw new ExecutionException(
                ExecutionErrorCode.UnknownStartEvent, $"'{requested}' is not a start event of process '{definition.Key}'.");
    }
}
