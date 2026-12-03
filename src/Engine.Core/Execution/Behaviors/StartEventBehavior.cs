namespace Engine.Core.Execution.Behaviors;

/// <summary>A start event passes its token on at once.</summary>
internal sealed class StartEventBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token) => ctx.Leave(token);
}
