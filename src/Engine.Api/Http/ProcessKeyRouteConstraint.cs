using Engine.Runtime.Commands;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Engine.Api.Http;

/// <summary>
/// A process key in a path: 1 to <see cref="EdgeLimits.MaxProcessKeyLength"/> characters that PostgreSQL can store. A key
/// it refuses matches no route, so the request is a 404 and no unstorable text reaches SQL.
/// </summary>
internal sealed class ProcessKeyRouteConstraint : IRouteConstraint
{
    /// <summary>The name of the constraint in a route template: <c>{key:processKey}</c>.</summary>
    public const string Name = "processKey";

    public bool Match(
        HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection)
    {
        ArgumentNullException.ThrowIfNull(values);

        return values.TryGetValue(routeKey, out var value)
            && value is string { Length: >= 1 and <= EdgeLimits.MaxProcessKeyLength } key
            && StorableText.IsStorable(key);
    }
}
