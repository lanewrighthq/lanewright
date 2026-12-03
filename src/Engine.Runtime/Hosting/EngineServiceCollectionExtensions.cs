using System.Diagnostics;
using Engine.Core.Execution;
using Engine.Core.Expressions;
using Engine.Core.Parsing;
using Engine.Expressions;
using Engine.Persistence;
using Engine.Persistence.Definitions;
using Engine.Persistence.History;
using Engine.Persistence.Instances;
using Engine.Persistence.Jobs;
using Engine.Persistence.Migrations;
using Engine.Persistence.Outbox;
using Engine.Persistence.Partitions;
using Engine.Runtime.Commands;
using Engine.Runtime.History;
using Engine.Runtime.Jobs;
using Engine.Runtime.Maintenance;
using Engine.Runtime.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Engine.Runtime.Hosting;

public static class EngineServiceCollectionExtensions
{
    private const string MaxAutoPrepareKeyword = "Max Auto Prepare";
    private const string MaxPoolSizeKeyword = "Maximum Pool Size";

    // The name of the data source tags the pool metrics Npgsql exports, and by default it is the connection string (without
    // the password: host, user and database). A fixed name keeps that out of the telemetry.
    private const string DataSourceName = "engine";

    /// <summary>
    /// Registers the engine's services as singletons. Each is added only if nothing is registered for it yet, so
    /// a host or a test can put its own in first: its <see cref="NpgsqlDataSource"/>, its <see cref="TimeProvider"/>,
    /// its <see cref="IInstanceStore"/>.
    /// <para>
    /// This is the API role: the only hosted service is the one that prepares the database at start-up. The loops
    /// that run jobs, dispatch history and maintain the database come with <see cref="AddEngineWorkers"/>. Health
    /// checks are the host's to add.
    /// </para>
    /// </summary>
    public static IServiceCollection AddEngineRuntime(this IServiceCollection services, Action<EngineOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // A connection string stays optional here: a host or a test may register its own data source.
        services.AddValidatedOptions<EngineOptions>(options => options.Validated());
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.AddMetrics();
        services.TryAddSingleton<EngineMetrics>();
        services.AddValidatedOptions<CommandProcessorOptions>(options => options.Validated());
        services.AddValidatedOptions<JobExecutorOptions>(options => options.Validated());
        services.AddValidatedOptions<OutboxOptions>(options => options.Validated());
        services.AddValidatedOptions<MaintenanceOptions>(options => options.Validated());
        services.TryAddSingleton(provider => CreateDataSource(provider.GetRequiredService<IOptions<EngineOptions>>().Value));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIdGenerator, GuidV7IdGenerator>();
        services.TryAddSingleton<IExpressionCompiler, ExpressionCompiler>();
        services.TryAddSingleton<BpmnParser>();
        services.TryAddSingleton<ProcessExecutor>();
        services.TryAddSingleton<DefinitionStore>();
        services.TryAddSingleton<IInstanceStore, PostgresInstanceStore>();
        services.TryAddSingleton<CommandProcessor>();
        services.TryAddSingleton<IProcessEngine, ProcessEngine>();
        services.TryAddSingleton<JobStore>();
        services.TryAddSingleton<DatabaseProbe>();
        services.TryAddSingleton<TimerStartRunner>();
        services.TryAddSingleton<JobExecutor>();
        services.TryAddSingleton<OutboxStore>();
        services.TryAddSingleton<HistoryStore>();
        services.TryAddSingleton<PartitionMaintenance>();
        services.TryAddSingleton<IdempotencyKeyStore>();
        services.TryAddSingleton<OutboxDispatcher>();
        services.TryAddSingleton<EngineMaintenance>();
        services.TryAddSingleton<SchemaMigrator>();
        // Hosted services start in the order they are registered, each after the one before has started: the
        // database is ready before anything that uses it runs.
        services.AddHostedService<DatabasePreparationService>();
        return services;
    }

    /// <summary>
    /// Adds the worker role's loops: the job executor, the outbox dispatcher and the maintenance. They start after
    /// the database has been prepared, in whichever order this and <see cref="AddEngineRuntime"/> are called.
    /// </summary>
    public static IServiceCollection AddEngineWorkers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // First, also if the runtime is added after this.
        services.AddHostedService<DatabasePreparationService>();
        services.AddHostedService<JobExecutorService>();
        services.AddHostedService<OutboxDispatcherService>();
        services.AddHostedService<MaintenanceService>();
        return services;
    }

    /// <summary>
    /// Registers the handler of the service tasks whose <c>ext:type</c> is <paramref name="type"/>. Each job gets an
    /// instance from a scope of its own, so the handler may depend on scoped services.
    /// </summary>
    public static IServiceCollection AddServiceTaskHandler<THandler>(this IServiceCollection services, string type)
        where THandler : class, IServiceTaskHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(type);
        return services.AddKeyedScoped<IServiceTaskHandler, THandler>(type);
    }

    private static NpgsqlDataSource CreateDataSource(EngineOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new InvalidOperationException(
                "The engine has no database: set EngineOptions.ConnectionString or register an NpgsqlDataSource.");
        }

        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        if (options.MaxPoolSize is { } poolSize)
        {
            // The option would replace the keyword without a word (the host always sets the option), so both is a mistake.
            if (builder.ShouldSerialize(MaxPoolSizeKeyword))
            {
                throw new InvalidOperationException(
                    $"The connection string sets '{MaxPoolSizeKeyword}' ({builder.MaxPoolSize}) and Engine:MaxPoolSize ({poolSize}) "
                    + "is set as well. Set the pool size only in Engine:MaxPoolSize: the host sizes the pool by its roles unless it is set.");
            }

            builder.MaxPoolSize = poolSize;
        }

        if (options.MaxAutoPrepare is { } autoPrepare)
        {
            builder.MaxAutoPrepare = autoPrepare;
        }
        else if (!builder.ShouldSerialize(MaxAutoPrepareKeyword))
        {
            builder.MaxAutoPrepare = EngineOptions.DefaultMaxAutoPrepare;
        }

        var dataSource = new NpgsqlDataSourceBuilder(builder.ConnectionString) { Name = DataSourceName };

        // A command is a span only inside another activity (an API request, an engine command). The loops of a worker poll
        // the database all day with no parent: a root span for each would be about a thousand every two minutes of idleness.
        dataSource.ConfigureTracing(tracing => tracing
            .ConfigureCommandFilter(_ => Activity.Current is not null)
            .ConfigureBatchFilter(_ => Activity.Current is not null));
        return dataSource.Build();
    }
}
