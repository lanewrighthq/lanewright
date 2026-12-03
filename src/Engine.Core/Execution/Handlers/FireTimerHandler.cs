using Engine.Core.Execution.Behaviors;

namespace Engine.Core.Execution.Handlers;

/// <summary>
/// Fires a timer job: the one an intermediate timer event waits for, or a boundary timer of an activity. A timer
/// nobody waits for any more (its activity finished, it was cancelled, or the instance ended) is stale.
/// </summary>
internal sealed class FireTimerHandler : CommandHandler<FireTimer>
{
    public override bool IgnoredOnceEnded => true;

    protected override CommandTarget? Resolve(InstanceState state, FireTimer command)
    {
        var index = state.Tokens.FindIndex(token =>
            (token.Wait == WaitKind.Timer && token.WaitRefId == command.JobId) || HoldsTimer(token, command.JobId));
        return index >= 0 ? new CommandTarget(index) : null;
    }

    protected override void Apply(RunContext ctx, FireTimer command, CommandTarget target)
    {
        var token = target.TokenIn(ctx.State);
        if (token.Wait == WaitKind.Timer && token.WaitRefId == command.JobId)
        {
            ctx.Leave(token);
        }
        else
        {
            BoundaryTimerSupport.Fire(ctx, token, command.JobId);
        }
    }

    private static bool HoldsTimer(Token token, Guid jobId)
    {
        foreach (var boundary in token.Boundaries)
        {
            if (boundary.JobId == jobId)
            {
                return true;
            }
        }

        return false;
    }
}
