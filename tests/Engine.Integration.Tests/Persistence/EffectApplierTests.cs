using System.Text;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Persistence.Outbox;

namespace Engine.Integration.Tests.Persistence;

public class EffectApplierTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string T = "t1";

    private static readonly Guid DefId = new("0198c000-0000-7000-8000-000000000001");

    private static readonly DateTimeOffset T0 = RuntimeHarness.StartTime;

    private PostgresInstanceStore? _store;

    private PostgresInstanceStore Store => _store ??= new PostgresInstanceStore(Db);

    private Task<CommitOutcome> CommitAsync(InstanceCommit commit) => Store.CommitAsync(commit, Ct);

    private Task<CommitOutcome> CommitAsync(CoreRun run, long expectedVersion, ExecutionResult result, string tenant = T) =>
        CommitAsync(run.Commit(tenant, DefId, expectedVersion, result));

    private Task<long> CountAsync(string table, string where = "true") =>
        ScalarAsync<long>($"SELECT count(*) FROM {table} WHERE {where}");

    private static Guid WaitRef(InstanceState state, string elementId) =>
        Assert.Single(state.Tokens, token => token.ElementId == elementId).WaitRefId!.Value;

    private static ExecutionResult Complete(CoreRun run, InstanceState state, string elementId = "t") =>
        run.Execute(state, new CompleteUserTask(WaitRef(state, elementId), null, "user"));

    private static JsonObject Initiator() => new() { ["initiator"] = "ali" };

    private async Task<IReadOnlyList<HistoryEntry>> OutboxHistoryAsync(long outboxId)
    {
        var payload = await ScalarAsync<string>("SELECT payload::text FROM outbox WHERE id = @outboxId", new { outboxId });
        return HistoryPayload.Read(Encoding.UTF8.GetBytes(payload));
    }

    [Fact]
    public async Task User_task_effects_create_and_delete_the_row()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var started = run.Start(id, Initiator());

        await CommitAsync(run, 0, started);

        var task = Assert.Single(await QueryAsync<TaskRow>(
            """
            SELECT id AS Id, instance_id AS InstanceId, element_id AS ElementId, assignee AS Assignee,
                   array_to_string(candidate_groups, ',') AS CandidateGroups, form_key AS FormKey, due_at AS DueAt, created_at AS CreatedAt
            FROM user_task WHERE tenant_id = 't1'
            """));
        Assert.Equal(WaitRef(started.State, "t"), task.Id);
        Assert.Equal((id, "t", "ali", "leave-form"), (task.InstanceId, task.ElementId, task.Assignee, task.FormKey));
        Assert.Equal("hr,it", task.CandidateGroups);
        Assert.Null(task.DueAt);
        Assert.Equal(T0, task.CreatedAt);

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 1, Complete(run, started.State)));

        Assert.Equal(0, await CountAsync("user_task"));
    }

    [Fact]
    public async Task Jobs_become_job_rows()
    {
        var service = CoreRun.Parse(Processes.ServiceThenTask());
        var serviceId = Guid.NewGuid();
        var serviceStart = service.Start(serviceId);
        var timer = CoreRun.Parse(Processes.Timer);
        var timerId = Guid.NewGuid();
        var timerStart = timer.Start(timerId);

        await CommitAsync(service, 0, serviceStart);
        await CommitAsync(timer, 0, timerStart);

        var jobs = (await QueryAsync<JobRow>(
            """
            SELECT id AS Id, kind AS Kind, instance_id AS InstanceId, definition_id AS DefinitionId,
                   element_id AS ElementId, handler_type AS HandlerType, due_at AS DueAt, retries AS Retries,
                   attempts AS Attempts, locked_by AS LockedBy, locked_until AS LockedUntil, payload::text AS Payload
            FROM job WHERE tenant_id = 't1'
            """)).ToDictionary(job => job.InstanceId);
        Assert.Equal(
            new JobRow(WaitRef(serviceStart.State, "svc"), "Service", serviceId, null, "svc", "send-email", T0, 3, 0, null, null, null),
            jobs[serviceId]);
        Assert.Equal(
            new JobRow(WaitRef(timerStart.State, "wait"), "Timer", timerId, null, "wait", null, T0.AddMinutes(5), 0, 0, null, null, null),
            jobs[timerId]);
    }

    [Fact]
    public async Task Effects_are_applied_in_list_order()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var started = run.Start(Guid.NewGuid(), Initiator());
        await CommitAsync(run, 0, started);
        var (j, k) = (Guid.NewGuid(), Guid.NewGuid());
        var result = run.Execute(started.State, new SetVariables(new() { ["a"] = 1 }));
        var commit = run.Commit(T, DefId, 1, result) with
        {
            Effects =
            [
                new JobScheduled(j, JobKind.Timer, "t", T0, null, 0),
                new JobCancelled(j),
                new JobScheduled(k, JobKind.Timer, "t", T0, null, 0),
            ],
        };

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(commit));

        Assert.Equal([k], await QueryAsync<Guid>("SELECT id FROM job"));
    }

    [Fact]
    public async Task Timer_due_date_with_offset_is_stored_as_the_same_instant()
    {
        var run = CoreRun.Parse("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="wait"/>
            <intermediateCatchEvent id="wait"><timerEventDefinition><timeDate>2026-12-01T09:00:00+03:00</timeDate></timerEventDefinition></intermediateCatchEvent>
            <sequenceFlow id="f2" sourceRef="wait" targetRef="e"/><endEvent id="e"/>
            """);
        var started = run.Start(Guid.NewGuid());
        Assert.Contains(started.Effects, effect => effect is JobScheduled { DueAt.Offset.Hours: 3 });

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 0, started));

        Assert.Equal(
            new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero),
            await ScalarAsync<DateTimeOffset>("SELECT due_at FROM job"));
    }

    [Fact]
    public async Task Incident_effects_create_and_delete_the_row()
    {
        var run = CoreRun.Parse(Processes.NoMatch);
        var id = Guid.NewGuid();
        var started = run.Start(id, new() { ["amount"] = 5 });

        await CommitAsync(run, 0, started);

        var raised = Assert.Single(started.State.Incidents);
        var incident = Assert.Single(await QueryAsync<IncidentRow>(
            """
            SELECT id AS Id, instance_id AS InstanceId, element_id AS ElementId, job_id AS JobId, code AS Code,
                   message AS Message, created_at AS CreatedAt
            FROM incident WHERE tenant_id = 't1'
            """));
        Assert.Equal(new IncidentRow(raised.Id, id, "x", null, "NoMatchingCondition", raised.Message, T0), incident);

        var changed = run.Execute(started.State, new SetVariables(new() { ["amount"] = 2000 }));
        await CommitAsync(run, 1, changed);
        Assert.Equal(1, await CountAsync("incident"));
        var retried = run.Execute(changed.State, new RetryIncident(raised.Id));

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 2, retried));

        Assert.Equal(0, await CountAsync("incident"));
        Assert.Equal(["high"], await QueryAsync<string>("SELECT element_id FROM user_task"));
    }

    [Fact]
    public async Task History_goes_to_one_outbox_row_per_command()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var started = run.Start(id, Initiator());

        await CommitAsync(run, 0, started);

        var row = Assert.Single(await QueryAsync<OutboxRow>(
            "SELECT id AS Id, tenant_id AS TenantId, kind AS Kind, created_at AS CreatedAt FROM outbox"));
        Assert.Equal(("t1", "history", T0), (row.TenantId, row.Kind, row.CreatedAt));
        var entries = await OutboxHistoryAsync(row.Id);
        Assert.All(entries, entry => Assert.Equal((id, 1L), (entry.InstanceId, entry.InstanceVersion)));
        Assert.Equal([0, 1, 2, 3, 4], entries.Select(entry => entry.Ordinal));
        Assert.Equal(
            ["InstanceStarted", "ElementActivated", "ElementCompleted", "ElementActivated", "UserTaskCreated"],
            entries.Select(entry => entry.Kind));

        run.Time.Advance(TimeSpan.FromMinutes(1));
        await CommitAsync(run, 1, run.Execute(started.State, new SetVariables(new() { ["a"] = 1 })));

        var second = await QueryAsync<long>("SELECT id FROM outbox WHERE id <> @first", new { first = row.Id });
        Assert.All(await OutboxHistoryAsync(Assert.Single(second)), entry => Assert.Equal(2L, entry.InstanceVersion));
    }

    [Fact]
    public async Task A_command_without_history_writes_no_outbox_row()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var started = run.Start(Guid.NewGuid(), Initiator());
        await CommitAsync(run, 0, started);
        var commit = run.Commit(T, DefId, 1, run.Execute(started.State, new SetVariables(new() { ["a"] = 1 }))) with
        {
            Effects = [new JobScheduled(Guid.NewGuid(), JobKind.Timer, "t", T0, null, 0)],
        };

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(commit));

        Assert.Equal(1, await CountAsync("outbox"));
        Assert.Equal(1, await CountAsync("job"));
    }

    [Fact]
    public async Task Conflict_rolls_back_every_effect()
    {
        var run = CoreRun.Parse(Processes.TwoTasks);
        var started = run.Start(Guid.NewGuid());
        await CommitAsync(run, 0, started);
        var tasks = await QueryAsync<Guid>("SELECT id FROM user_task");

        Assert.Equal(CommitOutcome.Conflict, await CommitAsync(run, 9, Complete(run, started.State, "t1")));

        Assert.Equal(tasks, await QueryAsync<Guid>("SELECT id FROM user_task"));
        Assert.Equal([WaitRef(started.State, "t1")], tasks);
        Assert.Equal(1, await CountAsync("outbox"));
    }

    [Fact]
    public async Task Consumed_job_is_deleted_with_the_commit_and_kept_on_conflict()
    {
        var run = CoreRun.Parse(Processes.ServiceThenTask());
        var started = run.Start(Guid.NewGuid());
        await CommitAsync(run, 0, started);
        var jobId = WaitRef(started.State, "svc");
        var completed = run.Execute(started.State, new CompleteJob(jobId, null));
        var commit = run.Commit(T, DefId, 1, completed) with { ConsumedJobId = jobId };

        Assert.Equal(CommitOutcome.Conflict, await CommitAsync(commit with { ExpectedVersion = 9 }));
        Assert.Equal([jobId], await QueryAsync<Guid>("SELECT id FROM job"));

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(commit));

        Assert.Equal(0, await CountAsync("job"));
        Assert.Equal(["after"], await QueryAsync<string>("SELECT element_id FROM user_task"));
    }

    [Fact]
    public async Task A_leased_consumed_job_is_deleted_only_under_its_lease()
    {
        var run = CoreRun.Parse(Processes.ServiceThenTask());
        var started = run.Start(Guid.NewGuid());
        await CommitAsync(run, 0, started);
        var jobId = WaitRef(started.State, "svc");
        var leasedUntil = T0.AddMinutes(1);
        await ScalarAsync<int>(
            "UPDATE job SET locked_by = 'b', locked_until = @leasedUntil RETURNING 1", new { leasedUntil });
        var commit = run.Commit(T, DefId, 1, run.Execute(started.State, new CompleteJob(jobId, null))) with
        {
            ConsumedJobId = jobId,
        };
        var outboxBefore = await CountAsync("outbox");

        // Another worker's lease, or a lease that has been renewed since: nothing is written.
        Assert.Equal(CommitOutcome.JobGone, await CommitAsync(commit with { ConsumedJobLease = new JobLease("a", leasedUntil) }));
        Assert.Equal(CommitOutcome.JobGone, await CommitAsync(commit with { ConsumedJobLease = new JobLease("b", T0) }));
        // A stale commit is a conflict first, whatever its lease.
        Assert.Equal(
            CommitOutcome.Conflict,
            await CommitAsync(commit with { ExpectedVersion = 9, ConsumedJobLease = new JobLease("a", leasedUntil) }));
        Assert.Equal([jobId], await QueryAsync<Guid>("SELECT id FROM job"));
        Assert.Equal(outboxBefore, await CountAsync("outbox"));
        Assert.Equal(["svc"], await QueryAsync<string>("SELECT element_id FROM job"));

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(commit with { ConsumedJobLease = new JobLease("b", leasedUntil) }));

        Assert.Equal(0, await CountAsync("job"));
        Assert.Equal(["after"], await QueryAsync<string>("SELECT element_id FROM user_task"));
    }

    [Fact]
    public async Task ConsumeJobAsync_deletes_only_that_tenants_job()
    {
        var jobId = Guid.NewGuid();
        foreach (var tenant in new[] { "t1", "t2" })
        {
            await ScalarAsync<int>(
                """
                INSERT INTO job (tenant_id, id, kind, instance_id, element_id, due_at, retries)
                VALUES (@tenant, @jobId, 'Timer', @instanceId, 'wait', @at, 0)
                """,
                new { tenant, jobId, instanceId = Guid.NewGuid(), at = T0 });
        }

        await Store.ConsumeJobAsync(T, jobId, Ct);

        Assert.Equal(["t2"], await QueryAsync<string>("SELECT tenant_id FROM job"));
        // A job that is already gone is no error.
        await Store.ConsumeJobAsync(T, jobId, Ct);
    }

    [Fact]
    public async Task Idempotency_key_is_stored_with_the_commit()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var a = Guid.NewGuid();
        Assert.Equal(
            CommitOutcome.Committed,
            await CommitAsync(run.Commit(T, DefId, 0, run.Start(a, Initiator())) with { IdempotencyKey = "k1" }));
        Assert.Equal(a, (await Store.FindAppliedKeyAsync(T, "k1", Ct))?.InstanceId);
        Assert.Equal(T0, await ScalarAsync<DateTimeOffset>("SELECT created_at FROM idempotency_key"));
        var outboxBefore = await CountAsync("outbox");

        var b = Guid.NewGuid();
        Assert.Equal(
            CommitOutcome.DuplicateKey,
            await CommitAsync(run.Commit(T, DefId, 0, run.Start(b, Initiator())) with { IdempotencyKey = "k1" }));

        Assert.Equal(0, await CountAsync("process_instance", $"id = '{b}'"));
        Assert.Equal(0, await CountAsync("user_task", $"instance_id = '{b}'"));
        Assert.Equal(outboxBefore, await CountAsync("outbox"));
        Assert.Equal(a, (await Store.FindAppliedKeyAsync(T, "k1", Ct))?.InstanceId);

        var c = Guid.NewGuid();
        Assert.Equal(
            CommitOutcome.Committed,
            await CommitAsync(run.Commit("t2", DefId, 0, run.Start(c, Initiator())) with { IdempotencyKey = "k1" }));
        Assert.Equal(c, (await Store.FindAppliedKeyAsync("t2", "k1", Ct))?.InstanceId);
        Assert.Null((await Store.FindAppliedKeyAsync(T, "k2", Ct))?.InstanceId);
    }

    [Fact]
    public async Task Duplicate_key_on_an_update_writes_nothing()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var started = run.Start(Guid.NewGuid(), Initiator());
        await CommitAsync(run.Commit(T, DefId, 0, started) with { IdempotencyKey = "k1" });

        Assert.Equal(
            CommitOutcome.DuplicateKey,
            await CommitAsync(run.Commit(T, DefId, 1, Complete(run, started.State)) with { IdempotencyKey = "k1" }));

        Assert.Equal(1, await ScalarAsync<long>("SELECT version FROM process_instance"));
        Assert.Equal(1, await CountAsync("user_task"));
        Assert.Equal(0, await CountAsync("instance_summary"));
    }

    [Fact]
    public async Task Concurrent_starts_with_one_key_let_exactly_one_through()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var commits = Enumerable.Range(0, 8)
            .Select(_ => run.Commit(T, DefId, 0, run.Start(Guid.NewGuid(), Initiator())) with { IdempotencyKey = "k1" })
            .ToList();

        var outcomes = await Task.WhenAll(commits.Select(commit => Task.Run(() => CommitAsync(commit), Ct)));

        var winner = Assert.Single(commits.Zip(outcomes), pair => pair.Second == CommitOutcome.Committed).First;
        Assert.All(outcomes, outcome => Assert.Contains(outcome, new[] { CommitOutcome.Committed, CommitOutcome.DuplicateKey }));
        Assert.Equal(winner.InstanceId, (await Store.FindAppliedKeyAsync(T, "k1", Ct))?.InstanceId);
        Assert.Equal((1, 1, 1), (await CountAsync("process_instance"), await CountAsync("user_task"), await CountAsync("outbox")));
    }

    // P7: a commit that is stale is a conflict, whatever else in it would fail.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stale_version_with_a_duplicate_key_is_a_conflict(bool ending)
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var started = run.Start(Guid.NewGuid(), Initiator());
        await CommitAsync(run.Commit(T, DefId, 0, started) with { IdempotencyKey = "k1" });
        var result = ending ? Complete(run, started.State) : run.Execute(started.State, new SetVariables(new() { ["a"] = 1 }));

        Assert.Equal(
            CommitOutcome.Conflict,
            await CommitAsync(run.Commit(T, DefId, 7, result) with { IdempotencyKey = "k1" }));

        Assert.Equal(1, await ScalarAsync<long>("SELECT version FROM process_instance"));
        Assert.Equal(1, await CountAsync("outbox"));
    }

    [Fact]
    public async Task Load_by_task_and_by_incident_find_the_instance()
    {
        var tasks = CoreRun.Parse(Processes.UserTask);
        var taskInstance = Guid.NewGuid();
        var taskStart = tasks.Start(taskInstance, Initiator());
        await CommitAsync(tasks, 0, taskStart);
        await CommitAsync(tasks, 1, tasks.Execute(taskStart.State, new SetVariables(new() { ["a"] = 1 })));
        var incidents = CoreRun.Parse(Processes.NoMatch);
        var incidentInstance = Guid.NewGuid();
        var incidentStart = incidents.Start(incidentInstance, new() { ["amount"] = 5 });
        await CommitAsync(incidents, 0, incidentStart);
        var taskId = WaitRef(taskStart.State, "t");
        var incidentId = Assert.Single(incidentStart.State.Incidents).Id;

        var byTask = await Store.LoadAsync(T, InstanceTarget.UserTask(taskId), Ct);
        var byIncident = await Store.LoadAsync(T, InstanceTarget.Incident(incidentId), Ct);

        Assert.Equal((taskInstance, 2L), (byTask!.InstanceId, byTask.Version));
        Assert.Equal((incidentInstance, 1L), (byIncident!.InstanceId, byIncident.Version));
        Assert.Null(await Store.LoadAsync(T, InstanceTarget.UserTask(Guid.NewGuid()), Ct));
        Assert.Null(await Store.LoadAsync(T, InstanceTarget.Incident(Guid.NewGuid()), Ct));
        Assert.Null(await Store.LoadAsync("t2", InstanceTarget.UserTask(taskId), Ct));
        Assert.Null(await Store.LoadAsync("t2", InstanceTarget.Incident(incidentId), Ct));
    }

    [Fact]
    public async Task Cancel_leaves_no_rows_behind()
    {
        var run = CoreRun.Parse(Processes.BoundaryTask);
        var id = Guid.NewGuid();
        var started = run.Start(id);
        await CommitAsync(run, 0, started);
        Assert.Equal((1, 1), (await CountAsync("user_task"), await CountAsync("job")));

        Assert.Equal(
            CommitOutcome.Committed,
            await CommitAsync(run, 1, run.Execute(started.State, new CancelInstance("no longer needed"))));

        Assert.Equal((0, 0), (await CountAsync("user_task"), await CountAsync("job")));
        Assert.Equal(InstanceStatus.Cancelled, (await Store.FindAsync(T, id, Ct))!.Status);
    }

    [Fact]
    public async Task Unknown_effect_type_is_refused()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var result = run.Start(Guid.NewGuid(), Initiator());
        var commit = run.Commit(T, DefId, 0, result) with { Effects = [.. result.Effects, new Alien()] };

        await Assert.ThrowsAsync<NotSupportedException>(() => CommitAsync(commit));

        foreach (var table in new[] { "process_instance", "user_task", "outbox" })
        {
            Assert.Equal(0, await CountAsync(table));
        }
    }

    [Fact]
    public async Task Fixture_processes_store_every_effect_they_produce()
    {
        // A larger process than the small bodies above: whatever it produces at its start must be storable.
        var run = CoreRun.Parse(Processes.Parallel(3) + """
            <boundaryEvent id="remind" attachedToRef="a2" cancelActivity="false">
              <timerEventDefinition><timeCycle>R3/PT1H</timeCycle></timerEventDefinition>
            </boundaryEvent>
            <sequenceFlow id="fr" sourceRef="remind" targetRef="er"/><endEvent id="er"/>
            """);
        var started = run.Start(Guid.NewGuid());

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 0, started));

        Assert.Equal(started.Effects.OfType<UserTaskCreated>().Count(), await CountAsync("user_task"));
        Assert.Equal(started.Effects.OfType<JobScheduled>().Count(), await CountAsync("job"));
        Assert.Equal((3, 1), (await CountAsync("user_task"), await CountAsync("job")));
    }

    private sealed record Alien : EngineEffect;

    private sealed record TaskRow(
        Guid Id,
        Guid InstanceId,
        string ElementId,
        string? Assignee,
        string CandidateGroups,
        string? FormKey,
        DateTimeOffset? DueAt,
        DateTimeOffset CreatedAt);

    private sealed record JobRow(
        Guid Id,
        string Kind,
        Guid InstanceId,
        Guid? DefinitionId,
        string ElementId,
        string? HandlerType,
        DateTimeOffset DueAt,
        int Retries,
        int Attempts,
        string? LockedBy,
        DateTimeOffset? LockedUntil,
        string? Payload);

    private sealed record IncidentRow(
        Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message, DateTimeOffset CreatedAt);

    private sealed record OutboxRow(long Id, string TenantId, string Kind, DateTimeOffset CreatedAt);
}
