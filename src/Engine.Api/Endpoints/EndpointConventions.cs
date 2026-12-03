using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Engine.Api.Endpoints;

/// <summary>What every endpoint of the API declares, in one place.</summary>
internal static class EndpointConventions
{
    /// <summary>
    /// Names the endpoint and groups it under a tag, requires the policy, and documents the problems every endpoint can
    /// answer with: 400, 401, 403 and 404.
    /// </summary>
    public static RouteHandlerBuilder EngineQuery(this RouteHandlerBuilder builder, string name, string tag, string policy)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .WithName(name)
            .WithTags(tag)
            .RequireAuthorization(policy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// <see cref="EngineQuery"/> for a command: marked <see cref="IdempotentCommand"/>, and with the problems a command
    /// can add, 409 (the instance is not in a state for it) and 422 (the idempotency key was used for another request).
    /// The endpoint takes the optional key as its own parameter, from the <see cref="Http.IdempotencyKey.Header"/> header.
    /// </summary>
    public static RouteHandlerBuilder EngineCommand(this RouteHandlerBuilder builder, string name, string tag, string policy)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .EngineQuery(name, tag, policy)
            .WithMetadata(new IdempotentCommand())
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
