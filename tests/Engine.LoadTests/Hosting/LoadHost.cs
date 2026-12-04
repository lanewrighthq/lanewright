using Engine.Host;
using Engine.LoadTests.Processes;
using Engine.Runtime.Hosting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using OpenTelemetry.Trace;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// The production host composition (<see cref="EngineHostBuilder.Build"/>) plus a local signing key, one service-task handler and
/// the loopback rule: nothing else differs from what a deployment runs (K117). The arguments are the host's own configuration.
/// </summary>
internal static class LoadHost
{
    private const string KestrelEndpointsKey = "Kestrel:Endpoints";
    private const string EndpointUrlKey = "Url";

    // These two settings bind a port on every interface, which a load host never may.
    private static readonly string[] AllInterfacePortKeys = ["HTTP_PORTS", "HTTPS_PORTS"];

    /// <param name="requireLoadDatabase">False only in tests, whose databases have the names of the test fixture.</param>
    /// <exception cref="InvalidOperationException">
    /// The database is not a load database, the address is not loopback, or the signing key is missing; the message names the rule.
    /// </exception>
    public static WebApplication Build(string[] args, bool requireLoadDatabase = true)
    {
        var app = EngineHostBuilder.Build(args, builder => Configure(builder, requireLoadDatabase));
        MapMetrics(app);
        return app;
    }

    /// <summary>The route that resets the node's metrics, which a run calls before its window (POST).</summary>
    public const string MetricsResetPath = "/load/metrics/reset";

    /// <summary>The route that returns the node's <see cref="MetricsSnapshot"/> as JSON (GET).</summary>
    public const string MetricsPath = "/load/metrics";

    private static void Configure(WebApplicationBuilder builder, bool requireLoadDatabase)
    {
        // The first thing: nothing is built, opened or written before the guard has looked at the database.
        if (requireLoadDatabase)
        {
            DatabaseGuard.Require(builder.Configuration[SettingKeys.ConnectionString] ?? string.Empty);
        }

        RequireLoopback(builder.Configuration);
        var tokens = LoadTokens.FromConfiguration(builder.Configuration);

        // The load host owns its authentication: the in-memory source comes last, so it wins over an argument.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SettingKeys.AuthAuthority] = LoadTokens.Issuer,
            [SettingKeys.AuthAudience] = LoadTokens.Audience,
        });

        // Configure, not PostConfigure: it runs before JwtBearer's own post-configure, which then uses this configuration
        // instead of fetching the metadata of an issuer (as the integration tests' factory does).
        builder.Services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme,
            options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = LoadTokens.Issuer };
                configuration.SigningKeys.Add(tokens.Key);
                options.Configuration = configuration;
            });
        builder.Services.AddSingleton<HostMetrics>();
        ConfigureTraceSampling(builder);
        builder.Services.AddServiceTaskHandler<LoadServiceHandler>(LoadProcesses.HandlerType);
        builder.Services.Configure<LoadHandlerOptions>(builder.Configuration.GetSection(LoadHandlerOptions.Section));
    }

    // The two routes are open (no token): the host listens on loopback only (RequireLoopback), and they hold numbers, not data.
    private static void MapMetrics(WebApplication app)
    {
        var metrics = app.Services.GetRequiredService<HostMetrics>();
        var node = NodeInfo.From(app.Configuration, app.Services.GetRequiredService<IOptions<LoadHandlerOptions>>().Value);
        app.MapGet(MetricsPath, () => TypedResults.Ok(metrics.Snapshot() with { Node = node })).AllowAnonymous();
        app.MapPost(MetricsResetPath, () =>
        {
            metrics.Reset();
            return TypedResults.NoContent();
        }).AllowAnonymous();
    }

    // The telemetry scenario: a parent-based ratio sampler replaces the host's default (all traces); no setting leaves the host as it is.
    private static void ConfigureTraceSampling(WebApplicationBuilder builder)
    {
        if (NodeInfo.TraceSampleRatioOf(builder.Configuration) is not { } ratio)
        {
            return;
        }

        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(ratio))));
    }

    private static void RequireLoopback(ConfigurationManager configuration)
    {
        var urls = Addresses.Split(configuration[SettingKeys.Urls])
            .Concat(configuration.GetSection(KestrelEndpointsKey).GetChildren().Select(endpoint => endpoint[EndpointUrlKey]).OfType<string>());
        var allInterfaces = AllInterfacePortKeys.Any(key => !string.IsNullOrWhiteSpace(configuration[key]));
        if (allInterfaces || urls.Any(url => !Addresses.IsLoopback(url)))
        {
            throw new InvalidOperationException(
                "The load host listens on a loopback address only (127.0.0.1, [::1] or localhost): its test key must never be reachable from another machine.");
        }
    }
}
