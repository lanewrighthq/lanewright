using Engine.Runtime;

namespace Engine.Api.Auth;

/// <summary>Who the API trusts, and which claims of a token say who the caller is.</summary>
public sealed class AuthOptions
{
    public const string Section = "Auth";

    /// <summary>The OpenID Connect issuer; the signing keys come from its metadata, <c>{Authority}/.well-known/openid-configuration</c>.</summary>
    public string Authority { get; set; } = "";

    /// <summary>The audience a token must name.</summary>
    public string Audience { get; set; } = "";

    /// <summary>Whether the metadata must come over HTTPS; off only for a local identity provider.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>The claim that holds the tenant.</summary>
    public string TenantClaim { get; set; } = "tenant";

    /// <summary>The claim that holds the user id.</summary>
    public string UserClaim { get; set; } = "sub";

    /// <summary>The claim that holds the groups; one claim per group.</summary>
    public string GroupsClaim { get; set; } = "groups";

    /// <summary>The claim that holds the roles; one claim per role.</summary>
    public string RoleClaim { get; set; } = "roles";

    /// <summary>Whether a token needs a tenant claim; if not, a token without the claim is for <see cref="Tenants.Default"/>.</summary>
    public bool RequireTenantClaim { get; set; }

    /// <summary>These options, if every one is usable.</summary>
    /// <exception cref="ArgumentException">An option is not usable; the message names it.</exception>
    internal AuthOptions Validated()
    {
        const string owner = "authentication";
        var authority = Uri.TryCreate(Authority, UriKind.Absolute, out var uri) ? uri : null;
        OptionChecks.Require(
            authority is not null
                && (authority.Scheme == Uri.UriSchemeHttps || (!RequireHttpsMetadata && authority.Scheme == Uri.UriSchemeHttp)),
            owner,
            RequireHttpsMetadata
                ? "Authority must be an absolute https URI (or set RequireHttpsMetadata to false for a local identity provider)."
                : "Authority must be an absolute http or https URI.");
        OptionChecks.Require(!string.IsNullOrWhiteSpace(Audience), owner, "Audience must not be blank.");
        OptionChecks.Require(!string.IsNullOrWhiteSpace(TenantClaim), owner, "TenantClaim must not be blank.");
        OptionChecks.Require(!string.IsNullOrWhiteSpace(UserClaim), owner, "UserClaim must not be blank.");
        OptionChecks.Require(!string.IsNullOrWhiteSpace(GroupsClaim), owner, "GroupsClaim must not be blank.");
        OptionChecks.Require(!string.IsNullOrWhiteSpace(RoleClaim), owner, "RoleClaim must not be blank.");
        return this;
    }
}
