using System.Security.Claims;
using Engine.Api.Http;
using Engine.Runtime.Commands;

namespace Engine.Api.Auth;

/// <summary>Reads the caller from the claims of a validated token, and refuses an identity the engine cannot use (K60).</summary>
internal static class CallerResolver
{
    /// <exception cref="CallerRejectedException">
    /// A claim has more than one value (tenant, user), is too long, or holds text that cannot be stored, or the user is
    /// missing, or the tenant is missing while the options require it. The message names the claim, never its value.
    /// </exception>
    public static Caller Resolve(ClaimsPrincipal principal, AuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(options);

        return new Caller(
            Tenant(principal, options),
            Name(Single(principal, options.UserClaim) ?? throw Missing(options.UserClaim), options.UserClaim),
            Names(principal, options.GroupsClaim),
            Values(principal, options.RoleClaim));
    }

    // Absent is the default tenant (or a refusal); present but unusable is always a refusal, never the default.
    private static string Tenant(ClaimsPrincipal principal, AuthOptions options)
    {
        var tenant = Single(principal, options.TenantClaim);
        if (tenant is null)
        {
            return options.RequireTenantClaim ? throw Missing(options.TenantClaim) : Tenants.Default;
        }

        return IsTenantId(tenant) ? tenant : throw Rejected(options.TenantClaim, "is not a valid tenant id");
    }

    // The pattern ^[A-Za-z0-9][A-Za-z0-9._-]{0,MaxTenantLength-1}\z, written out: a regex's $ would let "t1\n" through.
    private static bool IsTenantId(string tenant) =>
        tenant.Length is >= 1 and <= EdgeLimits.MaxTenantLength
        && char.IsAsciiLetterOrDigit(tenant[0])
        && tenant.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static string Name(string value, string claim)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Rejected(claim, "is blank");
        }

        if (value.Length > EdgeLimits.MaxNameLength)
        {
            throw Rejected(claim, $"is longer than {EdgeLimits.MaxNameLength} characters");
        }

        return StorableText.IsStorable(value) ? value : throw Rejected(claim, "holds a character that cannot be stored");
    }

    private static HashSet<string> Names(ClaimsPrincipal principal, string claim)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in Values(principal, claim))
        {
            names.Add(Name(value, claim));
        }

        return names;
    }

    private static HashSet<string> Values(ClaimsPrincipal principal, string claim) =>
        [.. principal.FindAll(claim).Select(found => found.Value)];

    // The value of a claim that holds one; null if there is none.
    private static string? Single(ClaimsPrincipal principal, string claim)
    {
        var values = Values(principal, claim);
        return values.Count switch
        {
            0 => null,
            1 => values.First(),
            _ => throw Rejected(claim, "has more than one value"),
        };
    }

    private static CallerRejectedException Missing(string claim) => Rejected(claim, "is missing");

    private static CallerRejectedException Rejected(string claim, string problem) => new($"The claim '{claim}' {problem}.");
}
