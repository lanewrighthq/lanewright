using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// A none end event takes its token away; the last token of a scope completes the scope. A terminate end event
/// also cancels everything else in its scope instance first.
/// </summary>
internal sealed class EndEventBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token)
    {
        if (((EndEvent)ctx.NodeOf(token)).IsTerminate)
        {
            ctx.Terminate(token);
            return;
        }

        ctx.Consume(token);
    }
}
