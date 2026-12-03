using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// A service task hands its work to the runtime as a job and makes its token wait for
/// <see cref="CompleteJob"/> or <see cref="FailJob"/>. Its boundary timers are resolved before the job is
/// scheduled and scheduled after it.
/// </summary>
internal sealed class ServiceTaskBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token)
    {
        var task = (ServiceTask)ctx.NodeOf(token);
        if (BoundaryTimerSupport.Resolve(ctx, token) is not { } boundaries)
        {
            return;
        }

        var jobId = ctx.NewId();
        RunContext.WaitFor(token, WaitKind.Job, jobId);
        ctx.Emit(new JobScheduled(jobId, JobKind.Service, task.Id, ctx.Now, task.HandlerType, task.Retries));
        BoundaryTimerSupport.Schedule(ctx, token, boundaries);
    }
}
