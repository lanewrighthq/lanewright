using System.ComponentModel.DataAnnotations;
using Engine.Api.Auth;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Persistence.Definitions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Engine.Api.Endpoints;

/// <summary>Reads of the deployed process definitions: the summary of a version and its document.</summary>
internal static class DefinitionEndpoints
{
    private const string Tag = "Definitions";
    // The path of a definition and the query that picks a version: the start endpoint and the Location of a deployment name them too.
    internal const string PathPrefix = "/process-definitions";
    internal const string VersionName = "version";

    private const string KeyTemplate = PathPrefix + "/{key:" + ProcessKeyRouteConstraint.Name + "}";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet(KeyTemplate, GetAsync)
            .EngineQuery("GetDefinition", Tag, EnginePolicies.ReadDefinitions)
            .Produces<DefinitionResponse>();
        api.MapGet(KeyTemplate + "/xml", GetXmlAsync)
            .EngineQuery("GetDefinitionXml", Tag, EnginePolicies.ReadDefinitions)
            .Produces<string>(contentType: "application/xml");
    }

    /// <summary>Where a version of the definition is read: the <c>Location</c> of its deployment.</summary>
    internal static string LocationOf(string key, int version) =>
        $"{PathPrefix}/{Uri.EscapeDataString(key)}?{VersionName}={version}";

    // The API's view of a stored version; the one place that maps it.
    private static DefinitionResponse ToResponse(DefinitionSummary summary) =>
        new(summary.Id, summary.Key, summary.Version, summary.Name, summary.DeployedAt);

    // version: null is the latest; the range is checked by the framework (a failure is a 400 invalid-request).
    private static async Task<IResult> GetAsync(
        Caller caller, string key, [FromQuery(Name = VersionName)] [Range(1, int.MaxValue)] int? version, DefinitionCatalog catalog, CancellationToken ct) =>
        await catalog.FindAsync(caller.TenantId, key, version, ct) is { } summary
            ? TypedResults.Ok(ToResponse(summary))
            : NotFound();

    private static async Task<IResult> GetXmlAsync(
        Caller caller, string key, [FromQuery(Name = VersionName)] [Range(1, int.MaxValue)] int? version, DefinitionCatalog catalog, CancellationToken ct) =>
        await catalog.FindXmlAsync(caller.TenantId, key, version, ct) is { } xml
            ? Results.Text(xml, "application/xml; charset=utf-8")
            : NotFound();

    private static ApiProblem NotFound() => new(ApiErrors.DefinitionNotFound, "No such process definition or version.");
}
