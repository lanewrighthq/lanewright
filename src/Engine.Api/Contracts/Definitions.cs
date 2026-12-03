namespace Engine.Api.Contracts;

/// <summary>A deployed version of a process, without its document.</summary>
/// <param name="Id">The id of this version.</param>
/// <param name="Key">The process key.</param>
/// <param name="Version">The version, from 1.</param>
/// <param name="Name">The name of the process; <c>null</c> if it has none.</param>
/// <param name="DeployedAt">When this version was deployed.</param>
public sealed record DefinitionResponse(Guid Id, string Key, int Version, string? Name, DateTimeOffset DeployedAt);
