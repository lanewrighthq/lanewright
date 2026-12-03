using Engine.Core.Execution;
using Engine.Persistence.Instances;

namespace Engine.Runtime.Commands;

/// <summary>A command for an instance that exists, named by its own id or by the id of its task or incident.</summary>
/// <param name="Command">
/// Any command but <see cref="StartInstance"/>. Variables in it are built with <c>JsonNode.Parse</c> only (CONTRACT 9):
/// a value made in code that wraps a .NET object is not checked and can fail as it is stored.
/// </param>
internal sealed record CommandRequest(string TenantId, InstanceTarget Target, EngineCommand Command)
{
    /// <summary>The client's key: a command with a key that was applied before is not applied again.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>
    /// The lease under which a worker ran the job the command consumes (the job of a <see cref="CompleteJob"/>,
    /// <see cref="FailJob"/> or <see cref="FireTimer"/>, whose row goes with the command, CONTRACT 5). When given, the
    /// command is stored only while that lease still holds the job; otherwise it is
    /// <see cref="CommandOutcome.JobGone"/> and nothing is stored.
    /// </summary>
    public JobLease? ConsumedJobLease { get; init; }
}
