using Engine.Core.Tests.Harness;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Partitions;
using Engine.Runtime;
using Engine.Runtime.History;
using Engine.Runtime.Hosting;
using Engine.Runtime.Jobs;
using Engine.Runtime.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Engine.Integration.Tests.Runtime;

public class HostingTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The hosts that only prepare the database run on this clock, so that their month does not depend on the day of
    // the test run.
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 30, 23, 59, 0, TimeSpan.Zero);

    private static IHost BuildHost(
        TestDatabase database,
        RecordingLoggerProvider logs,
        bool workers = true,
        Action<EngineOptions>? configure = null,
        Action<IServiceCollection>? services = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders().AddProvider(logs);
        if (!workers)
        {
            builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(FixedNow));
        }

        services?.Invoke(builder.Services);
        builder.Services.AddEngineRuntime(options =>
        {
            options.ConnectionString = database.ConnectionString;
            configure?.Invoke(options);
        });
        if (workers)
        {
            builder.Services.AddEngineWorkers();
            builder.Services.AddServiceTaskHandler<RecordingHandler>("send-email");
        }

        return builder.Build();
    }

    private static async Task<T> ScalarAsync<T>(TestDatabase database, string sql)
    {
        await using var command = database.DataSource.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static string PartitionOf(DateTimeOffset now) =>
        PartitionMaintenance.PartitionName("history_event", now.Year, now.Month);

    [Fact]
    public async Task Host_prepares_an_empty_database_and_runs_the_workers()
    {
        await using var database = await fixture.CreateDatabaseAsync(migrated: false);
        var logs = new RecordingLoggerProvider();
        using var host = BuildHost(database, logs);

        await host.StartAsync(Ct);
        // Read after the host prepared its months: even if a new month has begun since, it is one of the months ahead.
        var month = PartitionOf(DateTimeOffset.UtcNow);

        Assert.True(await ScalarAsync<bool>(database, "SELECT to_regclass('process_instance') IS NOT NULL"));
        Assert.True(await ScalarAsync<bool>(database, $"SELECT to_regclass('{month}') IS NOT NULL"));
        var engine = host.Services.GetRequiredService<IProcessEngine>();
        await engine.DeployAsync(Tenant, BpmnXml.Wrap(Processes.ServiceThenTask(), "p"), Ct);
        var id = (await engine.StartAsync(Tenant, "p", ct: Ct)).InstanceId;
        await Eventually.AssertAsync(async () => await ScalarAsync<long>(
            database, "SELECT count(*) FROM user_task WHERE element_id = 'after'") == 1);
        await Eventually.AssertAsync(async () => await ScalarAsync<long>(
            database, $"SELECT count(*) FROM history_event WHERE instance_id = '{id}'") >= 5);

        await host.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public void Api_role_registers_no_worker_loops()
    {
        static Type?[] Hosted(IServiceCollection services) =>
            [.. services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType)];

        var api = new ServiceCollection().AddEngineRuntime();
        Assert.Equal([typeof(DatabasePreparationService)], Hosted(api));

        api.AddEngineWorkers();
        Assert.Equal(
            [
                typeof(DatabasePreparationService), typeof(JobExecutorService), typeof(OutboxDispatcherService),
                typeof(MaintenanceService),
            ],
            Hosted(api));

        // The preparation stays first even if the workers are asked for before the runtime, and nothing is added twice.
        var reversed = new ServiceCollection().AddEngineWorkers().AddEngineRuntime().AddEngineWorkers();
        Assert.Equal(Hosted(api), Hosted(reversed));
    }

    // A month that cannot get its partition must not keep the host from starting (F5).
    [Fact]
    public async Task A_blocked_partition_is_logged_and_the_host_starts()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await ScalarAsync<int>(
            database,
            "INSERT INTO history_event (tenant_id, instance_id, instance_version, ordinal, kind, at) " +
            $"VALUES ('t1', gen_random_uuid(), 1, 0, 'X', '{FixedNow:O}') RETURNING 1");
        var logs = new RecordingLoggerProvider();
        using var host = BuildHost(database, logs, workers: false);

        await host.StartAsync(Ct);

        var logged = Assert.Single(logs.Named("PartitionsBlocked"));
        Assert.Contains(PartitionOf(FixedNow), logged.Exception!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(PartitionOf(FixedNow.AddMonths(1)), logged.Exception.Message, StringComparison.Ordinal);
        await host.StopAsync(Ct);
    }

    // M6: every options class is checked at start-up, also one only a first request would build.
    [Fact]
    public async Task A_host_with_bad_command_options_does_not_start()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(
            database,
            new RecordingLoggerProvider(),
            workers: false,
            services: services => services.Configure<Engine.Runtime.Commands.CommandProcessorOptions>(options => options.MaxStateBytes = 0));

        var error = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("MaxStateBytes", error.Message, StringComparison.Ordinal);
    }

    private static NpgsqlConnectionStringBuilder DataSourceSettings(IHost host) =>
        new(host.Services.GetRequiredService<NpgsqlDataSource>().ConnectionString);

    [Fact]
    public async Task Pool_size_and_auto_prepare_come_from_the_options()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(
            database, new RecordingLoggerProvider(), workers: false, configure: options =>
            {
                options.ConnectionString = database.HostConnectionString;
                options.MaxPoolSize = 7;
                options.MaxAutoPrepare = 16;
            });

        var settings = DataSourceSettings(host);

        Assert.Equal((7, 16), (settings.MaxPoolSize, settings.MaxAutoPrepare));
    }

    // M7: the host always sets Engine:MaxPoolSize, which would replace a Maximum Pool Size in the connection string without a
    // word. Both together is a configuration mistake and stops the start.
    [Theory]
    [InlineData("Maximum Pool Size")]
    [InlineData("MaxPoolSize")]
    public async Task A_pool_size_in_the_connection_string_and_in_the_options_stops_the_start(string keyword)
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(
            database, new RecordingLoggerProvider(), workers: false, configure: options =>
            {
                options.ConnectionString = $"{database.HostConnectionString};{keyword}=12";
                options.MaxPoolSize = 7;
            });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Engine:MaxPoolSize", error.Message, StringComparison.Ordinal);
        Assert.Contains("Maximum Pool Size", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_options_the_pool_size_stays_and_auto_prepare_is_64()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(database, new RecordingLoggerProvider(), workers: false);

        var settings = DataSourceSettings(host);

        Assert.Equal(
            (new NpgsqlConnectionStringBuilder(database.ConnectionString).MaxPoolSize, 64),
            (settings.MaxPoolSize, settings.MaxAutoPrepare));
    }

    // An operator's own Max Auto Prepare is not overwritten when the option says nothing (G17).
    [Theory]
    [InlineData("Max Auto Prepare")]
    [InlineData("MaxAutoPrepare")]
    public async Task Auto_prepare_in_the_connection_string_stays_when_the_option_is_null(string keyword)
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(
            database, new RecordingLoggerProvider(), workers: false, configure: options => options.ConnectionString += $";{keyword}=0");

        Assert.Equal(0, DataSourceSettings(host).MaxAutoPrepare);
    }

    [Theory]
    [InlineData(nameof(EngineOptions.MaxPoolSize))]
    [InlineData(nameof(EngineOptions.MaxAutoPrepare))]
    public async Task Engine_options_out_of_range_stop_the_host(string option)
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(
            database, new RecordingLoggerProvider(), workers: false, configure: options =>
            {
                if (option == nameof(EngineOptions.MaxPoolSize))
                {
                    options.MaxPoolSize = 0;
                }
                else
                {
                    options.MaxAutoPrepare = -1;
                }
            });

        var error = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains(option, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_migration_keeps_the_host_from_starting()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await ScalarAsync<int>(database, "UPDATE schema_migration SET checksum = '\\x00' RETURNING 1");
        using var host = BuildHost(database, new RecordingLoggerProvider(), workers: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));
    }

    [Fact]
    public async Task Without_migration_on_startup_the_partitions_are_still_prepared()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await ScalarAsync<int>(database, "UPDATE schema_migration SET checksum = '\\x00' RETURNING 1");
        using var host = BuildHost(
            database, new RecordingLoggerProvider(), workers: false, options => options.MigrateOnStartup = false);

        await host.StartAsync(Ct);

        Assert.True(await ScalarAsync<bool>(database, $"SELECT to_regclass('{PartitionOf(FixedNow)}') IS NOT NULL"));
        Assert.True(await ScalarAsync<bool>(database, $"SELECT to_regclass('{PartitionOf(FixedNow.AddMonths(2))}') IS NOT NULL"));
        await host.StopAsync(Ct);
    }

    // A host of the API role builds no maintenance, but its preparation of the months is held to the same options.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task An_api_host_with_too_few_months_ahead_does_not_start(int monthsAhead)
    {
        await using var database = await fixture.CreateDatabaseAsync();
        using var host = BuildHost(
            database,
            new RecordingLoggerProvider(),
            workers: false,
            services: services => services.Configure<MaintenanceOptions>(options => options.MonthsAhead = monthsAhead));

        // Checked when the host starts, before any service is built (M6).
        var error = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains(nameof(MaintenanceOptions.MonthsAhead), error.Message, StringComparison.Ordinal);
        Assert.False(await ScalarAsync<bool>(database, $"SELECT to_regclass('{PartitionOf(FixedNow)}') IS NOT NULL"));
    }

    // Without the schema, preparing the partitions fails: that is logged too, and the host starts (F5).
    [Fact]
    public async Task An_unprepared_schema_without_migration_is_logged_and_the_host_starts()
    {
        await using var database = await fixture.CreateDatabaseAsync(migrated: false);
        var logs = new RecordingLoggerProvider();
        using var host = BuildHost(database, logs, workers: false, options => options.MigrateOnStartup = false);

        await host.StartAsync(Ct);

        Assert.IsType<PostgresException>(Assert.Single(logs.Named("PartitionPreparationFailed")).Exception);
        await host.StopAsync(Ct);
    }
}
