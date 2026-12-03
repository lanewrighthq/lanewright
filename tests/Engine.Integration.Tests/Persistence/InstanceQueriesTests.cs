using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;

namespace Engine.Integration.Tests.Persistence;

public class InstanceQueriesTests : DatabaseTest
{
    private readonly PostgresFixture _fixture;

    public InstanceQueriesTests(PostgresFixture fixture)
        : base(fixture) => _fixture = fixture;

    private InstanceQueries Queries => new(Db);

    // The harness shares this test's database, so the queries see what it stores.
    private async Task<RuntimeHarness> HarnessAsync(string body)
    {
        var h = await RuntimeHarness.CreateAsync(_fixture, database: Database);
        await h.DeployAsync(body);
        return h;
    }

    [Fact]
    public async Task Active_instance_has_its_variables()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var id = await h.StartAsync(vars: new() { ["a"] = 1, ["nested"] = new JsonObject { ["b"] = "x" } }, businessKey: "bk-1");

        var details = await Queries.GetAsync(RuntimeHarness.Tenant, id, Ct);

        Assert.NotNull(details);
        Assert.Equal(InstanceStatus.Active, details.View.Status);
        Assert.Equal((id, "bk-1", (DateTimeOffset?)null), (details.View.Id, details.View.BusinessKey, details.View.EndedAt));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"a":1,"nested":{"b":"x"}}"""), JsonNode.Parse(details.VariablesJson!)));
    }

    [Fact]
    public async Task Ended_instance_has_none()
    {
        await using var h = await HarnessAsync(Processes.StraightThrough);
        var id = await h.StartAsync(vars: new() { ["a"] = 1 });

        var details = await Queries.GetAsync(RuntimeHarness.Tenant, id, Ct);

        Assert.NotNull(details);
        Assert.Equal(InstanceStatus.Completed, details.View.Status);
        Assert.NotNull(details.View.EndedAt);
        Assert.Null(details.VariablesJson);
    }

    [Fact]
    public async Task FindAsync_and_GetAsync_agree()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var active = await h.StartAsync(businessKey: "bk-1");
        var ended = await h.StartAsync();
        await h.Engine.CancelAsync(RuntimeHarness.Tenant, ended, "done", ct: Ct);

        foreach (var id in new[] { active, ended })
        {
            var found = await new PostgresInstanceStore(Db).FindAsync(RuntimeHarness.Tenant, id, Ct);

            Assert.Equal(found, (await Queries.GetAsync(RuntimeHarness.Tenant, id, Ct))!.View);
        }

        Assert.Equal(InstanceStatus.Cancelled, (await h.FindAsync(ended))!.Status);
    }

    [Fact]
    public async Task Unknown_or_foreign_instance_is_null()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var id = await h.StartAsync();

        Assert.Null(await Queries.GetAsync(RuntimeHarness.Tenant, Guid.NewGuid(), Ct));
        Assert.Null(await Queries.GetAsync("t2", id, Ct));
    }

    [Fact]
    public async Task Exists_for_active_and_ended_instances_of_the_tenant_only()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var active = await h.StartAsync();
        var ended = await h.StartAsync();
        await h.Engine.CancelAsync(RuntimeHarness.Tenant, ended, "done", ct: Ct);

        Assert.True(await Queries.ExistsAsync(RuntimeHarness.Tenant, active, Ct));
        Assert.True(await Queries.ExistsAsync(RuntimeHarness.Tenant, ended, Ct));
        Assert.False(await Queries.ExistsAsync("t2", active, Ct));
        Assert.False(await Queries.ExistsAsync(RuntimeHarness.Tenant, Guid.NewGuid(), Ct));
    }
}
