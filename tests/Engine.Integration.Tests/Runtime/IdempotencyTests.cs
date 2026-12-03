using Engine.Core.Execution;
using Engine.Core.Tests.Harness;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Runtime;
using Engine.Runtime.Commands;

namespace Engine.Integration.Tests.Runtime;

public class IdempotencyTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<CommandResult> StartAsync(RuntimeHarness h, string key, string tenant = Tenant) =>
        h.Engine.StartAsync(tenant, "p", new() { ["initiator"] = "ali" }, idempotencyKey: key, ct: Ct);

    private static async Task<RuntimeHarness> UserTaskHarnessAsync(PostgresFixture fixture, string body)
    {
        var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(body);
        return h;
    }

    [Fact]
    public async Task Start_with_the_same_key_twice_starts_one_instance()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);

        var first = await StartAsync(h, "k");
        var second = await StartAsync(h, "k");

        Assert.Equal(CommandStatus.Applied, first.Status);
        Assert.Equal(new CommandResult(first.InstanceId, CommandStatus.Duplicate), second);
        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
    }

    [Fact]
    public async Task Concurrent_starts_with_the_same_key_start_one_instance()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => StartAsync(h, "k"), Ct)));

        Assert.Single(results, result => result.Status == CommandStatus.Applied);
        Assert.Equal(7, results.Count(result => result.Status == CommandStatus.Duplicate));
        Assert.Single(results.Select(result => result.InstanceId).Distinct());
        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
    }

    [Fact]
    public async Task Completing_twice_with_the_same_key_is_Duplicate_not_TaskNotFound()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);
        var id = (await StartAsync(h, "start")).InstanceId;
        var task = Assert.Single(await h.TasksAsync(id));

        var first = await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "ali", "done", Ct);
        var second = await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "ali", "done", Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Applied), first);
        Assert.Equal(new CommandResult(id, CommandStatus.Duplicate), second);
    }

    [Fact]
    public async Task Repeating_a_keyed_command_on_an_active_instance_is_Duplicate()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.TwoTasks);
        var id = await h.StartAsync();
        var t1 = Assert.Single(await h.TasksAsync(id));

        await h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", "k", Ct);
        var again = await h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", "k", Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Duplicate), again);
        Assert.Equal(2, await h.VersionAsync(id));
    }

    [Fact]
    public async Task A_keyed_command_that_the_core_refuses_after_it_was_applied_is_Duplicate()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.TwoTasks);
        var id = await h.StartAsync();
        var t1 = Assert.Single(await h.TasksAsync(id));
        // Aimed at the instance, so that the repeat finds its row (now waiting at t2) and the core refuses it.
        var request = new CommandRequest(Tenant, InstanceTarget.Instance(id), new CompleteUserTask(t1.Id, null, "user"))
        {
            IdempotencyKey = "k",
        };
        await h.Commands.ExecuteAsync(request, Ct);

        Assert.Equal(new ProcessedCommand(id, CommandOutcome.Duplicate), await h.Commands.ExecuteAsync(request, Ct));
        Assert.Equal(2, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Concurrent_keyed_completions_apply_once()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.TwoTasks);
        var id = await h.StartAsync();
        var t1 = Assert.Single(await h.TasksAsync(id));

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(
            () => h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", "k", Ct), Ct)));

        Assert.Single(results, result => result.Status == CommandStatus.Applied);
        Assert.All(results, result => Assert.Equal(id, result.InstanceId));
        Assert.Equal(2, await h.VersionAsync(id));
    }

    // M10: a key names one request (its command and what it is aimed at). Used for another one, it is refused,
    // and the other request does not run.
    [Fact]
    public async Task A_key_reused_for_another_request_is_IdempotencyKeyReused()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.TwoTasks);
        var one = await h.StartAsync();
        var two = await h.StartAsync();
        var taskOne = Assert.Single(await h.TasksAsync(one));
        var taskTwo = Assert.Single(await h.TasksAsync(two));
        await h.Engine.CompleteUserTaskAsync(Tenant, taskOne.Id, null, "user", "k", Ct);
        await h.Engine.SetVariablesAsync(Tenant, two, new() { ["a"] = 1 }, "s", Ct);

        var otherTask = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, taskTwo.Id, null, "user", "k", Ct));
        var otherCommand = await Assert.ThrowsAsync<EngineException>(() => h.Engine.CancelAsync(Tenant, two, "stop", "s", Ct));
        var startWithIt = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.StartAsync(Tenant, "p", idempotencyKey: "k", ct: Ct));

        Assert.All([otherTask, otherCommand, startWithIt], error => Assert.Equal(EngineErrorCode.IdempotencyKeyReused, error.Code));
        Assert.Equal(["t1"], (await h.TasksAsync(two)).Select(task => task.ElementId));
        Assert.Equal(2, await h.VersionAsync(two));
        Assert.Equal(2, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        // The same request again is still a duplicate.
        Assert.Equal(
            new CommandResult(one, CommandStatus.Duplicate),
            await h.Engine.CompleteUserTaskAsync(Tenant, taskOne.Id, null, "user", "k", Ct));
    }

    [Fact]
    public async Task Failed_command_does_not_burn_its_key()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);
        var id = (await StartAsync(h, "start")).InstanceId;
        var task = Assert.Single(await h.TasksAsync(id));

        var error = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, Guid.NewGuid(), null, "ali", "k", Ct));
        var applied = await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "ali", "k", Ct);

        Assert.Equal(ExecutionErrorCode.TaskNotFound, error.Code);
        Assert.Equal(new CommandResult(id, CommandStatus.Applied), applied);
    }

    [Fact]
    public async Task Key_is_tenant_scoped()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);
        await h.Engine.DeployAsync("t2", BpmnXml.Wrap(Processes.UserTask, "p"), Ct);

        var one = await StartAsync(h, "k");
        var two = await StartAsync(h, "k", tenant: "t2");

        Assert.Equal((CommandStatus.Applied, CommandStatus.Applied), (one.Status, two.Status));
        Assert.NotEqual(one.InstanceId, two.InstanceId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\0b")]
    [InlineData("a{H}")]
    public async Task Empty_or_unstorable_key_is_InvalidInput(string key)
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);

        var error = await Assert.ThrowsAsync<EngineException>(() => StartAsync(h, CommandPrimitivesTests.Surrogates(key)));

        Assert.Equal(EngineErrorCode.InvalidInput, error.Code);
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
    }

    [Fact]
    public async Task Key_longer_than_128_characters_is_InvalidInput()
    {
        await using var h = await UserTaskHarnessAsync(fixture, Processes.UserTask);

        var error = await Assert.ThrowsAsync<EngineException>(() => StartAsync(h, new string('k', 129)));

        Assert.Equal(EngineErrorCode.InvalidInput, error.Code);
        Assert.Equal(CommandStatus.Applied, (await StartAsync(h, new string('k', CommandProcessorOptions.MaxIdempotencyKeyLength))).Status);
    }
}
