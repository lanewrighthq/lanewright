using Engine.Api;
using Engine.Api.Auth;
using Engine.Runtime;
using Engine.Runtime.Commands;
using Engine.Runtime.Health;
using Engine.Runtime.History;
using Engine.Runtime.Hosting;
using Engine.Runtime.Jobs;
using Engine.Runtime.Maintenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Engine.Host;

/// <summary>Which configuration section feeds which options class, in one table, and what the host itself requires of them.</summary>
internal static class HostConfiguration
{
    private const string Engine = "Engine";

    /// <summary>Section → options type, the one table.</summary>
    public static void BindAll(IServiceCollection services)
    {
        Bind<EngineOptions>(services, Engine);
        Bind<CommandProcessorOptions>(services, $"{Engine}:Commands");
        Bind<JobExecutorOptions>(services, $"{Engine}:Jobs");
        Bind<OutboxOptions>(services, $"{Engine}:Outbox");
        Bind<MaintenanceOptions>(services, $"{Engine}:Maintenance");
        Bind<HealthOptions>(services, $"{Engine}:Health");
        Bind<EngineHostOptions>(services, EngineHostOptions.Section);
        Bind<TelemetryOptions>(services, TelemetryOptions.Section);
        Bind<LogFileOptions>(services, LogFileOptions.Section);
        Bind<ApiOptions>(services, ApiOptions.Section);
        Bind<AuthOptions>(services, AuthOptions.Section);
    }

    /// <summary>The options of a section as the host needs them while it is built, before any service exists.</summary>
    public static T Read<T>(IConfiguration configuration, string section)
        where T : new() => configuration.GetSection(section).Get<T>() ?? new T();

    /// <summary>
    /// What the host requires on top of the runtime's own checks (K55, K56): a database to connect to, the host's own
    /// options, and a shutdown timeout that leaves room for the job executor.
    /// </summary>
    public static void AddHostChecks(IServiceCollection services)
    {
        services.AddOptions<EngineOptions>().Validate(
            options => !string.IsNullOrWhiteSpace(options.ConnectionString),
            $"{Engine}:ConnectionString must not be blank: the host has no database without it.");

        services.AddValidatedOptions<EngineHostOptions>(options => options.Validated());
        services.AddOptions<EngineHostOptions>().Validate<IOptions<JobExecutorOptions>>(
            (host, jobs) => host.CoversShutdownOf(jobs.Value),
            $"{EngineHostOptions.Section}:ShutdownTimeout must be at least {Engine}:Jobs:ShutdownGrace plus {EngineHostOptions.ShutdownMargin.TotalSeconds:0} s.");
        services.AddValidatedOptions<TelemetryOptions>(options => options.Validated());
        services.AddValidatedOptions<LogFileOptions>(options => options.Validated());

        // The host waits as long as its own option says (K56).
        services.AddOptions<HostOptions>().Configure<IOptions<EngineHostOptions>>(
            (host, engine) => host.ShutdownTimeout = engine.Value.ShutdownTimeout);
    }

    private static void Bind<T>(IServiceCollection services, string section)
        where T : class => services.AddOptions<T>().BindConfiguration(section);
}
