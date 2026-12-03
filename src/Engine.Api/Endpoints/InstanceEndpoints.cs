using System.Text.Json;
using Engine.Api.Auth;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Persistence.Definitions;
using Engine.Persistence.History;
using Engine.Persistence.Instances;
using Engine.Persistence.Outbox;
using Engine.Persistence.Paging;
using Engine.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Engine.Api.Endpoints;

/// <summary>Starting, reading, changing and cancelling process instances, and reading their history.</summary>
internal static class InstanceEndpoints
{
    private const string Tag = "Instances";
    internal const string InstancesPath = "/process-instances";
    private const string InstancePath = InstancesPath + "/{id:guid}";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost($"{DefinitionEndpoints.PathPrefix}/{{key:{ProcessKeyRouteConstraint.Name}}}/start", StartAsync)
            .EngineCommand("StartInstance", Tag, EnginePolicies.Instances)
            .Produces<CommandResponse>(StatusCodes.Status201Created);
        api.MapGet(InstancePath, GetAsync)
            .EngineQuery("GetInstance", Tag, EnginePolicies.Instances)
            .Produces<InstanceResponse>();
        api.MapGet(InstancePath + "/history", HistoryAsync)
            .EngineQuery("GetInstanceHistory", Tag, EnginePolicies.Instances)
            .Produces<PageResponse<HistoryEntryResponse>>();
        api.MapPost(InstancePath + "/cancel", CancelAsync)
            .EngineCommand("CancelInstance", Tag, EnginePolicies.Admin)
            .Produces<CommandResponse>();
        api.MapPatch(InstancePath + "/variables", SetVariablesAsync)
            .EngineCommand("SetInstanceVariables", Tag, EnginePolicies.Admin)
            .Produces<CommandResponse>();
    }

    // The idempotency key is passed through unchanged: the runtime checks it, applies it and says what it found.
    private static async Task<IResult> StartAsync(
        Caller caller,
        string key,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StartRequest? body,
        [FromHeader(Name = IdempotencyKey.Header)] string? idempotencyKey,
        IProcessEngine engine,
        HttpContext http,
        CancellationToken ct)
    {
        if (!VariablesBinding.TryRead(body?.Variables, "variables", required: false, out var variables, out var problem))
        {
            return problem;
        }

        var result = await engine.StartAsync(caller.TenantId, key, variables, body?.BusinessKey, idempotencyKey, ct);
        return CommandResults.Created(http, result, $"{InstancesPath}/{result.InstanceId}");
    }

    private static async Task<IResult> GetAsync(
        Caller caller, Guid id, InstanceQueries queries, DefinitionStore definitions, CancellationToken ct)
    {
        if (await queries.GetAsync(caller.TenantId, id, ct) is not { } details)
        {
            return InstanceNotFound();
        }

        // A stored instance always names a stored definition; a missing one is a fault of the server, not a 404.
        var definition = await definitions.GetAsync(caller.TenantId, details.View.DefinitionId, ct)
            ?? throw new InvalidOperationException("An instance refers to a process definition that is not stored.");
        var view = details.View;
        return TypedResults.Ok(new InstanceResponse(
            view.Id,
            definition.Key,
            definition.Version,
            view.BusinessKey,
            view.Status,
            view.StartedAt,
            view.EndedAt,
            JsonText.ToElement(details.VariablesJson)));
    }

    private static async Task<IResult> HistoryAsync(
        Caller caller,
        Guid id,
        [AsParameters] PageQuery query,
        IOptions<ApiOptions> options,
        InstanceQueries queries,
        HistoryStore history,
        CancellationToken ct)
    {
        if (!Pagination.TryResolve<HistoryKey>(query, options.Value, out var after, out var limit, out var problem))
        {
            return problem;
        }

        // History is read by tenant, so a page with items already proves the instance is the caller's; only an empty
        // page needs telling apart from an instance that does not exist.
        var page = await history.ReadPageAsync(caller.TenantId, id, after, limit, ct);
        if (page.Items.Count == 0 && !await queries.ExistsAsync(caller.TenantId, id, ct))
        {
            return InstanceNotFound();
        }

        return TypedResults.Ok(Pagination.ToResponse(
            page, entry => new HistoryKey(entry.InstanceVersion, entry.Ordinal), ToResponse));
    }

    private static async Task<IResult> CancelAsync(
        Caller caller,
        Guid id,
        CancelRequest body,
        [FromHeader(Name = IdempotencyKey.Header)] string? idempotencyKey,
        IProcessEngine engine,
        HttpContext http,
        CancellationToken ct) =>
        CommandResults.Ok(http, await engine.CancelAsync(caller.TenantId, id, body.Reason!, idempotencyKey, ct));

    private static async Task<IResult> SetVariablesAsync(
        Caller caller,
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body,
        [FromHeader(Name = IdempotencyKey.Header)] string? idempotencyKey,
        IProcessEngine engine,
        HttpContext http,
        CancellationToken ct)
    {
        if (!VariablesBinding.TryRead(body, "body", required: true, out var variables, out var problem))
        {
            return problem;
        }

        return CommandResults.Ok(http, await engine.SetVariablesAsync(caller.TenantId, id, variables!, idempotencyKey, ct));
    }

    // The API's view of a history event; the one place that maps it.
    private static HistoryEntryResponse ToResponse(HistoryEntry entry) => new(
        entry.InstanceVersion,
        entry.Ordinal,
        entry.Kind,
        entry.ElementId,
        entry.TokenId,
        entry.At,
        JsonText.ToElement(entry.DataJson));

    private static ApiProblem InstanceNotFound() => new(ApiErrors.InstanceNotFound, "No such process instance.");
}
