using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Engine.Api.Auth;

/// <summary>Who makes the request, as the token says; every endpoint takes it as its first parameter.</summary>
/// <param name="TenantId">The tenant every call of this request is made in.</param>
/// <param name="UserId">The user, or the service client.</param>
/// <param name="Groups">The groups the user belongs to.</param>
/// <param name="Roles">The roles of the token.</param>
public sealed record Caller(string TenantId, string UserId, IReadOnlySet<string> Groups, IReadOnlySet<string> Roles)
{
    /// <summary>Whether the caller has the admin role.</summary>
    public bool IsAdmin => Roles.Contains(EngineRoles.Admin);

    /// <summary>Minimal API binding: resolves the caller of the request.</summary>
    /// <exception cref="CallerRejectedException">The token's identity cannot be used (→ 403 invalid-identity).</exception>
    public static ValueTask<Caller?> BindAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var options = context.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
        return ValueTask.FromResult<Caller?>(CallerResolver.Resolve(context.User, options));
    }
}
