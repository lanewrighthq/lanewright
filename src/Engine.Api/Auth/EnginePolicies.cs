using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Api.Auth;

/// <summary>The authorization policies of the endpoints (K61); a role is an <see cref="EngineRoles"/> value.</summary>
public static class EnginePolicies
{
    /// <summary>Admin.</summary>
    public const string Admin = "engine.admin";

    /// <summary>Admin, Deployer.</summary>
    public const string Deploy = "engine.deploy";

    /// <summary>Admin, Deployer, Service.</summary>
    public const string ReadDefinitions = "engine.definitions";

    /// <summary>Admin, Service: start and read instances.</summary>
    public const string Instances = "engine.instances";

    /// <summary>Any authenticated caller; <see cref="Caller"/> guarantees that it has a user id.</summary>
    public const string Tasks = "engine.tasks";

    /// <summary>Adds the policies, and makes "authenticated" the policy of every endpoint that names none (K62).</summary>
    internal static AuthorizationBuilder AddEnginePolicies(this AuthorizationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Every role policy asks for an authenticated caller too: a role claim alone proves nothing.
        return builder
            .AddPolicy(Admin, policy => policy.RequireAuthenticatedUser().RequireRole(EngineRoles.Admin))
            .AddPolicy(Deploy, policy => policy.RequireAuthenticatedUser().RequireRole(EngineRoles.Admin, EngineRoles.Deployer))
            .AddPolicy(ReadDefinitions, policy => policy.RequireAuthenticatedUser().RequireRole(EngineRoles.Admin, EngineRoles.Deployer, EngineRoles.Service))
            .AddPolicy(Instances, policy => policy.RequireAuthenticatedUser().RequireRole(EngineRoles.Admin, EngineRoles.Service))
            .AddPolicy(Tasks, policy => policy.RequireAuthenticatedUser())
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }
}
