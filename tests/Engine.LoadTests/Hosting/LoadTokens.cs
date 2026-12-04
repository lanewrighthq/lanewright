using System.Security.Cryptography;
using Engine.Api.Auth;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// The one place that reads the signing key and mints tokens (J18). The load host trusts this key and no identity provider
/// (K117). The key is a setting, so a test passes a key of its own; no message here quotes it.
/// </summary>
internal sealed class LoadTokens
{
    /// <summary>Where the base64 key is read from; <c>load.ps1</c> sets it through the environment variable <c>Load__SigningKey</c>.</summary>
    public const string KeyConfigurationKey = $"{LoadProfile.Section}:SigningKey";

    public const string Issuer = "https://load.test";
    public const string Audience = "engine-load";

    private const string KeyId = "load-key";

    // HMAC-SHA256 wants a key at least as long as its hash.
    private const int KeyBytes = 32;

    private static readonly JsonWebTokenHandler Handler = new();

    // The claim names of the host's Auth options, which the load host leaves at their defaults.
    private static readonly AuthOptions ClaimNames = new();

    private LoadTokens(SymmetricSecurityKey key) => Key = key;

    public SymmetricSecurityKey Key { get; }

    /// <summary>A new random key as base64, for <c>load.ps1</c> and the tests.</summary>
    public static string NewKeyText() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes));

    /// <exception cref="InvalidOperationException">The setting is missing or not a usable key; the message names the setting only.</exception>
    public static LoadTokens FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return FromKeyText(configuration[KeyConfigurationKey]);
    }

    /// <exception cref="InvalidOperationException">The text is missing or not a base64 key of enough bytes.</exception>
    public static LoadTokens FromKeyText(string? text)
    {
        var bytes = Decode(text);
        if (bytes.Length < KeyBytes)
        {
            throw Unusable();
        }

        return new LoadTokens(new SymmetricSecurityKey(bytes) { KeyId = KeyId });
    }

    /// <summary>A token for the user, signed with this key.</summary>
    public string Issue(LoadUser user, IReadOnlyList<string> roles, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(roles);

        var now = DateTime.UtcNow;
        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Claims = new Dictionary<string, object>
            {
                [ClaimNames.UserClaim] = user.UserId,
                [ClaimNames.TenantClaim] = user.Tenant,
                [ClaimNames.RoleClaim] = roles.ToArray(),
                [ClaimNames.GroupsClaim] = user.Groups.ToArray(),
            },
            IssuedAt = now,
            NotBefore = now,
            Expires = now + lifetime,
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });
    }

    private static byte[] Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw Unusable();
        }

        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw Unusable();
        }
    }

    private static InvalidOperationException Unusable() =>
        new($"{KeyConfigurationKey} must be set to a base64 key of at least {KeyBytes} bytes (load.ps1 makes one into artifacts/load/.env the first time a verb needs it).");
}
