using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Runtime;
using Engine.Runtime.Commands;

namespace Engine.Integration.Tests.Concurrency;

/// <summary>Commands that meet on the same instance at the same time, on the real clock with real conflict backoff.</summary>
public class InstanceContentionTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<RuntimeHarness> HarnessAsync(string body)
    {
        var h = await RuntimeHarness.CreateAsync(fixture, realTime: true);
        await h.DeployAsync(body);
        return h;
    }

    // The outcome of a command that may lose its race: its result, or the code of the refusal.
    private static async Task<(CommandStatus? Status, ExecutionErrorCode? Refused)> TryAsync(Func<Task<CommandResult>> command)
    {
        try
        {
            return ((await command()).Status, null);
        }
        catch (ExecutionException refused)
        {
            return (null, refused.Code);
        }
    }

    private static CommandRequest FireTimer(Guid instanceId, Guid jobId) =>
        new(Tenant, InstanceTarget.Instance(instanceId), new FireTimer(jobId));

    [Fact]
    public async Task Ten_parallel_completions_on_one_instance_all_apply()
    {
        await using var h = await HarnessAsync(Processes.Parallel(10));
        var id = await h.StartAsync();
        var tasks = await h.TasksAsync(id);
        Assert.Equal(10, tasks.Count);

        var results = await Task.WhenAll(tasks.Select(task => Task.Run(
            () => h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "user", ct: Ct), Ct)));

        Assert.All(results, result => Assert.Equal(new CommandResult(id, CommandStatus.Applied), result));
        Assert.Equal(11, await h.VersionAsync(id));
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(task => task.ElementId));
        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Completion_racing_with_its_boundary_timer_has_exactly_one_winner()
    {
        await using var h = await HarnessAsync(Processes.BoundaryTask);
        var instances = new List<(Guid Id, Guid TaskId, Guid JobId)>();
        for (var i = 0; i < 50; i++)
        {
            var id = await h.StartAsync();
            instances.Add((id, Assert.Single(await h.TasksAsync(id)).Id, Assert.Single(await h.JobsAsync(id)).Id));
        }

        var outcomes = await Task.WhenAll(instances.Select(async instance =>
        {
            var completing = Task.Run(() => TryAsync(() => h.Engine.CompleteUserTaskAsync(Tenant, instance.TaskId, null, "user", ct: Ct)), Ct);
            var firing = Task.Run(() => h.Commands.ExecuteAsync(FireTimer(instance.Id, instance.JobId), Ct), Ct);
            return (instance.Id, Completion: await completing, Fire: (await firing).Outcome);
        }));

        foreach (var (id, completion, fire) in outcomes)
        {
            var status = (await h.FindAsync(id))!.Status;
            var tasks = (await h.TasksAsync(id)).Select(task => task.ElementId).ToList();
            if (completion.Status == CommandStatus.Applied)
            {
                Assert.Equal((InstanceStatus.Completed, CommandOutcome.Unchanged), (status, fire));
                Assert.Empty(tasks);
            }
            else
            {
                // The losing completion can only have found its task gone.
                Assert.Equal(ExecutionErrorCode.TaskNotFound, completion.Refused);
                Assert.Equal((InstanceStatus.Active, CommandOutcome.Applied), (status, fire));
                Assert.Equal(["escalate"], tasks);
            }

            Assert.Empty(await h.JobsAsync(id));
        }

        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Duplicate_timer_fire_moves_the_token_once()
    {
        await using var h = await HarnessAsync(Processes.Timer);
        var instances = new List<(Guid Id, Guid JobId)>();
        for (var i = 0; i < 50; i++)
        {
            var id = await h.StartAsync();
            instances.Add((id, Assert.Single(await h.JobsAsync(id)).Id));
        }

        var outcomes = await Task.WhenAll(instances.Select(async instance =>
        {
            var fires = await Task.WhenAll(
                Task.Run(() => h.Commands.ExecuteAsync(FireTimer(instance.Id, instance.JobId), Ct), Ct),
                Task.Run(() => h.Commands.ExecuteAsync(FireTimer(instance.Id, instance.JobId), Ct), Ct));
            return (instance.Id, Outcomes: fires.Select(fire => fire.Outcome).Order().ToList());
        }));

        foreach (var (id, fireOutcomes) in outcomes)
        {
            Assert.Equal([CommandOutcome.Applied, CommandOutcome.Unchanged], fireOutcomes);
            Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
            Assert.Single(await h.HistoryAsync(id), entry => entry is { Kind: "ElementCompleted", ElementId: "wait" });
        }

        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Cancel_racing_with_completion_leaves_no_rows()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var instances = new List<(Guid Id, Guid TaskId)>();
        for (var i = 0; i < 50; i++)
        {
            var id = await h.StartAsync();
            instances.Add((id, Assert.Single(await h.TasksAsync(id)).Id));
        }

        var outcomes = await Task.WhenAll(instances.Select(async instance =>
        {
            var cancelling = Task.Run(() => h.Engine.CancelAsync(Tenant, instance.Id, "stop", ct: Ct), Ct);
            var completing = Task.Run(() => TryAsync(() => h.Engine.CompleteUserTaskAsync(Tenant, instance.TaskId, null, "user", ct: Ct)), Ct);
            return (Cancel: await cancelling, Completion: await completing);
        }));

        Assert.All(outcomes, outcome =>
        {
            Assert.Equal(CommandStatus.Applied, outcome.Cancel.Status);
            Assert.True(
                outcome.Completion is (CommandStatus.Applied, null) or (null, ExecutionErrorCode.TaskNotFound),
                $"Unexpected completion: {outcome.Completion}");
        });
        foreach (var (id, _) in instances)
        {
            Assert.Equal(InstanceStatus.Cancelled, (await h.FindAsync(id))!.Status);
        }

        foreach (var table in new[] { "user_task", "job", "incident", "process_instance" })
        {
            Assert.Equal(0, await h.ScalarAsync<long>($"SELECT count(*) FROM {table}"));
        }

        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Instances_do_not_interfere()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        var before = h.Store.CommitCalls;
        using var workers = new SemaphoreSlim(16);

        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(async () =>
        {
            await workers.WaitAsync(Ct);
            try
            {
                var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
                Assert.Equal(CommandStatus.Applied, (await h.CompleteTaskAsync(id, "t")).Status);
            }
            finally
            {
                workers.Release();
            }
        }, Ct)));

        Assert.Equal(200, await h.ScalarAsync<long>("SELECT count(*) FROM instance_summary WHERE status = 'Completed'"));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        // One commit for each start and each completion: no conflict anywhere.
        Assert.Equal(400, h.Store.CommitCalls - before);
        await ConsistencyChecker.AssertAsync(h);
    }

    // A client that sends its completion three times at once, with one idempotency key: one applies, the others are
    // duplicates, never TaskNotFound.
    [Fact]
    public async Task Parallel_keyed_repeats_of_one_completion_apply_once()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        var tasks = new List<(Guid Id, Guid TaskId)>();
        foreach (var id in await h.StartManyAsync(20, vars: new() { ["initiator"] = "ali" }))
        {
            tasks.Add((id, Assert.Single(await h.TasksAsync(id)).Id));
        }

        var results = await Task.WhenAll(tasks.Select(async task => await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            Task.Run(() => h.Engine.CompleteUserTaskAsync(Tenant, task.TaskId, null, "user", $"done-{task.Id}", Ct), Ct)))));

        Assert.All(results, repeats =>
        {
            Assert.Single(repeats, result => result.Status == CommandStatus.Applied);
            Assert.Equal(2, repeats.Count(result => result.Status == CommandStatus.Duplicate));
            Assert.Single(repeats.Select(result => result.InstanceId).Distinct());
        });
        await ConsistencyChecker.AssertAsync(h);
    }
}
