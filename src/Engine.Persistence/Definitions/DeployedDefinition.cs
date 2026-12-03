using Engine.Core.Model;
using Engine.Core.Parsing;

namespace Engine.Persistence.Definitions;

/// <summary>One stored version of a process. It never changes.</summary>
/// <param name="Key">The id of the process, which its versions share.</param>
/// <param name="Version">1 for the first deployment of the key by the tenant, then 2 and so on.</param>
public sealed record DeployedDefinition(Guid Id, string TenantId, string Key, int Version, ProcessDefinition Definition);

/// <summary>Either the deployed version, or the errors that prevented a deployment.</summary>
/// <param name="IsNewVersion"><c>false</c> if the document was already the latest version, or was refused.</param>
public sealed record DeploymentResult(DeployedDefinition? Definition, bool IsNewVersion, IReadOnlyList<ParseError> Errors)
{
    public bool Success => Definition is not null;

    /// <summary>
    /// The timer start events the new version scheduled. Empty if no new version was made (the schedule that was
    /// there stays), and for a timer start event with nothing left to fire.
    /// </summary>
    public IReadOnlyList<ScheduledTimerStart> TimerStarts { get; init; } = [];
}

/// <summary>A timer start event that has a job: when it fires first.</summary>
/// <param name="DueAt">With offset zero.</param>
public sealed record ScheduledTimerStart(string StartEventId, DateTimeOffset DueAt);
