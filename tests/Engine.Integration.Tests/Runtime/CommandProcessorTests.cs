using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Runtime;
using Engine.Runtime.Commands;
using Npgsql;

namespace Engine.Integration.Tests.Runtime;

public class CommandProcessorTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ProcessedCommand> ExecuteAsync(RuntimeHarness h, CommandRequest request) =>
        h.Commands.ExecuteAsync(request, Ct);

    private static CommandRequest SetVariables(Guid instanceId, JsonObject variables) =>
        new(Tenant, InstanceTarget.Instance(instanceId), new SetVariables(variables));

    // A job row the state of the instance knows nothing about.
    private static async Task<Guid> InsertStrayTimerJobAsync(RuntimeHarness h, Guid instanceId)
    {
        var jobId = Guid.NewGuid();
        await h.ScalarAsync<int>(
            """
            INSERT INTO job (tenant_id, id, kind, instance_id, element_id, due_at, retries)
            VALUES (@Tenant, @jobId, 'Timer', @instanceId, 'wait', @at, 0)
            """,
            new { Tenant, jobId, instanceId, at = RuntimeHarness.StartTime });
        return jobId;
    }

    private static CommandRequest FireTimer(Guid instanceId, Guid jobId) =>
        new(Tenant, InstanceTarget.Instance(instanceId), new FireTimer(jobId));

    [Fact]
    public async Task Start_and_complete_run_a_process_to_its_end()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var task = Assert.Single(await h.TasksAsync(id));
        Assert.Equal("ali", task.Assignee);
        Assert.Equal(1, await h.VersionAsync(id));

        var result = await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, new() { ["approved"] = true }, "ali", ct: Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Applied), result);
        Assert.Null(await h.VersionAsync(id));
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
        Assert.Empty(await h.TasksAsync(id));
    }

    [Fact]
    public async Task Start_of_unknown_key_reports_DefinitionNotFound()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var error = await Assert.ThrowsAsync<EngineException>(() => h.Engine.StartAsync(Tenant, "nope", ct: Ct));

        Assert.Equal(EngineErrorCode.DefinitionNotFound, error.Code);
    }

    [Fact]
    public async Task Completing_a_task_twice_reports_TaskNotFound()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        var t1 = Assert.Single(await h.TasksAsync(id));
        await h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", ct: Ct);

        var error = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", ct: Ct));

        Assert.Equal(ExecutionErrorCode.TaskNotFound, error.Code);
        Assert.Equal(2, await h.VersionAsync(id));
        Assert.Equal(["t2"], (await h.TasksAsync(id)).Select(task => task.ElementId));
    }

    [Fact]
    public async Task Command_for_an_instance_whose_row_is_gone()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var task = Assert.Single(await h.TasksAsync(id));
        await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "ali", ct: Ct);

        // a) The task went with the instance.
        var taskError = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "ali", ct: Ct));
        Assert.Equal(ExecutionErrorCode.TaskNotFound, taskError.Code);

        // b) The instance has ended.
        var endedError = await Assert.ThrowsAsync<ExecutionException>(
            () => ExecuteAsync(h, SetVariables(id, new() { ["a"] = 1 })));
        Assert.Equal(ExecutionErrorCode.InstanceNotActive, endedError.Code);

        // c) The instance never was.
        var unknownError = await Assert.ThrowsAsync<EngineException>(
            () => ExecuteAsync(h, SetVariables(Guid.NewGuid(), new() { ["a"] = 1 })));
        Assert.Equal(EngineErrorCode.InstanceNotFound, unknownError.Code);

        // d) A late timer is no error, and its job is consumed all the same.
        var jobId = await InsertStrayTimerJobAsync(h, id);
        Assert.Equal(new ProcessedCommand(id, CommandOutcome.Unchanged), await ExecuteAsync(h, FireTimer(id, jobId)));
        Assert.Empty(await h.JobsAsync(id));
    }

    [Fact]
    public async Task Incident_command_for_an_ended_instance_reports_IncidentNotFound()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var error = await Assert.ThrowsAsync<ExecutionException>(() => ExecuteAsync(
            h, new CommandRequest(Tenant, InstanceTarget.Incident(Guid.NewGuid()), new RetryIncident(Guid.NewGuid()))));

        Assert.Equal(ExecutionErrorCode.IncidentNotFound, error.Code);
    }

    // M1: the job a command consumes comes from the command itself, so no caller can forget it.
    [Fact]
    public async Task A_job_command_consumes_its_job_without_being_told_and_a_lease_needs_a_job()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        var jobId = await InsertStrayTimerJobAsync(h, id);

        var fired = await ExecuteAsync(h, new(Tenant, InstanceTarget.Instance(id), new FireTimer(jobId)));

        Assert.Equal(new ProcessedCommand(id, CommandOutcome.Unchanged), fired);
        Assert.Empty(await h.JobsAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => ExecuteAsync(
            h,
            SetVariables(id, new() { ["a"] = 1 }) with { ConsumedJobLease = new JobLease("w", RuntimeHarness.StartTime) }));
    }

    [Fact]
    public async Task Stale_job_command_deletes_the_job_row()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        var jobId = await InsertStrayTimerJobAsync(h, id);
        var commitsBefore = h.Store.CommitCalls;

        Assert.Equal(new ProcessedCommand(id, CommandOutcome.Unchanged), await ExecuteAsync(h, FireTimer(id, jobId)));

        Assert.Empty(await h.JobsAsync(id));
        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Equal(commitsBefore, h.Store.CommitCalls);
    }

    [Fact]
    public async Task Instance_keeps_running_on_the_version_it_started_on()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var old = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var v2 = await h.DeployAsync(Processes.UserTask
            .Replace("id=\"t\"", "id=\"t2\"", StringComparison.Ordinal)
            .Replace("targetRef=\"t\"", "targetRef=\"t2\"", StringComparison.Ordinal)
            .Replace("sourceRef=\"t\"", "sourceRef=\"t2\"", StringComparison.Ordinal));
        Assert.Equal(2, v2.Version);

        Assert.Equal(new CommandResult(old, CommandStatus.Applied), await h.CompleteTaskAsync(old, "t"));
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(old))!.Status);

        var fresh = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        Assert.Equal("t2", Assert.Single(await h.TasksAsync(fresh)).ElementId);
        Assert.Equal(v2.Id, (await h.FindAsync(fresh))!.DefinitionId);
    }

    [Fact]
    public async Task Conflict_reexecutes_on_fresh_state_and_discards_the_first_run()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.TwoBranches);
        var id = await h.StartAsync();
        var commitsBefore = h.Store.CommitCalls;
        Guid? firstRunTask = null;
        h.Store.BeforeCommit = async commit =>
        {
            h.Store.BeforeCommit = null;
            firstRunTask = commit.Effects.OfType<UserTaskCreated>().Single().TaskId;
            await h.CompleteTaskAsync(id, "b");                         // in between: v1 → v2
            return null;
        };

        var result = await h.CompleteTaskAsync(id, "a");

        Assert.Equal(CommandStatus.Applied, result.Status);
        Assert.Equal(3, await h.VersionAsync(id));
        var tasks = await h.TasksAsync(id);
        Assert.Equal(["a2", "b2"], tasks.Select(t => t.ElementId));
        Assert.DoesNotContain(tasks, t => t.Id == firstRunTask);       // the first run's id was never written
        Assert.Equal(3, h.Store.CommitCalls - commitsBefore);
    }

    // Task 6 M4: the retry after a conflict runs the same command, variables included, on the fresh state; the first
    // run's copy of them is thrown away with it.
    [Fact]
    public async Task A_conflict_retry_keeps_the_commands_variables()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.TwoBranches);
        var id = await h.StartAsync();
        var commitsBefore = h.Store.CommitCalls;
        h.Store.BeforeCommit = async _ =>
        {
            h.Store.BeforeCommit = null;
            await h.CompleteTaskAsync(id, "b", JsonNode.Parse("""{"fromB":true}""")!.AsObject());
            return null;
        };
        var variables = JsonNode.Parse("""{"amount":1.10,"nested":{"list":[1,2]}}""")!.AsObject();

        Assert.Equal(CommandStatus.Applied, (await h.CompleteTaskAsync(id, "a", variables)).Status);

        Assert.Equal(3, h.Store.CommitCalls - commitsBefore);
        var state = (await h.StateAsync(id))!;
        Assert.Equal(("1.10", "[1,2]", true), (
            state.Variables["amount"]!.ToJsonString(),
            state.Variables["nested"]!["list"]!.ToJsonString(),
            state.Variables["fromB"]!.GetValue<bool>()));
        Assert.Equal("""{"amount":1.10,"nested":{"list":[1,2]}}""", variables.ToJsonString());
        var changes = (await h.HistoryAsync(id)).Where(e => e.Kind == "VariablesChanged").ToList();
        Assert.Equal([2L, 3L], changes.Select(e => e.InstanceVersion));
        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Gives_up_after_MaxConflictRetries()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var commitsBefore = h.Store.CommitCalls;
        h.Store.BeforeCommit = _ => Task.FromResult<CommitOutcome?>(CommitOutcome.Conflict);

        var error = await Assert.ThrowsAsync<EngineException>(() => h.CompleteTaskAsync(id, "t"));

        Assert.Equal(EngineErrorCode.TooManyConflicts, error.Code);
        Assert.Equal(11, h.Store.CommitCalls - commitsBefore);
        Assert.Equal(1, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Conflict_backoff_waits_and_retries_in_real_time()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, realTime: true);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var commitsBefore = h.Store.CommitCalls;
        var conflicts = 0;
        h.Store.BeforeCommit = _ => Task.FromResult<CommitOutcome?>(conflicts++ < 3 ? CommitOutcome.Conflict : null);

        Assert.Equal(CommandStatus.Applied, (await h.CompleteTaskAsync(id, "t")).Status);

        Assert.Equal(4, h.Store.CommitCalls - commitsBefore);
    }

    [Fact]
    public async Task A_failed_commit_is_never_resubmitted()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var seen = new List<InstanceCommit>();
        h.Store.BeforeCommit = commit =>
        {
            seen.Add(commit);
            return seen.Count == 1 ? throw new NpgsqlException("connection lost during COMMIT") : Task.FromResult<CommitOutcome?>(null);
        };

        await Assert.ThrowsAsync<NpgsqlException>(() => h.CompleteTaskAsync(id, "t"));
        Assert.Single(seen);
        Assert.Equal(1, await h.VersionAsync(id));

        // The caller's retry loads and runs again: a commit of its own, never the first one.
        Assert.Equal(CommandStatus.Applied, (await h.CompleteTaskAsync(id, "t")).Status);
        Assert.Equal(2, seen.Count);
        Assert.NotSame(seen[0], seen[1]);
    }

    [Fact]
    public async Task Now_is_read_before_the_run()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.StraightThrough);
        h.Time.AutoAdvanceAmount = TimeSpan.FromSeconds(1);

        var id = await h.StartAsync();

        var view = (await h.FindAsync(id))!;
        Assert.True(view.StartedAt < view.EndedAt, $"{view.StartedAt:O} is not before {view.EndedAt:O}");
    }

    [Fact]
    public async Task A_second_start_of_the_same_instance_is_InstanceAlreadyStarted()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        var definition = await h.DeployAsync(Processes.UserTask);
        var start = new StartInstance(Guid.NewGuid(), null, new() { ["initiator"] = "ali" });
        await h.Commands.StartAsync(definition, start, ct: Ct);

        var error = await Assert.ThrowsAsync<ExecutionException>(() => h.Commands.StartAsync(definition, start, ct: Ct));

        Assert.Equal(ExecutionErrorCode.InstanceAlreadyStarted, error.Code);
        Assert.Null(error.InnerException);
        Assert.Equal(1, await h.VersionAsync(start.InstanceId));
    }

    [Fact]
    public async Task State_of_another_schema_version_is_refused_and_left_untouched()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        await h.ScalarAsync<int>("UPDATE process_instance SET state = jsonb_set(state, '{schemaVersion}', '2')");

        await Assert.ThrowsAnyAsync<JsonException>(() => h.CompleteTaskAsync(id, "t"));

        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Equal("2", await h.ScalarAsync<string>("SELECT state->>'schemaVersion' FROM process_instance"));
        Assert.Single(await h.TasksAsync(id));
    }

    [Fact]
    public async Task Variable_with_nul_character_is_InvalidVariables_and_stores_nothing()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var task = Assert.Single(await h.TasksAsync(id));
        JsonObject Bad() => JsonNode.Parse("""{"a":"x\u0000y"}""")!.AsObject();

        var completeError = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, task.Id, Bad(), "ali", ct: Ct));
        var startError = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.StartAsync(Tenant, "p", Bad(), ct: Ct));

        Assert.Equal((ExecutionErrorCode.InvalidVariables, ExecutionErrorCode.InvalidVariables), (completeError.Code, startError.Code));
        Assert.Contains("$.a", completeError.Message, StringComparison.Ordinal);
        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Single(await h.TasksAsync(id));
        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
    }

    [Theory]
    [InlineData("""{"a":"\ud800"}""", "$.a")]
    [InlineData("""{"a":{"b":["ok","x\udc00y"]}}""", "$.a.b[1]")]
    [InlineData("""{"\ud800":1}""", "$")]
    [InlineData("""{"a\u0000b":1}""", "$")]
    [InlineData("""{"a":{"a":1,"a":2}}""", "$.a")]
    public async Task Variable_with_unpaired_surrogate_is_InvalidVariables(string json, string path)
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });

        var error = await Assert.ThrowsAsync<ExecutionException>(
            () => ExecuteAsync(h, SetVariables(id, JsonNode.Parse(json)!.AsObject())));

        Assert.Equal(ExecutionErrorCode.InvalidVariables, error.Code);
        Assert.Contains($"'{path}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Business_key_or_completed_by_with_nul_is_InvalidInput()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var task = Assert.Single(await h.TasksAsync(id));

        var startError = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.StartAsync(Tenant, "p", new() { ["initiator"] = "ali" }, businessKey: "a\0b", ct: Ct));
        var completeError = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "a\0b", ct: Ct));
        var cancelError = await Assert.ThrowsAsync<EngineException>(
            () => ExecuteAsync(h, new(Tenant, InstanceTarget.Instance(id), new CancelInstance("a\ud800b"))));

        Assert.All([startError, completeError, cancelError], error => Assert.Equal(EngineErrorCode.InvalidInput, error.Code));
        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
    }

    // Review M9: a tenant PostgreSQL cannot store is refused up front, not by a database error.
    [Theory]
    [InlineData(0x0000)]
    [InlineData(0xD800)]
    public async Task Unstorable_tenant_is_InvalidInput(int unstorableChar)
    {
        // Built here: theory data would replace a lone surrogate on its way to the test.
        var tenant = $"t{(char)unstorableChar}";
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.StraightThrough);

        var errors = new[]
        {
            await Assert.ThrowsAsync<EngineException>(() => h.Engine.StartAsync(tenant, "p", ct: Ct)),
            await Assert.ThrowsAsync<EngineException>(() => h.Engine.CancelAsync(tenant, Guid.NewGuid(), "x", ct: Ct)),
            await Assert.ThrowsAsync<EngineException>(() => h.Engine.DeployAsync(tenant, Processes.StraightThrough, Ct)),
        };

        Assert.All(errors, error => Assert.Equal(EngineErrorCode.InvalidInput, error.Code));
    }

    // No process can have such a key (process ids are xsd:ID), so none is looked up.
    [Theory]
    [InlineData(0x0000)]
    [InlineData(0xD800)]
    public async Task Unstorable_definition_key_is_DefinitionNotFound(int unstorableChar)
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var error = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.StartAsync(Tenant, $"p{(char)unstorableChar}", ct: Ct));

        Assert.Equal(EngineErrorCode.DefinitionNotFound, error.Code);
    }

    [Fact]
    public async Task Empty_tenant_is_InvalidInput()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        var definition = await h.DeployAsync(Processes.StraightThrough);

        var errors = new[]
        {
            await Assert.ThrowsAsync<EngineException>(() => h.Engine.StartAsync("", "p", ct: Ct)),
            await Assert.ThrowsAsync<EngineException>(() => ExecuteAsync(h, SetVariables(Guid.NewGuid(), []) with { TenantId = "" })),
            Assert.Throws<EngineException>(() => h.Commands.PrepareStart(
                definition with { TenantId = "" }, new StartInstance(Guid.NewGuid(), null, null))),
        };

        Assert.All(errors, error => Assert.Equal(EngineErrorCode.InvalidInput, error.Code));
    }
}
