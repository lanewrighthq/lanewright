using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime;

namespace Engine.Integration.Tests.Runtime;

public class ManagementTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(RuntimeHarness H, Guid Id)> StartedAsync(string body, JsonObject? variables = null)
    {
        var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(body);
        return (h, await h.StartAsync(vars: variables));
    }

    private static Task<long> RowsAsync(RuntimeHarness h, string table, Guid id) => h.ScalarAsync<long>(
        $"SELECT count(*) FROM {table} WHERE {(table == "process_instance" ? "id" : "instance_id")} = @id", new { id });

    // A service task whose only attempt fails.
    private async Task<(RuntimeHarness H, Guid Id)> FailedJobAsync()
    {
        var (h, id) = await StartedAsync(Processes.ServiceThenTask(retries: 1));
        h.Handler.Behavior = (_, _) => throw new InvalidOperationException("smtp down");
        await h.RunJobsAsync();
        return (h, id);
    }

    [Fact]
    public async Task Failed_job_incident_can_be_retried()
    {
        var (h, id) = await FailedJobAsync();
        await using var _ = h;
        var incident = Assert.Single(await h.IncidentsAsync(id));
        Assert.Equal("JobFailed", incident.Code);
        h.Handler.Behavior = (_, _) => Task.FromResult<JsonObject?>(null);

        var result = await h.Engine.RetryIncidentAsync(Tenant, incident.Id, ct: Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Applied), result);
        Assert.Empty(await h.IncidentsAsync(id));
        var job = Assert.Single(await h.JobsAsync(id));
        Assert.NotEqual(incident.JobId, job.Id);
        Assert.Equal(1, job.Retries);
        await h.RunJobsAsync();
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(task => task.ElementId));
    }

    [Fact]
    public async Task Retrying_an_incident_twice_reports_IncidentNotFound()
    {
        var (h, id) = await FailedJobAsync();
        await using var _ = h;
        var incident = Assert.Single(await h.IncidentsAsync(id));
        await h.Engine.RetryIncidentAsync(Tenant, incident.Id, ct: Ct);

        var again = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.RetryIncidentAsync(Tenant, incident.Id, ct: Ct));
        var unknown = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.RetryIncidentAsync(Tenant, Guid.NewGuid(), ct: Ct));

        Assert.Equal((ExecutionErrorCode.IncidentNotFound, ExecutionErrorCode.IncidentNotFound), (again.Code, unknown.Code));
    }

    [Fact]
    public async Task Gateway_incident_is_resolved_after_fixing_the_variables()
    {
        var (h, id) = await StartedAsync(Processes.NoMatch, new() { ["amount"] = 5 });
        await using var _ = h;
        var incident = Assert.Single(await h.IncidentsAsync(id));
        Assert.Equal("NoMatchingCondition", incident.Code);

        var changed = await h.Engine.SetVariablesAsync(Tenant, id, new() { ["amount"] = 2000 }, ct: Ct);

        Assert.Equal(CommandStatus.Applied, changed.Status);
        Assert.Equal(2, await h.VersionAsync(id));
        Assert.Equal(CommandStatus.Applied, (await h.Engine.RetryIncidentAsync(Tenant, incident.Id, ct: Ct)).Status);
        Assert.Equal(["high"], (await h.TasksAsync(id)).Select(task => task.ElementId));
        Assert.Empty(await h.IncidentsAsync(id));
    }

    [Fact]
    public async Task Setting_no_variables_is_applied_and_stores_nothing()
    {
        var (h, id) = await StartedAsync(Processes.UserTask, new() { ["initiator"] = "ali" });
        await using var _ = h;
        var version = await h.VersionAsync(id);

        var result = await h.Engine.SetVariablesAsync(Tenant, id, [], ct: Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Applied), result);
        Assert.Equal(version, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Cancel_removes_every_row_of_the_instance()
    {
        var (h, id) = await StartedAsync(Processes.BoundaryTask);
        await using var _ = h;
        Assert.Equal((1, 1), (await RowsAsync(h, "user_task", id), await RowsAsync(h, "job", id)));

        var result = await h.Engine.CancelAsync(Tenant, id, "müşteri vazgeçti", ct: Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Applied), result);
        foreach (var table in new[] { "user_task", "job", "incident", "process_instance" })
        {
            Assert.Equal(0, await RowsAsync(h, table, id));
        }

        Assert.Equal(InstanceStatus.Cancelled, (await h.FindAsync(id))!.Status);
        var last = (await h.HistoryAsync(id))[^1];
        Assert.Equal("InstanceEnded", last.Kind);
        Assert.Equal("müşteri vazgeçti", JsonNode.Parse(last.DataJson!)!["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task Cancel_twice_reports_InstanceNotActive_and_unknown_reports_InstanceNotFound()
    {
        var (h, id) = await StartedAsync(Processes.UserTask, new() { ["initiator"] = "ali" });
        await using var _ = h;
        await h.Engine.CancelAsync(Tenant, id, "stop", ct: Ct);

        var again = await Assert.ThrowsAsync<ExecutionException>(() => h.Engine.CancelAsync(Tenant, id, "stop", ct: Ct));
        var unknown = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.CancelAsync(Tenant, Guid.NewGuid(), "stop", ct: Ct));

        Assert.Equal(ExecutionErrorCode.InstanceNotActive, again.Code);
        Assert.Equal(EngineErrorCode.InstanceNotFound, unknown.Code);
    }

    [Fact]
    public async Task SetVariables_merges_shallow_and_bumps_the_version()
    {
        var (h, id) = await StartedAsync(
            Processes.UserTask, JsonNode.Parse("""{"initiator":"ali","a":1,"b":{"x":1}}""")!.AsObject());
        await using var _ = h;

        await h.Engine.SetVariablesAsync(Tenant, id, JsonNode.Parse("""{"b":2}""")!.AsObject(), ct: Ct);

        var variables = (await h.StateAsync(id))!.Variables;
        Assert.Equal((1, 2), (variables["a"]!.GetValue<int>(), variables["b"]!.GetValue<int>()));
        Assert.Equal(2, await h.VersionAsync(id));
    }

    [Fact]
    public async Task SetVariables_on_an_ended_instance_reports_InstanceNotActive()
    {
        var (h, id) = await StartedAsync(Processes.UserTask, new() { ["initiator"] = "ali" });
        await using var _ = h;
        await h.CompleteTaskAsync(id, "t");

        var error = await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 1 }, ct: Ct));

        Assert.Equal(ExecutionErrorCode.InstanceNotActive, error.Code);
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
    }

    [Fact]
    public async Task Cancel_reason_with_nul_is_InvalidInput()
    {
        var (h, id) = await StartedAsync(Processes.UserTask, new() { ["initiator"] = "ali" });
        await using var _ = h;

        var error = await Assert.ThrowsAsync<EngineException>(() => h.Engine.CancelAsync(Tenant, id, "a\0b", ct: Ct));

        Assert.Equal(EngineErrorCode.InvalidInput, error.Code);
        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Equal(1, await RowsAsync(h, "user_task", id));
    }

    [Fact]
    public async Task Management_operations_pass_the_idempotency_key_on_and_stay_in_their_tenant()
    {
        var (h, id) = await StartedAsync(Processes.UserTask, new() { ["initiator"] = "ali" });
        await using var _ = h;

        var other = await Assert.ThrowsAsync<EngineException>(
            () => h.Engine.CancelAsync("t2", id, "stop", ct: Ct));
        var first = await h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 1 }, "k1", Ct);
        var repeat = await h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 2 }, "k1", Ct);
        await h.Engine.CancelAsync(Tenant, id, "stop", "k2", Ct);
        var cancelRepeat = await h.Engine.CancelAsync(Tenant, id, "stop", "k2", Ct);

        Assert.Equal(EngineErrorCode.InstanceNotFound, other.Code);
        Assert.Equal((CommandStatus.Applied, CommandStatus.Duplicate), (first.Status, repeat.Status));
        Assert.Equal(new CommandResult(id, CommandStatus.Duplicate), cancelRepeat);
    }
}
