namespace Engine.Api.Contracts;

/// <summary>The caller of a request, as the token says it.</summary>
/// <param name="TenantId">The tenant of the caller.</param>
/// <param name="UserId">The user, or the service client.</param>
/// <param name="Groups">The groups of the user, in alphabetical order.</param>
/// <param name="Roles">The engine roles of the token, in alphabetical order.</param>
public sealed record CallerResponse(string TenantId, string UserId, IReadOnlyList<string> Groups, IReadOnlyList<string> Roles);
