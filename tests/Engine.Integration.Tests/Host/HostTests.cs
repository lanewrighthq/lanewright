using System.Globalization;
using System.Net;
using System.Text.Json;
using Engine.Host;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence;
using Engine.Runtime.History;
using Engine.Runtime.Hosting;
using Engine.Runtime.Jobs;
using Engine.Runtime.Maintenance;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Engine.Integration.Tests.Host;

public class HostTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private static readonly string[] AllChecks =
        ["engine-database", "engine-jobs", "engine-outbox", "engine-partitions", "engine-started"];

    private EngineApiFactory Factory(string roles = "api", params (string Key, string? Value)[] settings) =>
        new(Database, roles, settings.ToDictionary(setting => setting.Key, setting => setting.Value));

    private static IEnumerable<KeyValuePair<string, string?>> Pairs((string Key, string? Value)[] settings) =>
        settings.Select(setting => KeyValuePair.Create(setting.Key, setting.Value));

    // A host built on the test thread, from command-line arguments like those of a real start; the settings after the
    // defaults replace them. Start and disposal then happen on this thread, with no entry-point thread of a factory.
    private WebApplication BuildHost(string roles, params (string Key, string? Value)[] settings) =>
        EngineHostBuilder.Build(
            EngineApiFactory.ToArguments(EngineApiFactory.HostSettings(Database.HostConnectionString, roles).Concat(Pairs(settings))));

    // Builds and starts the host as Program does, on this thread; it must refuse, and the exception it ends in is returned.
    // Some options are read while the host is built (the API's endpoints), the others when it starts.
    private async Task<Exception> StartRefusedAsync(string roles, params (string Key, string? Value)[] settings)
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var host = BuildHost(roles, settings);
            await host.StartAsync(Ct);
        });
        return Innermost(failure);
    }

    private static Type[] HostedServices(EngineApiFactory factory) =>
        [.. factory.Services.GetServices<IHostedService>().Select(service => service.GetType())];

    // The exception a failed start ends in: the factory wraps it, and a bad option may fail more than one check.
    private static Exception Innermost(Exception failure)
    {
        while (failure.InnerException is { } inner)
        {
            failure = inner;
        }

        return failure;
    }

    // Q9: the host's default is a log file in the application's folder; a test host never writes one. The files before and
    // after are compared (the folders of LogFileTests, which write files on purpose, are left out).
    [Fact]
    public async Task A_test_host_writes_no_log_file()
    {
        var before = LogFiles();

        await using (var factory = Factory())
        {
            using var client = factory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Ct)).StatusCode);
        }

        Assert.Equal(before, LogFiles());
    }

    private static string[] LogFiles() => [.. Directory.GetFiles(AppContext.BaseDirectory, "*.log", SearchOption.AllDirectories)
        .Where(file => !file.Contains("log-file-tests-", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("api", "Api")]
    [InlineData("worker", "Worker")]
    [InlineData("api,worker", "Api, Worker")]
    [InlineData(" Worker , api ", "Api, Worker")]
    public void Roles_parse_from_configuration(string value, string expected) =>
        Assert.Equal(Enum.Parse<HostRoles>(expected), new EngineHostOptions { Roles = value }.ParseRoles());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("web")]
    [InlineData("api,,worker")]
    public void Unknown_roles_are_refused(string? value)
    {
        var error = Assert.Throws<ArgumentException>(() => new EngineHostOptions { Roles = value }.ParseRoles());

        Assert.Contains("Host:Roles", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Api", 32)]
    [InlineData("Worker", 24)]
    [InlineData("Api, Worker", 56)]
    public void Default_pool_size_follows_the_roles(string roles, int expected) =>
        Assert.Equal(expected, PoolSizing.For(Enum.Parse<HostRoles>(roles), new JobExecutorOptions()));

    [Fact]
    public void Pool_size_follows_the_job_concurrency()
    {
        var jobs = new JobExecutorOptions { MaxConcurrency = 8, TimerConcurrency = 2 };

        Assert.Equal(14, PoolSizing.For(HostRoles.Worker, jobs));
    }

    [Fact]
    public async Task Configured_pool_size_wins()
    {
        await using var factory = Factory("api", ("Engine:MaxPoolSize", "9"));

        var settings = new NpgsqlConnectionStringBuilder(factory.Services.GetRequiredService<NpgsqlDataSource>().ConnectionString);
        Assert.Equal(9, settings.MaxPoolSize);
    }

    [Fact]
    public async Task Without_a_configured_pool_size_the_roles_decide()
    {
        // An empty value binds to null, which is what an unset option is.
        await using var factory = Factory("api,worker", ("Engine:MaxPoolSize", ""));

        var settings = new NpgsqlConnectionStringBuilder(factory.Services.GetRequiredService<NpgsqlDataSource>().ConnectionString);
        Assert.Equal(56, settings.MaxPoolSize);
    }

    [Fact]
    public async Task Api_only_host_runs_no_worker_loops()
    {
        await using var api = Factory("api");
        await using var worker = Factory("worker");
        Type[] loops = [typeof(JobExecutorService), typeof(OutboxDispatcherService), typeof(MaintenanceService)];

        var apiServices = HostedServices(api);
        var workerServices = HostedServices(worker);

        Assert.Contains(typeof(DatabasePreparationService), apiServices);
        Assert.Empty(apiServices.Intersect(loops));
        Assert.Contains(typeof(DatabasePreparationService), workerServices);
        Assert.Empty(loops.Except(workerServices));
    }

    [Fact]
    public async Task Api_options_are_validated_only_for_the_api_role()
    {
        await using var worker = Factory("worker", ("Api:MaxPageSize", "0"));

        Assert.NotNull(worker.Services);
        var failure = await StartRefusedAsync("api", ("Api:MaxPageSize", "0"));
        var invalid = Assert.IsType<OptionsValidationException>(failure);
        Assert.Contains("MaxPageSize", invalid.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Engine:ConnectionString", "")]
    [InlineData("Engine:MaxPoolSize", "0")]
    [InlineData("Engine:Commands:MaxConflictRetries", "-1")]
    [InlineData("Engine:Jobs:BatchSize", "0")]
    [InlineData("Engine:Outbox:BatchSize", "0")]
    [InlineData("Engine:Maintenance:MonthsAhead", "0")]
    [InlineData("Engine:Health:JobLagDegraded", "00:00:00")]
    [InlineData("Host:ShutdownTimeout", "00:00:06")]
    [InlineData("Telemetry:ServiceName", "")]
    [InlineData("Telemetry:OtlpEndpoint", "/relative")]
    [InlineData("Api:MaxPageSize", "0")]
    [InlineData("Auth:Audience", "")]
    [InlineData("Auth:Authority", "http://issuer.test")]
    public async Task Every_options_class_is_validated_on_start(string key, string value)
    {
        var failure = await StartRefusedAsync("api,worker", (key, value));

        var invalid = Assert.IsType<OptionsValidationException>(failure);
        Assert.Contains(key.Split(':')[^1], invalid.Message, StringComparison.Ordinal);
    }

    // Roles decide what is registered, so they are read while the host is built.
    [Fact]
    public async Task Unknown_roles_stop_the_host_before_it_is_built()
    {
        var failure = Innermost(Assert.ThrowsAny<Exception>(() => BuildHost("web")));

        var invalid = Assert.IsType<ArgumentException>(failure);
        Assert.Contains("Host:Roles", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shutdown_timeout_comes_from_the_host_options()
    {
        await using var factory = Factory("api", ("Host:ShutdownTimeout", "00:00:45"));

        Assert.Equal(TimeSpan.FromSeconds(45), factory.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout);
    }

    [Theory]
    [InlineData("api")]
    [InlineData("worker")]
    [InlineData("api,worker")]
    public async Task Health_endpoints_answer_for_every_role(string roles)
    {
        await using var factory = Factory(roles);
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live", Ct);
        var ready = await client.GetAsync("/health/ready", Ct);
        var all = await client.GetAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("Healthy", await live.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        var body = await all.Content.ReadAsStringAsync(Ct);
        using var report = JsonDocument.Parse(body);
        Assert.Equal("Healthy", report.RootElement.GetProperty("status").GetString());
        var entries = report.RootElement.GetProperty("entries").EnumerateObject().ToList();
        Assert.Equal(AllChecks, entries.Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.All(entries, entry => Assert.Equal(
            ["description", "status"], entry.Value.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal)));
        Assert.DoesNotContain("exception", body, StringComparison.OrdinalIgnoreCase);
    }

    // Ready decides by check name: an unreachable database must turn it away while the node stays alive.
    [Fact]
    public async Task Ready_fails_when_the_database_check_fails_but_live_stays_healthy()
    {
        var unreachable = new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = 1, Timeout = 2, Pooling = false };
        await using var dead = NpgsqlDataSource.Create(unreachable.ConnectionString);
        await using var factory = new EngineApiFactory(
            Database, "api", null, services => services.AddSingleton(new DatabaseProbe(dead)));
        using var client = factory.CreateClient();

        var ready = await client.GetAsync("/health/ready", Ct);
        var live = await client.GetAsync("/health/live", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Pool_larger_than_the_server_allows_is_logged()
    {
        var limits = await new DatabaseProbe(Db).GetConnectionLimitsAsync(Ct);
        var pool = (limits.Available + 1).ToString(CultureInfo.InvariantCulture);
        await using var factory = Factory("api", ("Engine:MaxPoolSize", pool));

        _ = factory.Services;

        var logged = Assert.Single(factory.Logs.Named("PoolExceedsServer"));
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.Contains(pool, logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pool_that_fits_the_server_is_not_logged()
    {
        await using var factory = Factory("api");

        _ = factory.Services;

        Assert.Empty(factory.Logs.Named("PoolExceedsServer"));
    }

    // M7: the host sizes the pool itself; a size in the connection string as well is a mistake, not something to overwrite.
    [Fact]
    public async Task A_pool_size_in_the_connection_string_stops_the_host()
    {
        var failure = await StartRefusedAsync("api", ("Engine:ConnectionString", $"{Database.HostConnectionString};Maximum Pool Size=5"));

        Assert.Contains("Engine:MaxPoolSize", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Telemetry_is_registered_only_with_an_endpoint()
    {
        await using var without = Factory("api");
        await using var with = Factory("api", ("Telemetry:OtlpEndpoint", "http://127.0.0.1:4317"));

        Assert.Null(without.Services.GetService<MeterProvider>());
        Assert.Null(without.Services.GetService<TracerProvider>());
        Assert.Null(without.Services.GetService<LoggerProvider>());
        Assert.NotNull(with.Services.GetService<MeterProvider>());
        Assert.NotNull(with.Services.GetService<TracerProvider>());
        Assert.NotNull(with.Services.GetService<LoggerProvider>());
    }
}
