using Engine.Api.Contracts;
using Engine.Runtime;
using Microsoft.AspNetCore.Http;

namespace Engine.Api.Http;

/// <summary>
/// The answer to a command. A command that the runtime took for a repeat (<see cref="CommandStatus.Duplicate"/>) is
/// answered exactly as the first one was, with <see cref="IdempotencyKey.ReplayedHeader"/> added.
/// </summary>
internal static class CommandResults
{
    /// <summary>200 with the instance the command went to.</summary>
    public static IResult Ok(HttpContext http, CommandResult result)
    {
        MarkReplay(http, result);
        return TypedResults.Ok(new CommandResponse(result.InstanceId));
    }

    /// <summary>201 with the instance the command created, and where it is.</summary>
    public static IResult Created(HttpContext http, CommandResult result, string location)
    {
        MarkReplay(http, result);
        return TypedResults.Created(location, new CommandResponse(result.InstanceId));
    }

    private static void MarkReplay(HttpContext http, CommandResult result)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(result);

        if (result.Status == CommandStatus.Duplicate)
        {
            http.Response.Headers[IdempotencyKey.ReplayedHeader] = "true";
        }
    }
}
