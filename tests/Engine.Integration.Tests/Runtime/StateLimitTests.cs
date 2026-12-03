using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Runtime;
using Engine.Runtime.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Runtime;

public class StateLimitTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private const int Cap = 4096;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Action<IServiceCollection> SmallCap =>
        services => services.Configure<CommandProcessorOptions>(options => options.MaxStateBytes = Cap);

    private static Task<ProcessedCommand> SetVariablesAsync(RuntimeHarness h, Guid id, JsonObject variables) =>
        h.Commands.ExecuteAsync(new CommandRequest(Tenant, InstanceTarget.Instance(id), new SetVariables(variables)), Ct);

    [Fact]
    public void Default_state_cap_is_256_KB() => Assert.Equal(262_144, new CommandProcessorOptions().MaxStateBytes);

    [Fact]
    public async Task Command_that_grows_the_state_over_the_cap_is_rejected_and_stores_nothing()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, SmallCap);
        await h.DeployAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        var outbox = await h.ScalarAsync<long>("SELECT count(*) FROM outbox");

        var error = await Assert.ThrowsAsync<EngineException>(
            () => h.CompleteTaskAsync(id, "t1", new() { ["big"] = new string('x', 5000) }));

        Assert.Equal(EngineErrorCode.StateTooLarge, error.Code);
        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Equal(["t1"], (await h.TasksAsync(id)).Select(task => task.ElementId));
        Assert.Equal(outbox, await h.ScalarAsync<long>("SELECT count(*) FROM outbox"));
    }

    [Fact]
    public async Task Start_over_the_cap_stores_nothing()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, SmallCap);
        await h.DeployAsync(Processes.UserTask);

        var error = await Assert.ThrowsAsync<EngineException>(() => h.Engine.StartAsync(
            Tenant, "p", new() { ["initiator"] = new string('x', 5000) }, idempotencyKey: "k", ct: Ct));

        Assert.Equal(EngineErrorCode.StateTooLarge, error.Code);
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM idempotency_key"));
    }

    [Fact]
    public async Task An_ending_command_is_not_held_to_the_cap()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, SmallCap);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });

        // The state that would be too large is never stored: the instance ends.
        var result = await h.CompleteTaskAsync(id, "t", new() { ["big"] = new string('x', 5000) });

        Assert.Equal(CommandStatus.Applied, result.Status);
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
    }

    [Fact]
    public async Task Shrinking_an_oversized_state_is_allowed_and_other_commands_are_never_size_checked()
    {
        await using var a = await RuntimeHarness.CreateAsync(fixture);
        await a.DeployAsync(Processes.BoundaryTask);
        var id = await a.StartAsync();
        await SetVariablesAsync(a, id, new() { ["big"] = new string('x', 6000) });
        await using var b = await RuntimeHarness.CreateAsync(fixture, SmallCap, database: a.Database);

        // a) Growing it further is refused.
        var error = await Assert.ThrowsAsync<EngineException>(() => SetVariablesAsync(b, id, new() { ["x"] = 1 }));
        Assert.Equal(EngineErrorCode.StateTooLarge, error.Code);

        // b) A timer is never refused for size.
        var job = Assert.Single(await b.JobsAsync(id));
        var fired = await b.Commands.ExecuteAsync(
            new CommandRequest(Tenant, InstanceTarget.Instance(id), new FireTimer(job.Id)), Ct);
        Assert.Equal(CommandOutcome.Applied, fired.Outcome);
        Assert.Equal(["escalate"], (await b.TasksAsync(id)).Select(task => task.ElementId));

        // c) Shrinking is allowed.
        Assert.Equal(CommandOutcome.Applied, (await SetVariablesAsync(b, id, new() { ["big"] = null })).Outcome);
        Assert.Equal(4, await b.VersionAsync(id));
    }
}
