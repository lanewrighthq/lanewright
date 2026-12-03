using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Partitions;
using Engine.Runtime.Health;
using Engine.Runtime.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Engine.Integration.Tests.Runtime;

public class HealthCheckTests(PostgresFixture fixture)
{
    private static readonly string[] Names = ["engine-database", "engine-jobs", "engine-outbox", "engine-partitions"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<RuntimeHarness> HarnessAsync(string? body = null)
    {
        var h = await RuntimeHarness.CreateAsync(fixture, services => services.AddHealthChecks().AddEngineChecks());
        if (body is not null)
        {
            await h.DeployAsync(body);
        }

        return h;
    }

    private static async Task<HealthReportEntry> CheckAsync(IServiceProvider services, string name)
    {
        var report = await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(check => check.Name == name, Ct);
        return Assert.Single(report.Entries).Value;
    }

    private static async Task<HealthStatus> StatusAsync(RuntimeHarness h, string name) => (await CheckAsync(h.Services, name)).Status;

    [Fact]
    public async Task Database_check_is_healthy_and_unreachable_database_is_unhealthy()
    {
        await using var h = await HarnessAsync();
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-database"));

        // Nothing listens there. Every check reports it, with the reason, and none throws (F11).
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=y;Timeout=1"));
        services.AddEngineRuntime();
        services.AddHealthChecks().AddEngineChecks();
        await using var provider = services.BuildServiceProvider();

        foreach (var name in Names)
        {
            var entry = await CheckAsync(provider, name);
            Assert.Equal(HealthStatus.Unhealthy, entry.Status);
            Assert.NotNull(entry.Exception);
            Assert.False(string.IsNullOrEmpty(entry.Description));
        }
    }

    [Fact]
    public async Task Job_lag_degrades_then_fails()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask());
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-jobs"));
        await h.StartAsync();

        h.Time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-jobs"));
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HealthStatus.Degraded, await StatusAsync(h, "engine-jobs"));
        h.Time.Advance(TimeSpan.FromSeconds(50));
        Assert.Equal(HealthStatus.Unhealthy, await StatusAsync(h, "engine-jobs"));

        // A job a worker holds is not waiting.
        await h.ScalarAsync<int>("UPDATE job SET locked_by = 'w', locked_until = @until RETURNING 1", new { until = h.Time.GetUtcNow().AddMinutes(1) });
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-jobs"));
    }

    [Fact]
    public async Task Outbox_lag_degrades_then_fails()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        await h.StartAsync(vars: new() { ["initiator"] = "ali" });

        h.Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-outbox"));
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HealthStatus.Degraded, await StatusAsync(h, "engine-outbox"));
        h.Time.Advance(TimeSpan.FromSeconds(270));
        Assert.Equal(HealthStatus.Unhealthy, await StatusAsync(h, "engine-outbox"));

        await h.DispatchAsync();
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-outbox"));
    }

    [Fact]
    public async Task Lag_thresholds_come_from_the_options()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, services =>
        {
            services.AddHealthChecks().AddEngineChecks();
            services.Configure<HealthOptions>(options =>
            {
                options.JobLagDegraded = TimeSpan.FromSeconds(1);
                options.JobLagUnhealthy = TimeSpan.FromSeconds(2);
            });
        });
        await h.DeployAsync(Processes.ServiceThenTask());
        await h.StartAsync();

        h.Time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(HealthStatus.Unhealthy, await StatusAsync(h, "engine-jobs"));
    }

    [Fact]
    public async Task Missing_next_month_partition_is_degraded()
    {
        await using var h = await HarnessAsync();
        Assert.Equal(HealthStatus.Degraded, await StatusAsync(h, "engine-partitions"));

        await h.Services.GetRequiredService<PartitionMaintenance>().EnsureAsync(h.Time.GetUtcNow(), 2, Ct);

        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-partitions"));
    }

    [Fact]
    public async Task Rows_in_default_partition_are_degraded()   // Review Focus 5
    {
        await using var h = await HarnessAsync();
        await h.Services.GetRequiredService<PartitionMaintenance>().EnsureAsync(RuntimeHarness.StartTime, 2, Ct);
        Assert.Equal(HealthStatus.Healthy, await StatusAsync(h, "engine-partitions"));

        await h.ScalarAsync<int>(
            """
            INSERT INTO instance_summary (tenant_id, id, definition_id, status, started_at, ended_at)
            VALUES ('t1', gen_random_uuid(), gen_random_uuid(), 'Completed', @at, @at) RETURNING 1
            """,
            new { at = new DateTimeOffset(2031, 5, 10, 0, 0, 0, TimeSpan.Zero) });

        var entry = await CheckAsync(h.Services, "engine-partitions");
        Assert.Equal(HealthStatus.Degraded, entry.Status);
        Assert.Contains("default", entry.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void AddEngineChecks_registers_four_named_checks()
    {
        var services = new ServiceCollection();
        services.AddHealthChecks().AddEngineChecks();
        using var provider = services.BuildServiceProvider();

        Assert.Equal(
            Names,
            provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Select(r => r.Name));
    }

    [Fact]
    public async Task Thresholds_that_cannot_work_are_refused()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, services =>
        {
            services.AddHealthChecks().AddEngineChecks();
            services.Configure<HealthOptions>(options => options.OutboxLagUnhealthy = TimeSpan.FromSeconds(1));
        });

        Assert.Throws<OptionsValidationException>(() => h.Services.GetRequiredService<IOptions<HealthOptions>>().Value);
    }
}
