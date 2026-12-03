using Engine.Api.Auth;
using Engine.Integration.Tests.Api.Infrastructure;

namespace Engine.Integration.Tests.Api;

public class AuthOptionsTests
{
    private static AuthOptions Valid() => new() { Authority = TestTokens.Issuer, Audience = TestTokens.Audience };

    [Fact]
    public void Valid_options_are_returned()
    {
        var options = Valid();

        Assert.Same(options, options.Validated());
    }

    [Fact]
    public void Defaults_name_the_usual_claims()
    {
        var options = new AuthOptions();

        Assert.Equal(("tenant", "sub", "groups", "roles"), (options.TenantClaim, options.UserClaim, options.GroupsClaim, options.RoleClaim));
        Assert.True(options.RequireHttpsMetadata);
        Assert.False(options.RequireTenantClaim);
    }

    [Theory]
    [InlineData("", "Authority")]
    [InlineData("issuer.test", "Authority")]
    [InlineData("/relative", "Authority")]
    [InlineData("http://issuer.test", "Authority")]
    public void Authority_must_be_an_absolute_https_uri(string authority, string option)
    {
        var options = Valid();
        options.Authority = authority;

        var error = Assert.Throws<ArgumentException>(options.Validated);

        Assert.Contains(option, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_http_is_allowed_when_https_metadata_is_off()
    {
        var options = Valid();
        options.Authority = "http://localhost:8080/realms/engine";
        options.RequireHttpsMetadata = false;

        Assert.Same(options, options.Validated());
    }

    [Fact]
    public void Another_scheme_is_never_allowed()
    {
        var options = Valid();
        options.Authority = "ftp://issuer.test";
        options.RequireHttpsMetadata = false;

        Assert.Throws<ArgumentException>(options.Validated);
    }

    [Theory]
    [InlineData("Audience")]
    [InlineData("TenantClaim")]
    [InlineData("UserClaim")]
    [InlineData("GroupsClaim")]
    [InlineData("RoleClaim")]
    public void Blank_audience_and_claim_names_are_refused(string option)
    {
        var options = Valid();
        typeof(AuthOptions).GetProperty(option)!.SetValue(options, " ");

        var error = Assert.Throws<ArgumentException>(options.Validated);

        Assert.Contains(option, error.Message, StringComparison.Ordinal);
    }
}
