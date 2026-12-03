using System.Text.Json.Nodes;

namespace Engine.Core.Execution.Handlers;

/// <summary>
/// A command about the job a token waits for. Jobs are delivered at least once, so a command for a job nobody
/// waits for any more (already done, cancelled, or of an instance that has ended) is stale, never an error.
/// </summary>
internal abstract class JobCommandHandler<TCommand> : CommandHandler<TCommand>
    where TCommand : EngineCommand
{
    public override bool IgnoredOnceEnded => true;

    protected sealed override CommandTarget? Resolve(InstanceState state, TCommand command)
    {
        var jobId = JobIdOf(command);
        var index = state.IndexOfJobWaiter(jobId);
        if (index < 0)
        {
            return null;
        }

        // A stale command does nothing, so only a live one needs its variables checked.
        IncomingVariables.Validate(VariablesOf(command));
        return new CommandTarget(index);
    }

    protected abstract Guid JobIdOf(TCommand command);

    /// <summary>The variables the command brings, if it brings any.</summary>
    protected virtual JsonObject? VariablesOf(TCommand command) => null;
}
