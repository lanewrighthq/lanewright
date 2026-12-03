namespace Engine.Core.Execution.Handlers;

/// <summary>The handler of one command type, which sees the command as that type.</summary>
internal abstract class CommandHandler<TCommand> : ICommandHandler
    where TCommand : EngineCommand
{
    public virtual bool IgnoredOnceEnded => false;

    public CommandTarget? Resolve(InstanceState state, EngineCommand command) => Resolve(state, (TCommand)command);

    public void Apply(RunContext ctx, EngineCommand command, CommandTarget target) =>
        Apply(ctx, (TCommand)command, target);

    /// <inheritdoc cref="ICommandHandler.Resolve"/>
    protected abstract CommandTarget? Resolve(InstanceState state, TCommand command);

    /// <inheritdoc cref="ICommandHandler.Apply"/>
    protected abstract void Apply(RunContext ctx, TCommand command, CommandTarget target);
}
