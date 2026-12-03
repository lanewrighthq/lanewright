using System.Security.Cryptography;
using Engine.Api.Auth;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>Signed tokens for the factory's host, which trusts <see cref="Key"/> and no identity provider (K59).</summary>
public static class TestTokens
{
    public const string Issuer = "https://issuer.test";
    public const string Audience = "engine-api";

    private const string KeyId = "test-key";

    private static readonly JsonWebTokenHandler Handler = new();

    // The claim names of the host's Auth options, which the factory leaves at their defaults.
    private static readonly AuthOptions ClaimNames = new();

    /// <summary>The key of this test run; <see cref="EngineApiFactory"/> tells the host to trust it.</summary>
    public static SymmetricSecurityKey Key { get; } = NewKey(KeyId);

    /// <summary>A token for the caller, by default valid for an hour.</summary>
    /// <param name="caller">The identity claims, under the default claim names of the host's <c>Auth</c> options.</param>
    /// <param name="expires">When the token ends; one in the past gives an expired token.</param>
    /// <param name="signWith">A key other than <see cref="Key"/>.</param>
    /// <param name="audience">An audience other than <see cref="Audience"/>.</param>
    public static string Issue(
        TestCaller caller, DateTimeOffset? expires = null, SecurityKey? signWith = null, string? audience = null)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var now = DateTimeOffset.UtcNow;
        var end = expires ?? now.AddHours(1);
        var start = (end < now ? end : now).AddMinutes(-10);
        var claims = new Dictionary<string, object>();
        Add(claims, ClaimNames.UserClaim, caller.Subject);
        Add(claims, ClaimNames.TenantClaim, caller.Tenant);
        Add(claims, ClaimNames.RoleClaim, caller.Roles);
        Add(claims, ClaimNames.GroupsClaim, caller.Groups);
        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience ?? Audience,
            Claims = claims,
            IssuedAt = start.UtcDateTime,
            NotBefore = start.UtcDateTime,
            Expires = end.UtcDateTime,
            SigningCredentials = new SigningCredentials(signWith ?? Key, SecurityAlgorithms.HmacSha256),
        });
    }

    /// <summary>A key that the host does not trust.</summary>
    public static SymmetricSecurityKey NewKey(string keyId = "other-key") =>
        new(RandomNumberGenerator.GetBytes(32)) { KeyId = keyId };

    private static void Add(Dictionary<string, object> claims, string name, object? value)
    {
        if (value is not null)
        {
            claims[name] = value;
        }
    }
}
