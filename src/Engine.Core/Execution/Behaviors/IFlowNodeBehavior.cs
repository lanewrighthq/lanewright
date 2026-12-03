using System.Collections.Frozen;
using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// What one kind of node does when a token enters it: move the token on, make it wait, or take it away.
/// Behaviors are stateless and shared by every run.
/// </summary>
internal interface IFlowNodeBehavior
{
    void Enter(RunContext ctx, Token token);
}

/// <summary>The behavior of each kind of node.</summary>
internal static class FlowNodeBehaviors
{
    private static readonly FrozenDictionary<Type, IFlowNodeBehavior> ByNodeType =
        new Dictionary<Type, IFlowNodeBehavior>
        {
            [typeof(StartEvent)] = new StartEventBehavior(),
            [typeof(EndEvent)] = new EndEventBehavior(),
            [typeof(UserTask)] = new UserTaskBehavior(),
            [typeof(ServiceTask)] = new ServiceTaskBehavior(),
            [typeof(ExclusiveGateway)] = new ExclusiveGatewayBehavior(),
            [typeof(ParallelGateway)] = new ParallelGatewayBehavior(),
            [typeof(IntermediateTimerCatchEvent)] = new IntermediateTimerBehavior(),
            [typeof(BoundaryTimerEvent)] = new BoundaryTimerBehavior(),
            [typeof(SubProcess)] = new SubProcessBehavior(),
        }.ToFrozenDictionary();

    /// <exception cref="NotSupportedException">No behavior runs this kind of node yet.</exception>
    public static IFlowNodeBehavior For(FlowNode node) =>
        ByNodeType.GetValueOrDefault(node.GetType())
        ?? throw new NotSupportedException($"'{node.Id}' cannot run: {node.GetType().Name} nodes do not run yet.");
}
