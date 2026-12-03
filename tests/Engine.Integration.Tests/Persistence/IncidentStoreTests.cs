using System.Text.Json.Nodes;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Incidents;
using Engine.Persistence.Paging;

namespace Engine.Integration.Tests.Persistence;

public class IncidentStoreTests : DatabaseTest
{
    private const string OtherTenant = "t2";

    private readonly PostgresFixture _fixture;

    public IncidentStoreTests(PostgresFixture fixture)
        : base(fixture) => _fixture = fixture;

    private IncidentStore Store => new(Db);

    // The harness shares this test's database, so the store sees what it stores.
    private async Task<RuntimeHarness> HarnessAsync()
    {
        var h = await RuntimeHarness.CreateAsync(_fixture, database: Database);
        await h.DeployAsync(Processes.NoMatch);
        return h;
    }

    // A start whose gateway has no matching flow: one incident.
    private static Task<Guid> StartStuckAsync(RuntimeHarness h) => h.StartAsync(vars: new JsonObject { ["amount"] = 5 });

    [Fact]
    public async Task Incidents_page_by_creation()
    {
        await using var h = await HarnessAsync();
        // Two share a creation time, so the order must fall back to the id.
        foreach (var seconds in new[] { 0, 0, 1 })
        {
            h.Time.SetUtcNow(RuntimeHarness.StartTime.AddSeconds(seconds));
            await StartStuckAsync(h);
        }

        var expected = await QueryAsync<Guid>("SELECT id FROM incident ORDER BY created_at, id");

        var first = await Store.ListAsync(RuntimeHarness.Tenant, null, 2, Ct);
        var after = new TimeKey(first.Items[^1].CreatedAt, first.Items[^1].Id);
        var second = await Store.ListAsync(RuntimeHarness.Tenant, after, 2, Ct);

        Assert.Equal((2, true), (first.Items.Count, first.HasMore));
        Assert.Equal((1, false), (second.Items.Count, second.HasMore));
        Assert.Equal(expected, first.Items.Concat(second.Items).Select(incident => incident.Id).ToList());
        var view = first.Items[0];
        Assert.Equal("NoMatchingCondition", view.Code);
        Assert.Equal("x", view.ElementId);
        Assert.Null(view.JobId);
        Assert.False(string.IsNullOrEmpty(view.Message));
        Assert.Equal(RuntimeHarness.StartTime, view.CreatedAt);
    }

    [Fact]
    public async Task Other_tenant_incidents_are_hidden()
    {
        await using var h = await HarnessAsync();
        await StartStuckAsync(h);
        Assert.Single((await Store.ListAsync(RuntimeHarness.Tenant, null, 10, Ct)).Items);

        var other = await Store.ListAsync(OtherTenant, null, 10, Ct);

        Assert.Empty(other.Items);
        Assert.False(other.HasMore);
    }
}
