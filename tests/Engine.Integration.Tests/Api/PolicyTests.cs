using System.Security.Claims;
using Engine.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

// The role matrix of K61, evaluated by the policies themselves: which role passes which policy.
public class PolicyTests
{
    private static readonly ServiceProvider Services = new ServiceCollection()
        .AddLogging()
        .AddAuthorizationBuilder()
        .AddEnginePolicies()
        .Services
        .BuildServiceProvider();

    [Theory]
    [InlineData(EnginePolicies.Admin, "engine-admin", true)]
    [InlineData(EnginePolicies.Admin, "engine-deployer", false)]
    [InlineData(EnginePolicies.Admin, "engine-service", false)]
    [InlineData(EnginePolicies.Admin, null, false)]
    [InlineData(EnginePolicies.Deploy, "engine-admin", true)]
    [InlineData(EnginePolicies.Deploy, "engine-deployer", true)]
    [InlineData(EnginePolicies.Deploy, "engine-service", false)]
    [InlineData(EnginePolicies.Deploy, null, false)]
    [InlineData(EnginePolicies.ReadDefinitions, "engine-admin", true)]
    [InlineData(EnginePolicies.ReadDefinitions, "engine-deployer", true)]
    [InlineData(EnginePolicies.ReadDefinitions, "engine-service", true)]
    [InlineData(EnginePolicies.ReadDefinitions, null, false)]
    [InlineData(EnginePolicies.Instances, "engine-admin", true)]
    [InlineData(EnginePolicies.Instances, "engine-deployer", false)]
    [InlineData(EnginePolicies.Instances, "engine-service", true)]
    [InlineData(EnginePolicies.Instances, null, false)]
    [InlineData(EnginePolicies.Tasks, "engine-admin", true)]
    [InlineData(EnginePolicies.Tasks, "engine-deployer", true)]
    [InlineData(EnginePolicies.Tasks, "engine-service", true)]
    [InlineData(EnginePolicies.Tasks, null, true)]
    public async Task A_role_passes_the_policies_of_the_matrix(string policy, string? role, bool allowed)
    {
        var principal = Principal(authenticated: true, role);

        var result = await Services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, null, policy);

        Assert.Equal(allowed, result.Succeeded);
    }

    [Theory]
    [InlineData(EnginePolicies.Admin)]
    [InlineData(EnginePolicies.Deploy)]
    [InlineData(EnginePolicies.ReadDefinitions)]
    [InlineData(EnginePolicies.Instances)]
    [InlineData(EnginePolicies.Tasks)]
    public async Task An_anonymous_caller_passes_no_policy(string policy)
    {
        var result = await Services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(Principal(authenticated: false, "engine-admin"), null, policy);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task The_fallback_policy_asks_for_an_authenticated_caller()
    {
        var fallback = await Services.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync();
        var authorization = Services.GetRequiredService<IAuthorizationService>();

        Assert.NotNull(fallback);
        Assert.True((await authorization.AuthorizeAsync(Principal(authenticated: true, null), null, fallback)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(Principal(authenticated: false, null), null, fallback)).Succeeded);
    }

    // The roles are claims of the type the Auth options name; the identity says so, as the validated token's does.
    private static ClaimsPrincipal Principal(bool authenticated, string? role)
    {
        var claims = new List<Claim> { new("sub", "u1") };
        if (role is not null)
        {
            claims.Add(new Claim("roles", role));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticated ? "test" : null, "sub", "roles"));
    }
}
