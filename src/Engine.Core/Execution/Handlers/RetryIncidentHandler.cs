namespace Engine.Core.Execution.Handlers;

/// <summary>
/// Resolves an incident and picks its token up where the incident says: entering its node again, or only
/// leaving it (<see cref="IncidentRecord.ResumeAt"/>).
/// </summary>
internal sealed class RetryIncidentHandler : CommandHandler<RetryIncident>
{
    // An incident is open exactly as long as a token waits for it; a resolved one is gone for good.
    protected override CommandTarget? Resolve(InstanceState state, RetryIncident command)
    {
        var index = state.Tokens.FindIndex(
            token => token.Wait == WaitKind.Incident && token.WaitRefId == command.IncidentId);
        return index >= 0
            ? new CommandTarget(index)
            : throw new ExecutionException(
                ExecutionErrorCode.IncidentNotFound,
                $"Instance {state.InstanceId} has no open incident {command.IncidentId}.");
    }

    protected override void Apply(RunContext ctx, RetryIncident command, CommandTarget target)
    {
        var token = target.TokenIn(ctx.State);
        var incident = ctx.ResolveIncident(token);
        if (incident.ResumeAt == IncidentResume.Leave)
        {
            ctx.Leave(token);
        }
        else
        {
            ctx.EnterAgain(token, RunContext.HadEntered(incident));
        }
    }
}
