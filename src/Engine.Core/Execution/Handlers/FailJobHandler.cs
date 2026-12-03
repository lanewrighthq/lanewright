namespace Engine.Core.Execution.Handlers;

/// <summary>Stops the token of a job that used up its retries with an incident.</summary>
internal sealed class FailJobHandler : JobCommandHandler<FailJob>
{
    protected override Guid JobIdOf(FailJob command) => command.JobId;

    // The runtime consumes the failed job, so there is nothing to cancel.
    protected override void Apply(RunContext ctx, FailJob command, CommandTarget target) =>
        ctx.RaiseIncident(
            target.TokenIn(ctx.State),
            IncidentCodes.JobFailed,
            Shortened(command.ErrorMessage),
            IncidentResume.Enter,
            command.JobId);

    // A stack trace would otherwise fill the state. The cut never splits a surrogate pair.
    private static string Shortened(string message)
    {
        const int Max = ProcessExecutor.MaxErrorMessageLength;
        if (message.Length <= Max)
        {
            return message;
        }

        var keep = Max - 1;
        if (char.IsHighSurrogate(message[keep - 1]))
        {
            keep--;
        }

        return string.Concat(message.AsSpan(0, keep), "…");
    }
}
