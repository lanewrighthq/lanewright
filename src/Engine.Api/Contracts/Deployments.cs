namespace Engine.Api.Contracts;

/// <summary>A deployed version of a process.</summary>
/// <param name="Id">The id of this version.</param>
/// <param name="Key">The process key.</param>
/// <param name="Version">1 for the first deployment of the key, then 2 and so on.</param>
/// <param name="IsNewVersion"><c>false</c> if the document was already the latest version.</param>
/// <param name="TimerStarts">The timer start events the new version scheduled; empty if no new version was made.</param>
public sealed record DeploymentResponse(Guid Id, string Key, int Version, bool IsNewVersion, IReadOnlyList<TimerStartResponse> TimerStarts);

/// <summary>A timer start event that will fire.</summary>
/// <param name="StartEventId">The id of the start event.</param>
/// <param name="DueAt">When it fires first.</param>
public sealed record TimerStartResponse(string StartEventId, DateTimeOffset DueAt);

/// <summary>One reason a document cannot be deployed: an item of the <c>errors</c> member of the problem.</summary>
/// <param name="ElementId">The element at fault, or the one that contains it; <c>null</c> if none can be named.</param>
/// <param name="Code">A stable code, for programs to act on.</param>
/// <param name="Message">What is wrong, for the author of the process.</param>
public sealed record DeploymentErrorResponse(string? ElementId, string Code, string Message);
