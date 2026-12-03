using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// An exclusive gateway takes the first flow, in document order, whose condition holds; a flow without a
/// condition holds. The default flow is taken only if none does. Many incoming flows just merge: every token
/// passes on its own.
/// </summary>
internal sealed class ExclusiveGatewayBehavior : IFlowNodeBehavior
{
    // Choosing has no side effects, so the incidents resume by entering the gateway again.
    public void Enter(RunContext ctx, Token token)
    {
        var gateway = (ExclusiveGateway)ctx.NodeOf(token);
        foreach (var flowId in gateway.Outgoing)
        {
            if (flowId == gateway.DefaultFlowId)
            {
                continue;
            }

            var flow = ctx.Definition.Flows[flowId];
            if (flow.Condition is not null)
            {
                switch (ctx.EvaluateCondition(token, flow, IncidentResume.Enter))
                {
                    case null:
                        return;
                    case false:
                        continue;
                }
            }

            ctx.LeaveVia(token, flow);
            return;
        }

        if (gateway.DefaultFlowId is { } defaultFlowId)
        {
            ctx.LeaveVia(token, ctx.Definition.Flows[defaultFlowId]);
            return;
        }

        ctx.RaiseIncident(
            token,
            IncidentCodes.NoMatchingCondition,
            $"No condition on the flows out of '{gateway.Id}' holds, and it has no default flow.",
            IncidentResume.Enter);
    }
}
