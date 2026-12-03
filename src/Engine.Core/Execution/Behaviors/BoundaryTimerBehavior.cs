namespace Engine.Core.Execution.Behaviors;

/// <summary>A token on a boundary event, put there by its timer firing, moves on at once.</summary>
internal sealed class BoundaryTimerBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token) => ctx.Leave(token);
}
