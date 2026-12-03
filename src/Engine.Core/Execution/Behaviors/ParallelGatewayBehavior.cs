using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// A parallel gateway waits until a token has come by each of its incoming flows, then sends the token that
/// came last along every outgoing flow and lets one waiting token per other flow go. A token that came by a
/// flow that already has one waiting stays for a later firing. With one incoming flow it forks at once.
/// </summary>
internal sealed class ParallelGatewayBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token)
    {
        var gateway = (ParallelGateway)ctx.NodeOf(token);
        if (gateway.Incoming.Count <= 1)
        {
            ctx.LeaveAlongAll(token);
            return;
        }

        var arrivals = ctx.RecordArrival(token);
        foreach (var flowId in gateway.Incoming)
        {
            if (arrivals.GetValueOrDefault(flowId) == 0)
            {
                return;
            }
        }

        // One waiting token per incoming flow is used up. The arriving token stands for its own flow and moves on;
        // for each other flow the earliest waiting token in the state completes the join and goes. So every token
        // that entered the join completes it, and the scope never looks empty in between.
        foreach (var flowId in gateway.Incoming)
        {
            if (flowId == token.ArrivedViaFlowId)
            {
                continue;
            }

            var arrived = WaitingToken(ctx.State, token.ScopeInstanceId, gateway.Id, flowId);
            ctx.TakeBackArrival(arrived);
            ctx.RecordHistory(HistoryKind.ElementCompleted, gateway.Id, arrived.Id);
            ctx.RemoveToken(arrived);
        }

        ctx.TakeBackArrival(token);
        RunContext.WaitFor(token, WaitKind.None, null);
        ctx.LeaveAlongAll(token);
    }

    private static Token WaitingToken(InstanceState state, Guid scopeInstanceId, string gatewayId, string flowId)
    {
        foreach (var candidate in state.Tokens)
        {
            if (candidate.Wait == WaitKind.Join
                && candidate.ScopeInstanceId == scopeInstanceId
                && candidate.ElementId == gatewayId
                && candidate.ArrivedViaFlowId == flowId)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"An arrival at '{gatewayId}' by '{flowId}' is counted, but no token waits.");
    }
}
