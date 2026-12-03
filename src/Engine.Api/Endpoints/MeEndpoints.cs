using Engine.Api.Auth;
using Engine.Api.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Engine.Api.Endpoints;

/// <summary>Who the API takes the caller to be (K63): lets a client check how its token is read.</summary>
internal static class MeEndpoints
{
    /// <summary>The route; the modeler's contract file names the same path.</summary>
    internal const string Path = "/me";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet(Path, (Caller caller) => TypedResults.Ok(new CallerResponse(
                caller.TenantId,
                caller.UserId,
                [.. caller.Groups.Order(StringComparer.Ordinal)],
                [.. caller.Roles.Order(StringComparer.Ordinal)])))
            .EngineQuery("GetMe", "Identity", EnginePolicies.Tasks)
            .Produces<CallerResponse>();
    }
}
