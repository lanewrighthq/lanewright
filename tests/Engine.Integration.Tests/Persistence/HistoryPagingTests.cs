using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.History;
using Engine.Persistence.Outbox;
using Engine.Persistence.Paging;

namespace Engine.Integration.Tests.Persistence;

public class HistoryPagingTests : DatabaseTest
{
    private readonly PostgresFixture _fixture;

    public HistoryPagingTests(PostgresFixture fixture)
        : base(fixture) => _fixture = fixture;

    private HistoryStore History => new(Db);

    // A user task process that has started, completed and been dispatched: 11 events over two versions.
    private async Task<Guid> HistoryOfAsync()
    {
        await using var h = await RuntimeHarness.CreateAsync(_fixture, database: Database);
        await h.DeployAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        await h.CompleteTaskAsync(id, "t", new() { ["approved"] = true }, by: "ali");
        await h.DispatchAsync();
        return id;
    }

    private Task<List<Page<HistoryEntry>>> AllPagesAsync(Guid id, int limit) => PageWalk.AllPagesAsync<HistoryEntry, HistoryKey>(
        (after, size) => History.ReadPageAsync(RuntimeHarness.Tenant, id, after, size, Ct),
        entry => new HistoryKey(entry.InstanceVersion, entry.Ordinal),
        limit);

    [Fact]
    public async Task History_pages_follow_version_and_ordinal()
    {
        var id = await HistoryOfAsync();
        var all = await History.ReadAsync(RuntimeHarness.Tenant, id, Ct);

        var pages = await AllPagesAsync(id, 2);

        Assert.Equal(11, all.Count);
        Assert.Equal([2, 2, 2, 2, 2, 1], pages.Select(page => page.Items.Count));
        Assert.Equal([true, true, true, true, true, false], pages.Select(page => page.HasMore));
        Assert.Equal(all, pages.SelectMany(page => page.Items).ToList());
        Assert.Equal(
            all.Select(entry => (entry.InstanceVersion, entry.Ordinal)).Order().ToList(),
            all.Select(entry => (entry.InstanceVersion, entry.Ordinal)).ToList());
    }

    [Fact]
    public async Task A_page_that_ends_with_the_history_has_no_more()
    {
        var id = await HistoryOfAsync();

        var exact = await History.ReadPageAsync(RuntimeHarness.Tenant, id, null, 11, Ct);
        var wide = await History.ReadPageAsync(RuntimeHarness.Tenant, id, null, 500, Ct);
        var beyond = await History.ReadPageAsync(RuntimeHarness.Tenant, id, new HistoryKey(2, 5), 5, Ct);

        Assert.Equal((11, false), (exact.Items.Count, exact.HasMore));
        Assert.Equal((11, false), (wide.Items.Count, wide.HasMore));
        Assert.Equal((0, false), (beyond.Items.Count, beyond.HasMore));
    }

    [Fact]
    public async Task Another_tenants_or_an_unknown_history_is_an_empty_page()
    {
        var id = await HistoryOfAsync();

        Assert.Empty((await History.ReadPageAsync("t2", id, null, 5, Ct)).Items);
        Assert.Empty((await History.ReadPageAsync(RuntimeHarness.Tenant, Guid.NewGuid(), null, 5, Ct)).Items);
    }

    [Fact]
    public async Task A_limit_without_room_for_the_extra_row_is_refused() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => History.ReadPageAsync(RuntimeHarness.Tenant, Guid.NewGuid(), null, int.MaxValue, Ct));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_limit_below_one_is_refused(int limit) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => History.ReadPageAsync(RuntimeHarness.Tenant, Guid.NewGuid(), null, limit, Ct));
}
