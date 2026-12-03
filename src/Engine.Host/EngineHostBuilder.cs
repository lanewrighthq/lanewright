using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Engine.Api;
using Engine.Api.Telemetry;
using Engine.Runtime.Health;
using Engine.Runtime.Hosting;
using Engine.Runtime.Jobs;
using Engine.Runtime.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Extensions.Logging;

namespace Engine.Host;

/// <summary>Builds the engine's host: the roles, the validated options, the pool, the health checks and the telemetry.</summary>
[SuppressMessage(
    "Design",
    "CA1515:Consider making public types internal",
    Justification = "The test project builds the host through this type, and the executable's entry point calls it.")]
public static class EngineHostBuilder
{
    // The meters and sources the node exports (K58).
    internal static readonly string[] Meters =
    [
        EngineTelemetry.MeterName,
        ApiMetrics.MeterName,
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Authentication",
        "Microsoft.AspNetCore.Authorization",
        "Npgsql",
        "System.Runtime",
    ];

    // Level, category, the message, and under it the exception in full: type, message and stack trace.
    private const string LogFileTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    // The request spans are the instrumentation's (it listens to the framework's own source), so that source is not named here: the
    // requests would be traced twice. Npgsql's commands are traced under a parent only (see the runtime's data source).
    private static readonly string[] Sources = [EngineTelemetry.ActivitySourceName, "Npgsql"];

    /// <param name="args">The command line, which the configuration reads like the environment.</param>
    /// <param name="configure">
    /// Runs before the engine's registrations, so its services win over the engine's <c>TryAdd</c> defaults; a deployment
    /// adds its service-task handlers here (K46).
    /// </param>
    /// <exception cref="ArgumentException"><c>Host:Roles</c> names a role that does not exist.</exception>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        AddLogging(builder);

        var roles = HostConfiguration.Read<EngineHostOptions>(builder.Configuration, EngineHostOptions.Section).ParseRoles();
        var services = builder.Services;
        HostConfiguration.BindAll(services);

        services.AddEngineRuntime();
        if (roles.HasFlag(HostRoles.Worker))
        {
            services.AddEngineWorkers();
        }

        if (roles.HasFlag(HostRoles.Api))
        {
            services.AddEngineApi();
        }

        services.AddHealthChecks().AddEngineChecks().AddCheck<StartedHealthCheck>(StartedHealthCheck.Name);
        HostConfiguration.AddHostChecks(services);

        // K55: a node sizes its pool by its roles unless the operator set it.
        services.AddOptions<EngineOptions>().PostConfigure<IOptions<JobExecutorOptions>>(
            (engine, jobs) => engine.MaxPoolSize ??= PoolSizing.For(roles, jobs.Value));
        services.AddHostedService<PoolBudgetCheck>();

        AddTelemetry(services, HostConfiguration.Read<TelemetryOptions>(builder.Configuration, TelemetryOptions.Section));

        var app = builder.Build();
        if (roles.HasFlag(HostRoles.Api))
        {
            app.UseEngineApi();
            app.MapEngineApi();
        }

        HealthEndpoints.Map(app);
        return app;
    }

    // The daily rolling log file (Q9), written by Serilog as one more logger provider: it keeps the Logging filters of
    // the configuration like every other provider (the console, the Event Log, OpenTelemetry, a test's recorder), and
    // Serilog itself filters nothing. The engine and the API log through ILogger as always. Without a path there is no file.
    private static void AddLogging(WebApplicationBuilder builder)
    {
        var file = HostConfiguration.Read<LogFileOptions>(builder.Configuration, LogFileOptions.Section).Validated();
        if (string.IsNullOrEmpty(file.Path))
        {
            return;
        }

        var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(
                // A relative path is the application's folder, by a fixed rule: a service may be started anywhere.
                file.FileIn(AppContext.BaseDirectory),
                outputTemplate: LogFileTemplate,
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: file.RetainedFileCountLimit,
                fileSizeLimitBytes: file.FileSizeLimitBytes,
                rollOnFileSizeLimit: true)
            .CreateLogger();
        // Not Serilog's own AddSerilog: that one also adds a rule that lets every entry through to Serilog, past the Logging
        // filters of the configuration. A factory, so that the container disposes the provider, which closes the file.
        builder.Services.AddSingleton<ILoggerProvider>(_ => new SerilogLoggerProvider(logger, dispose: true));
    }

    // Only a node with a collector exports; the others have no exporter failing in the background (K58).
    private static void AddTelemetry(IServiceCollection services, TelemetryOptions options)
    {
        if (options.OtlpEndpoint is not { IsAbsoluteUri: true } endpoint)
        {
            return;
        }

        services.AddOpenTelemetry().ConfigureSignals(options.ServiceName).UseOtlpExporter(OtlpExportProtocol.Grpc, endpoint);
    }

    /// <summary>
    /// The three signals of the node, without an exporter: the engine's and the framework's meters, the activity sources
    /// and the log provider. The log provider is one more next to the others (the file, a test's recorder); none replaces another.
    /// </summary>
    internal static IOpenTelemetryBuilder ConfigureSignals(this IOpenTelemetryBuilder telemetry, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        return telemetry
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithMetrics(metrics => metrics.AddMeter(Meters))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options =>
                {
                    // The query values are redacted (the default) and no header is recorded (nothing to switch on). The probes of
                    // the orchestrator say nothing about the API; the metrics still count them.
                    options.Filter = context => !context.Request.Path.StartsWithSegments(HealthEndpoints.Prefix);
                })
                .AddSource(Sources)
                .AddProcessor<SpanTagRedactor>())
            .WithLogging(logging => { }, options => options.IncludeFormattedMessage = true);
    }
}
