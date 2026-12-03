using Engine.Api.Auth;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Persistence.Incidents;
using Engine.Persistence.Paging;
using Engine.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Engine.Api.Endpoints;

/// <summary>Listing the open incidents and retrying one.</summary>
internal static class IncidentEndpoints
{
    private const string Tag = "Incidents";
    private const string IncidentsPath = "/incidents";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet(IncidentsPath, ListAsync)
            .EngineQuery("ListIncidents", Tag, EnginePolicies.Admin)
            .Produces<PageResponse<IncidentResponse>>();
        api.MapPost(IncidentsPath + "/{id:guid}/retry", RetryAsync)
            .EngineCommand("RetryIncident", Tag, EnginePolicies.Admin)
            .Produces<CommandResponse>();
    }

    private static async Task<IResult> ListAsync(
        Caller caller,
        [AsParameters] PageQuery query,
        IOptions<ApiOptions> options,
        IncidentStore incidents,
        CancellationToken ct)
    {
        if (!Pagination.TryResolve<TimeKey>(query, options.Value, out var after, out var limit, out var problem))
        {
            return problem;
        }

        var page = await incidents.ListAsync(caller.TenantId, after, limit, ct);
        return TypedResults.Ok(Pagination.ToResponse(page, incident => new TimeKey(incident.CreatedAt, incident.Id), ToResponse));
    }

    // The idempotency key is passed through unchanged: the runtime checks it, applies it and says what it found.
    private static async Task<IResult> RetryAsync(
        Caller caller,
        Guid id,
        [FromHeader(Name = IdempotencyKey.Header)] string? idempotencyKey,
        IProcessEngine engine,
        HttpContext http,
        CancellationToken ct) =>
        CommandResults.Ok(http, await engine.RetryIncidentAsync(caller.TenantId, id, idempotencyKey, ct));

    // The API's view of an incident; the one place that maps it.
    private static IncidentResponse ToResponse(IncidentView incident) => new(
        incident.Id,
        incident.InstanceId,
        incident.ElementId,
        incident.JobId,
        incident.Code,
        incident.Message,
        incident.CreatedAt);
}
