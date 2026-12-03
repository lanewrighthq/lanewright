using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Npgsql;

namespace Engine.Integration.Tests.Persistence;

public class InstanceStoreTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string T = "t1";

    private static readonly Guid DefId = new("0198c000-0000-7000-8000-000000000001");

    private PostgresInstanceStore? _store;

    private PostgresInstanceStore Store => _store ??= new PostgresInstanceStore(Db);

    private Task<CommitOutcome> CommitAsync(CoreRun run, long expectedVersion, ExecutionResult result, string tenant = T) =>
        Store.CommitAsync(run.Commit(tenant, DefId, expectedVersion, result), Ct);

    private Task<StoredInstance?> LoadAsync(Guid id, string tenant = T) =>
        Store.LoadAsync(tenant, InstanceTarget.Instance(id), Ct);

    private Task<InstanceView?> FindAsync(Guid id, string tenant = T) => Store.FindAsync(tenant, id, Ct);

    private Task<long> CountAsync(string table) => ScalarAsync<long>($"SELECT count(*) FROM {table}");

    private static InstanceState Read(StoredInstance stored) => InstanceStateSerializer.Deserialize(stored.StateJson);

    // Completes the task the instance waits on at the element.
    private static ExecutionResult Complete(CoreRun run, InstanceState state, string elementId = "t")
    {
        var token = Assert.Single(state.Tokens, token => token.ElementId == elementId);
        return run.Execute(state, new CompleteUserTask(token.WaitRefId!.Value, null, "user"));
    }

    private static void AssertSameState(InstanceState expected, StoredInstance stored) => Assert.True(JsonNode.DeepEquals(
        JsonNode.Parse(InstanceStateSerializer.Serialize(expected)),
        JsonNode.Parse(InstanceStateSerializer.Serialize(Read(stored)))));

    [Fact]
    public async Task New_active_instance_is_inserted_with_version_1()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var result = run.Start(id, new() { ["initiator"] = "ali" }, businessKey: "bk-1");

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 0, result));

        var stored = await LoadAsync(id);
        Assert.Equal((id, DefId, 1L), (stored!.InstanceId, stored.DefinitionId, stored.Version));
        AssertSameState(result.State, stored);
        Assert.Equal("bk-1", await ScalarAsync<string>("SELECT business_key FROM process_instance"));
        Assert.Equal(run.Time.GetUtcNow(), await ScalarAsync<DateTimeOffset>("SELECT started_at FROM process_instance"));
        Assert.Equal(0, await CountAsync("instance_summary"));
    }

    [Fact]
    public async Task Update_with_matching_version_increments_it()
    {
        var run = CoreRun.Parse(Processes.TwoTasks);
        var id = Guid.NewGuid();
        var started = run.Start(id);
        await CommitAsync(run, 0, started);
        var completed = Complete(run, started.State, "t1");

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 1, completed));

        var stored = await LoadAsync(id);
        Assert.Equal(2, stored!.Version);
        AssertSameState(completed.State, stored);
    }

    [Fact]
    public async Task Update_with_stale_version_is_a_conflict_and_changes_nothing()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var started = run.Start(id, new() { ["initiator"] = "ali" });
        await CommitAsync(run, 0, started);
        var one = run.Execute(started.State, new SetVariables(new() { ["a"] = 1 }));
        var two = run.Execute(started.State, new SetVariables(new() { ["a"] = 2 }));

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 1, one));
        Assert.Equal(CommitOutcome.Conflict, await CommitAsync(run, 1, two));

        var stored = await LoadAsync(id);
        Assert.Equal(2, stored!.Version);
        Assert.Equal(1, Read(stored).Variables["a"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(0, 8)]
    [InlineData(4, 4)]
    public async Task Concurrent_commits_of_one_version_let_exactly_one_through(int updating, int ending)
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var started = run.Start(id, new() { ["initiator"] = "ali" });
        await CommitAsync(run, 0, started);
        // All from version 1: some leave the instance active, the others end it.
        var commits = Enumerable.Range(0, updating)
            .Select(i => run.Execute(started.State, new SetVariables(new() { ["a"] = i })))
            .Concat(Enumerable.Range(0, ending).Select(_ => Complete(run, started.State)))
            .Select(result => run.Commit(T, DefId, 1, result))
            .ToList();

        var outcomes = await Task.WhenAll(commits.Select(commit => Task.Run(() => Store.CommitAsync(commit, Ct), Ct)));

        Assert.Single(outcomes, outcome => outcome == CommitOutcome.Committed);
        Assert.Equal(commits.Count - 1, outcomes.Count(outcome => outcome == CommitOutcome.Conflict));
        // The instance is in one of the two tables, never both and never neither.
        Assert.Equal(1, await CountAsync("process_instance") + await CountAsync("instance_summary"));
    }

    [Fact]
    public async Task Ending_moves_the_row_to_the_summary()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var startedAt = run.Time.GetUtcNow();
        var started = run.Start(id, new() { ["initiator"] = "ali" }, businessKey: "bk-1");
        await CommitAsync(run, 0, started);
        run.Time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 1, Complete(run, started.State)));

        Assert.Equal(0, await CountAsync("process_instance"));
        Assert.Equal(
            new InstanceView(id, DefId, "bk-1", InstanceStatus.Completed, startedAt, startedAt.AddHours(1)),
            await FindAsync(id));
        Assert.Null(await LoadAsync(id));
    }

    [Fact]
    public async Task Ending_with_stale_version_is_a_conflict_and_writes_no_summary()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var started = run.Start(Guid.NewGuid(), new() { ["initiator"] = "ali" });
        await CommitAsync(run, 0, started);

        Assert.Equal(CommitOutcome.Conflict, await CommitAsync(run, 7, Complete(run, started.State)));

        Assert.Equal(1, await CountAsync("process_instance"));
        Assert.Equal(0, await CountAsync("instance_summary"));
    }

    [Fact]
    public async Task Instance_that_ends_in_its_first_command_goes_straight_to_the_summary()
    {
        var run = CoreRun.Parse(Processes.StraightThrough);
        var id = Guid.NewGuid();
        var now = run.Time.GetUtcNow();

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 0, run.Start(id, businessKey: "bk-2")));

        Assert.Equal(0, await CountAsync("process_instance"));
        Assert.Equal(new InstanceView(id, DefId, "bk-2", InstanceStatus.Completed, now, now), await FindAsync(id));
    }

    [Fact]
    public async Task A_cancelled_instance_keeps_its_final_status()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var started = run.Start(id, new() { ["initiator"] = "ali" });
        await CommitAsync(run, 0, started);

        await CommitAsync(run, 1, run.Execute(started.State, new CancelInstance("no longer needed")));

        Assert.Equal(InstanceStatus.Cancelled, (await FindAsync(id))!.Status);
        Assert.Equal("Cancelled", await ScalarAsync<string>("SELECT status FROM instance_summary"));
    }

    [Fact]
    public async Task FindAsync_returns_an_active_instance_without_EndedAt()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        await CommitAsync(run, 0, run.Start(id, new() { ["initiator"] = "ali" }));

        Assert.Equal(
            new InstanceView(id, DefId, null, InstanceStatus.Active, run.Time.GetUtcNow(), null),
            await FindAsync(id));
        Assert.Null(await FindAsync(Guid.NewGuid()));
        Assert.Null(await LoadAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Stores_are_tenant_scoped()
    {
        var active = CoreRun.Parse(Processes.UserTask);
        var activeId = Guid.NewGuid();
        await CommitAsync(active, 0, active.Start(activeId, new() { ["initiator"] = "ali" }));
        var ended = CoreRun.Parse(Processes.StraightThrough);
        var endedId = Guid.NewGuid();
        await CommitAsync(ended, 0, ended.Start(endedId));

        Assert.Null(await LoadAsync(activeId, "t2"));
        Assert.Null(await FindAsync(activeId, "t2"));
        Assert.Null(await FindAsync(endedId, "t2"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_tenant_cannot_commit_over_an_instance(bool ending)
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var started = run.Start(id, new() { ["initiator"] = "ali" });
        await CommitAsync(run, 0, started);
        var result = ending
            ? Complete(run, started.State)
            : run.Execute(started.State, new SetVariables(new() { ["a"] = 1 }));

        Assert.Equal(CommitOutcome.Conflict, await CommitAsync(run, 1, result, tenant: "t2"));

        Assert.Equal(1, (await LoadAsync(id))!.Version);
        Assert.Equal(0, await CountAsync("instance_summary"));
    }

    [Theory]
    [InlineData("user_task")]
    [InlineData("incident")]
    public async Task Load_by_a_row_of_the_instance_joins_within_the_tenant(string table)
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        // The same instance id under two tenants, so that a join that forgot the tenant would find two rows.
        await CommitAsync(run, 0, run.Start(id, new() { ["initiator"] = "ali" }));
        await CommitAsync(run, 0, run.Start(id, new() { ["initiator"] = "veli" }), tenant: "t2");
        var rowId = Guid.NewGuid();
        await InsertRowAsync(table, rowId, id);
        // A row of t1 that names an instance only t2 has: nothing of t2's may come back.
        var foreignId = Guid.NewGuid();
        await CommitAsync(run, 0, run.Start(foreignId, new() { ["initiator"] = "veli" }), tenant: "t2");
        var strayRowId = Guid.NewGuid();
        await InsertRowAsync(table, strayRowId, foreignId);
        InstanceTarget Target(Guid target) =>
            table == "user_task" ? InstanceTarget.UserTask(target) : InstanceTarget.Incident(target);

        var stored = await Store.LoadAsync(T, Target(rowId), Ct);

        Assert.Equal((id, DefId, 1L), (stored!.InstanceId, stored.DefinitionId, stored.Version));
        Assert.Equal("ali", Read(stored).Variables["initiator"]!.GetValue<string>());
        Assert.Null(await Store.LoadAsync("t2", Target(rowId), Ct));
        Assert.Null(await Store.LoadAsync(T, Target(strayRowId), Ct));
        Assert.Null(await Store.LoadAsync(T, Target(Guid.NewGuid()), Ct));
        // An instance id is not a task id or an incident id.
        Assert.Null(await Store.LoadAsync(T, Target(id), Ct));
    }

    // A task or incident row of t1, made here so that it can name any instance, also one of another tenant.
    private async Task InsertRowAsync(string table, Guid rowId, Guid instanceId)
    {
        var columns = table == "user_task"
            ? "(tenant_id, id, instance_id, element_id, candidate_groups, created_at) VALUES ('t1', @rowId, @instanceId, 't', '{}', @at)"
            : "(tenant_id, id, instance_id, element_id, code, message, created_at) VALUES ('t1', @rowId, @instanceId, 't', 'c', 'm', @at)";
        await ScalarAsync<int>($"INSERT INTO {table} {columns}", new { rowId, instanceId, at = DateTimeOffset.UnixEpoch });
    }

    [Fact]
    public async Task Second_insert_of_the_same_instance_is_a_conflict()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        await CommitAsync(run, 0, run.Start(id, new() { ["initiator"] = "ali" }));
        var outbox = await CountAsync("outbox");

        // A second start of the id, from a run of its own (P10): the instance is not at version 0 any more, the same
        // answer as for any stale version, and nothing is written.
        Assert.Equal(CommitOutcome.Conflict, await CommitAsync(run, 0, run.Start(id, new() { ["initiator"] = "veli" })));

        Assert.Equal(1, (await LoadAsync(id))!.Version);
        Assert.Equal(1, await CountAsync("user_task"));
        Assert.Equal(outbox, await CountAsync("outbox"));
    }

    [Fact]
    public async Task Variables_survive_jsonb()
    {
        var run = CoreRun.Parse(Processes.UserTask);
        var id = Guid.NewGuid();
        var vars = JsonNode.Parse(
            """{"initiator":"ali","amount":1.10,"big":20000.50,"s":"ü\"\\","n":null,"nested":{"z":1,"a":[1,2]}}""")!.AsObject();
        await CommitAsync(run, 0, run.Start(id, vars));

        var variables = Read((await LoadAsync(id))!).Variables;

        Assert.Equal("1.10", variables["amount"]!.ToJsonString());
        Assert.Equal("20000.50", variables["big"]!.ToJsonString());
        Assert.Equal("ü\"\\", variables["s"]!.GetValue<string>());
        Assert.True(variables.ContainsKey("n"));
        Assert.Null(variables["n"]);
        Assert.Equal("[1,2]", variables["nested"]!["a"]!.ToJsonString());
        Assert.Equal(1, variables["nested"]!["z"]!.GetValue<int>());
    }

    // jsonb reorders the members of every object; the state must read back whatever their order.
    [Fact]
    public async Task Boundary_cycles_and_join_arrivals_survive_jsonb()
    {
        var run = CoreRun.Parse(Processes.Parallel(2) + """
            <boundaryEvent id="remind" attachedToRef="a2" cancelActivity="false">
              <timerEventDefinition><timeCycle>R3/P1M1DT1H</timeCycle></timerEventDefinition>
            </boundaryEvent>
            <sequenceFlow id="fr" sourceRef="remind" targetRef="er"/><endEvent id="er"/>
            """);
        var id = Guid.NewGuid();
        var started = run.Start(id);
        await CommitAsync(run, 0, started);
        var waiting = Complete(run, started.State, "a1");
        Assert.NotEmpty(waiting.State.JoinArrivals);
        Assert.Contains(waiting.State.Tokens, token => token.Boundaries is [{ Cycle: not null }]);

        await CommitAsync(run, 1, waiting);

        var stored = (await LoadAsync(id))!;
        AssertSameState(waiting.State, stored);
        // And the stored state runs on: the join lets the second token through.
        var joined = Complete(run, Read(stored), "a2");
        Assert.Contains(joined.State.Tokens, token => token.ElementId == "after");
    }

    [Fact]
    public async Task An_ended_state_without_its_InstanceEnded_effect_is_refused()
    {
        var run = CoreRun.Parse(Processes.StraightThrough);
        var result = run.Start(Guid.NewGuid());
        var commit = run.Commit(T, DefId, 0, result) with
        {
            Effects = [.. result.Effects.Where(effect => effect is not InstanceEnded)],
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Store.CommitAsync(commit, Ct));

        Assert.Equal(0, await CountAsync("instance_summary"));
    }

    [Fact]
    public async Task Ending_in_a_month_without_partition_still_commits()
    {
        var run = CoreRun.Parse(Processes.StraightThrough);
        run.Time.SetUtcNow(new DateTimeOffset(2031, 5, 10, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(CommitOutcome.Committed, await CommitAsync(run, 0, run.Start(Guid.NewGuid())));

        Assert.Equal(
            "instance_summary_default",
            await ScalarAsync<string>("SELECT tableoid::regclass::text FROM instance_summary"));
    }
}
