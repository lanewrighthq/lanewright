using Engine.Api.Problems;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Engine.Api.Auth;

/// <summary>Bearer-token authentication from <see cref="AuthOptions"/> (K59).</summary>
internal static class JwtSetup
{
    private const string ChallengeDetail = "The token is missing, expired or not valid.";

    /// <summary>Adds JWT bearer authentication as the default scheme.</summary>
    public static AuthenticationBuilder AddEngineJwt(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IOptions<AuthOptions>>(Configure);
        return services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
    }

    private static void Configure(JwtBearerOptions options, IOptions<AuthOptions> auth)
    {
        var settings = auth.Value;
        options.Authority = settings.Authority;
        options.Audience = settings.Audience;
        options.RequireHttpsMetadata = settings.RequireHttpsMetadata;

        // The claims keep the names the identity provider issued them under, which AuthOptions names.
        options.MapInboundClaims = false;
        options.TokenValidationParameters.NameClaimType = settings.UserClaim;
        options.TokenValidationParameters.RoleClaimType = settings.RoleClaim;
        options.Events = new JwtBearerEvents { OnChallenge = ChallengeAsync };
    }

    // The problem says nothing of why the token failed: the validator's message can name keys and the issuer.
    private static Task ChallengeAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        context.Response.Headers.WWWAuthenticate = JwtBearerDefaults.AuthenticationScheme;
        return new ApiProblem(ApiErrors.Unauthenticated, ChallengeDetail).ExecuteAsync(context.HttpContext);
    }
}
