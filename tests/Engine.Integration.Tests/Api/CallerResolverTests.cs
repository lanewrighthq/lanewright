using System.Security.Claims;
using Engine.Api.Auth;
using Engine.Integration.Tests.Api.Infrastructure;

namespace Engine.Integration.Tests.Api;

public class CallerResolverTests
{
    private static readonly AuthOptions Options = new() { Authority = TestTokens.Issuer, Audience = TestTokens.Audience };

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)), "test", "sub", "roles"));

    [Fact]
    public void Caller_comes_from_the_token_claims()
    {
        var principal = Principal(
            ("sub", "alice"), ("tenant", "t1"), ("groups", "hr"), ("groups", "finance"), ("groups", "hr"),
            ("roles", "engine-admin"), ("roles", "engine-service"));

        var caller = CallerResolver.Resolve(principal, Options);

        Assert.Equal("t1", caller.TenantId);
        Assert.Equal("alice", caller.UserId);
        Assert.Equal(["finance", "hr"], caller.Groups.Order(StringComparer.Ordinal));
        Assert.Equal(["engine-admin", "engine-service"], caller.Roles.Order(StringComparer.Ordinal));
        Assert.True(caller.IsAdmin);
    }

    [Fact]
    public void A_caller_without_roles_or_groups_has_empty_sets()
    {
        var caller = CallerResolver.Resolve(Principal(("sub", "alice"), ("tenant", "t1")), Options);

        Assert.Empty(caller.Groups);
        Assert.Empty(caller.Roles);
        Assert.False(caller.IsAdmin);
    }

    [Fact]
    public void Claim_names_come_from_the_options()
    {
        var options = new AuthOptions
        {
            Authority = "https://issuer.test",
            Audience = "engine-api",
            TenantClaim = "org",
            UserClaim = "uid",
            GroupsClaim = "teams",
            RoleClaim = "perms",
        };
        var principal = Principal(("uid", "alice"), ("org", "acme"), ("teams", "hr"), ("perms", "engine-admin"), ("sub", "ignored"));

        var caller = CallerResolver.Resolve(principal, options);

        Assert.Equal(("acme", "alice"), (caller.TenantId, caller.UserId));
        Assert.Equal(["hr"], caller.Groups);
        Assert.True(caller.IsAdmin);
    }

    [Fact]
    public void Missing_tenant_claim_is_the_default_tenant()
    {
        var caller = CallerResolver.Resolve(Principal(("sub", "alice")), Options);

        Assert.Equal(Tenants.Default, caller.TenantId);
    }

    [Fact]
    public void Missing_tenant_claim_is_refused_when_required()
    {
        var options = new AuthOptions { Authority = "https://issuer.test", Audience = "engine-api", RequireTenantClaim = true };

        var rejected = Assert.Throws<CallerRejectedException>(() => CallerResolver.Resolve(Principal(("sub", "alice")), options));

        Assert.Contains("tenant", rejected.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(UnusableClaims.Rows), MemberType = typeof(UnusableClaims))]
    public void Unusable_identity_claims_are_refused(string claim, string? value)
    {
        var claims = new List<(string, string)> { ("sub", "alice"), ("tenant", "t1"), ("groups", "hr") };
        claims.RemoveAll(existing => existing.Item1 == claim);
        if (value is not null)
        {
            claims.Add((claim, value));
        }

        var rejected = Assert.Throws<CallerRejectedException>(() => CallerResolver.Resolve(Principal([.. claims]), Options));

        Assert.Contains($"'{claim}'", rejected.Message, StringComparison.Ordinal);
        Assert.False(
            value is { Length: > 1 } && rejected.Message.Contains(value, StringComparison.Ordinal),
            "The rejection must not echo the claim's value.");
    }

    // Built here: theory data would replace a lone surrogate on its way to the test.
    [Theory]
    [InlineData("tenant", 0xD800)]
    [InlineData("sub", 0xDC00)]
    [InlineData("groups", 0xD800)]
    public void A_lone_surrogate_in_a_claim_is_refused(string claim, int surrogate)
    {
        var claims = new Dictionary<string, string> { ["sub"] = "alice", ["tenant"] = "t1", ["groups"] = "hr" };
        claims[claim] = $"x{(char)surrogate}";

        var rejected = Assert.Throws<CallerRejectedException>(
            () => CallerResolver.Resolve(Principal([.. claims.Select(claim => (claim.Key, claim.Value))]), Options));

        Assert.Contains($"'{claim}'", rejected.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("sub")]
    public void A_claim_with_two_different_values_is_refused(string claim)
    {
        var principal = Principal(("sub", "alice"), ("tenant", "t1"), (claim, "other"));

        var rejected = Assert.Throws<CallerRejectedException>(() => CallerResolver.Resolve(principal, Options));

        Assert.Contains($"'{claim}'", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_claim_repeated_with_the_same_value_is_one_value()
    {
        var caller = CallerResolver.Resolve(Principal(("sub", "alice"), ("sub", "alice"), ("tenant", "t1")), Options);

        Assert.Equal("alice", caller.UserId);
    }

    [Theory]
    [InlineData("t")]
    [InlineData("T-1.a_b")]
    [InlineData("0")]
    public void Tenants_of_the_pattern_are_usable(string tenant)
    {
        var caller = CallerResolver.Resolve(Principal(("sub", "alice"), ("tenant", tenant)), Options);

        Assert.Equal(tenant, caller.TenantId);
    }

    [Fact]
    public void The_longest_tenant_and_the_longest_names_are_usable()
    {
        var tenant = new string('a', 64);
        var name = new string('n', 256);

        var caller = CallerResolver.Resolve(Principal(("sub", name), ("tenant", tenant), ("groups", name)), Options);

        Assert.Equal((tenant, name), (caller.TenantId, caller.UserId));
        Assert.Equal([name], caller.Groups);
    }
}
