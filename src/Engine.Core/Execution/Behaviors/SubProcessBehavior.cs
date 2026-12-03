using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// An embedded sub-process opens a child scope with a token on its start event and makes its own token wait.
/// When the last token in the scope ends, the scope closes and the sub-process token moves on. Its boundary
/// timers are resolved before the scope opens and scheduled after.
/// </summary>
internal sealed class SubProcessBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token)
    {
        var subProcess = (SubProcess)ctx.NodeOf(token);
        if (BoundaryTimerSupport.Resolve(ctx, token) is not { } boundaries)
        {
            return;
        }

        var scope = ctx.OpenScope(token);
        ctx.AddToken(subProcess.StartEventId, scope.Id, null);
        BoundaryTimerSupport.Schedule(ctx, token, boundaries);
    }
}
