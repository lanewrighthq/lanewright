using Engine.Api.Auth;
using Engine.Api.Endpoints;
using Engine.Api.Http;
using Engine.Api.OpenApi;
using Engine.Api.Problems;
using Engine.Persistence.Definitions;
using Engine.Persistence.Incidents;
using Engine.Persistence.Instances;
using Engine.Persistence.Tasks;
using Engine.Runtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Engine.Api;

/// <summary>The API role of the engine: its services, its pipeline and the one route group its endpoints map on.</summary>
public static class EngineApiExtensions
{
    /// <summary>
    /// Adds the API's services. The runtime's (<c>AddEngineRuntime</c>) must be added too. <see cref="ApiOptions"/> and
    /// <see cref="AuthOptions"/> are bound by the host, from their sections, and checked when the host starts.
    /// </summary>
    public static IServiceCollection AddEngineApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddValidatedOptions<ApiOptions>(options => options.Validated());
        services.AddValidatedOptions<AuthOptions>(options => options.Validated());

        services.AddEngineJwt();
        services.AddAuthorizationBuilder().AddEnginePolicies();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemAuthorizationResultHandler>();

        // Every problem passes IProblemDetailsService, so ProblemShaping shapes and counts them all (K66).
        ProblemWriter.AddEngineProblems(services);
        services.AddExceptionHandler<EngineExceptionHandler>();

        services.ConfigureHttpJsonOptions(JsonSetup.Configure);
        services.AddValidation();
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.Configure<RouteOptions>(options => options.SetParameterPolicy<ProcessKeyRouteConstraint>(ProcessKeyRouteConstraint.Name));
        // The multipart limit never sits below the deployment's body limit, so a size refusal is always Kestrel's 413 (G4).
        services.AddOptions<FormOptions>().Configure<IOptions<ApiOptions>>(
            (form, api) => form.MultipartBodyLengthLimit = Math.Max(form.MultipartBodyLengthLimit, api.Value.MaxDeploymentBytes));
        services.TryAddSingleton<DefinitionCatalog>();
        services.TryAddSingleton<InstanceQueries>();
        services.TryAddSingleton<UserTaskStore>();
        services.TryAddSingleton<IncidentStore>();
        services.AddEngineOpenApi();
        services.AddOptions<KestrelServerOptions>().Configure<IOptions<ApiOptions>>(
            (kestrel, api) => kestrel.Limits.MaxRequestBodySize = api.Value.MaxRequestBodyBytes);
        return services;
    }

    /// <summary>
    /// Adds the API's middleware to the pipeline: problems for exceptions and for bare statuses, routing, then
    /// authentication and authorization. The API has no middleware of its own.
    /// </summary>
    public static IApplicationBuilder UseEngineApi(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app
            .UseExceptionHandler()
            .UseStatusCodePages()
            .UseRouting()
            .UseAuthentication()
            .UseAuthorization();
    }

    /// <summary>The route group that every endpoint module of the API maps on.</summary>
    public static RouteGroupBuilder MapEngineApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var api = endpoints.MapGroup(string.Empty);
        MeEndpoints.Map(api);
        // Read once, here, from the validated options: an endpoint's limit is not looked up per request.
        DeploymentEndpoints.Map(api, endpoints.ServiceProvider.GetRequiredService<IOptions<ApiOptions>>().Value.MaxDeploymentBytes);
        DefinitionEndpoints.Map(api);
        InstanceEndpoints.Map(api);
        TaskEndpoints.Map(api);
        IncidentEndpoints.Map(api);
        // Outside the route group: the document is no endpoint module of the API, and it is the one route open to anyone.
        endpoints.MapEngineOpenApi();
        return api;
    }
}
