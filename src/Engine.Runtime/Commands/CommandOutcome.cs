namespace Engine.Runtime.Commands;

/// <summary>
/// What became of a command inside the runtime. A client sees only <see cref="CommandStatus.Applied"/> and
/// <see cref="CommandStatus.Duplicate"/>: <see cref="Unchanged"/> is applied for it, and <see cref="JobGone"/> comes
/// only to the worker, for a job command.
/// </summary>
internal enum CommandOutcome
{
    /// <summary>The command was carried out and stored.</summary>
    Applied,

    /// <summary>
    /// The command changed nothing, and that is no error: it was stale (a late job or timer), or it asked for nothing
    /// (an empty variables patch). A client is told it was applied.
    /// </summary>
    Unchanged,

    /// <summary>A command with the same idempotency key was applied before; this one changed nothing.</summary>
    Duplicate,

    /// <summary>
    /// The job the command was to consume is no longer the caller's: its lease ran out and another worker holds the
    /// job now, or the job is gone. Nothing was stored. Only a command with a job lease gets this.
    /// </summary>
    JobGone,
}

/// <summary>The processor's answer: the instance the command went to and what became of it.</summary>
/// <param name="InstanceId">The instance the command went to; for a duplicate, the one the first command went to.</param>
internal sealed record ProcessedCommand(Guid InstanceId, CommandOutcome Outcome)
{
    /// <summary>The one place where the processor's answer becomes a client's.</summary>
    /// <exception cref="InvalidOperationException">JobGone: only a command with a job lease gets it.</exception>
    public CommandResult ToClientResult() => Outcome switch
    {
        CommandOutcome.Applied or CommandOutcome.Unchanged => new CommandResult(InstanceId, CommandStatus.Applied),
        CommandOutcome.Duplicate => new CommandResult(InstanceId, CommandStatus.Duplicate),
        _ => throw new InvalidOperationException(
            $"A client command ended as {Outcome}, which only a job command gets."),
    };
}
