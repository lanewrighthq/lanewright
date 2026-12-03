using System.Diagnostics;
using System.Text.Json.Nodes;
using Engine.Core.Tests.Harness;
using Engine.Host;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime;
using Engine.Runtime.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Integration.Tests.Host;

public class ShutdownTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    // The real host on real Kestrel, with one handler that runs until it is asked to stop.
    [Fact]
    public async Task Stopping_a_worker_gives_back_the_job_of_a_handler_that_ends_in_the_grace()
    {
        var handler = new RecordingHandler { Behavior = async (_, ct) => await WaitUntilCancelledAsync(ct) };
        await using var app = EngineHostBuilder.Build(
            [
                "--urls=http://127.0.0.1:0",
                .. EngineApiFactory.ToArguments(EngineApiFactory.HostSettings(Database.HostConnectionString, "worker")),
            ],
            builder =>
            {
                builder.Logging.ClearProviders();
                builder.Services.AddKeyedSingleton<IServiceTaskHandler>(RuntimeHarness.HandlerType, handler);
            });
        await app.StartAsync(Ct);
        var engine = app.Services.GetRequiredService<IProcessEngine>();
        await engine.DeployAsync(Tenant, BpmnXml.Wrap(Processes.ServiceThenTask(), "p"), Ct);
        await engine.StartAsync(Tenant, "p", ct: Ct);

        await Eventually.AssertAsync(() => Task.FromResult(handler.Calls.Count == 1));
        Assert.True(await ScalarAsync<bool>("SELECT locked_until > clock_timestamp() FROM job"));
        var timeout = app.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout;

        var stopped = Stopwatch.StartNew();
        await app.StopAsync(Ct);

        Assert.True(stopped.Elapsed < timeout, $"Stopping took {stopped.Elapsed}, the timeout is {timeout}.");

        // Given back, not left to its lease (M4): free to be taken at once, with no attempt counted.
        Assert.True(await ScalarAsync<bool>("SELECT locked_until <= clock_timestamp() FROM job"));
        Assert.Equal((3, 0), (await ScalarAsync<int>("SELECT retries FROM job"), await ScalarAsync<int>("SELECT attempts FROM job")));
    }

    private static async Task<JsonObject?> WaitUntilCancelledAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return null;
    }
}
