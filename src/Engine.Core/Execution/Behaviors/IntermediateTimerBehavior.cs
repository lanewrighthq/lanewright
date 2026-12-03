using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>An intermediate timer catch event makes its token wait for a timer job; firing it leaves the event.</summary>
internal sealed class IntermediateTimerBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token)
    {
        var timer = (IntermediateTimerCatchEvent)ctx.NodeOf(token);
        if (!BoundaryTimerSupport.TryResolveTimer(ctx, token, timer.Id, timer.Timer, out var resolved))
        {
            return;
        }

        // Only a cycle can run out of occurrences, and an intermediate timer cannot be one (deploy validation).
        var occurrence = resolved ?? throw new InvalidOperationException($"The timer of '{timer.Id}' has no occurrence.");

        var jobId = ctx.NewId();
        RunContext.WaitFor(token, WaitKind.Timer, jobId);
        ctx.Emit(new JobScheduled(jobId, JobKind.Timer, timer.Id, occurrence.DueAt, null, 0));
    }
}
