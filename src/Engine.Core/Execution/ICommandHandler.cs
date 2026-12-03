namespace Engine.Core.Execution;

/// <summary>
/// What one kind of command does to an existing instance, in two steps so that a duplicate or late command
/// costs no copy of the state. Handlers are stateless and shared by every run.
/// </summary>
internal interface ICommandHandler
{
    /// <summary>
    /// Whether the command does nothing once the instance has ended, instead of being refused with
    /// <see cref="ExecutionErrorCode.InstanceNotActive"/>.
    /// </summary>
    bool IgnoredOnceEnded { get; }

    /// <summary>
    /// Finds what the command acts on in the state as it was given, without changing it.
    /// </summary>
    /// <returns><c>null</c> if the command is stale (its job or timer is already gone): there is nothing to do.</returns>
    /// <exception cref="ExecutionException">The command names something the instance never had.</exception>
    CommandTarget? Resolve(InstanceState state, EngineCommand command);

    /// <summary>Applies the command to the working copy; the run then moves the tokens on.</summary>
    void Apply(RunContext ctx, EngineCommand command, CommandTarget target);
}

/// <summary>What a command acts on, found by <see cref="ICommandHandler.Resolve"/>.</summary>
/// <param name="TokenIndex">
/// The index of the token in <see cref="InstanceState.Tokens"/>, which <see cref="InstanceState.DeepClone"/> keeps;
/// -1 for a command on the instance as a whole.
/// </param>
internal readonly record struct CommandTarget(int TokenIndex)
{
    public static CommandTarget Instance { get; } = new(-1);

    /// <summary>The token in a copy of the resolved state.</summary>
    public Token TokenIn(InstanceState state) => state.Tokens[TokenIndex];
}
