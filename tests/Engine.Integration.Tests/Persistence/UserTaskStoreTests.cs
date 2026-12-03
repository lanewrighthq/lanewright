using System.Text.Json.Nodes;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Paging;
using Engine.Persistence.Tasks;

namespace Engine.Integration.Tests.Persistence;

public class UserTaskStoreTests : DatabaseTest
{
    private const string GroupProcess = "g";
    private const string OtherTenant = "t2";

    private readonly PostgresFixture _fixture;

    public UserTaskStoreTests(PostgresFixture fixture)
        : base(fixture) => _fixture = fixture;

    private UserTaskStore Store => new(Db);

    // The harness shares this test's database, so the store sees what it stores.
    private async Task<RuntimeHarness> HarnessAsync()
    {
        var h = await RuntimeHarness.CreateAsync(_fixture, database: Database);
        await h.DeployAsync(Processes.UserTask);
        await h.DeployAsync(Processes.GroupTask, GroupProcess);
        return h;
    }

    private static JsonObject Initiator(string user) => new() { ["initiator"] = user };

    // The id of the task the instance waits at.
    private Task<Guid> TaskOfAsync(Guid instanceId) =>
        ScalarAsync<Guid>("SELECT id FROM user_task WHERE instance_id = @instanceId", new { instanceId });

    private async Task<Guid> UnassignedTaskAsync(RuntimeHarness h) => await TaskOfAsync(await h.StartAsync(GroupProcess));

    private Task<string> VersionOfRowAsync(Guid taskId) =>
        ScalarAsync<string>("SELECT xmin::text FROM user_task WHERE id = @taskId", new { taskId });

    private static Task<List<Page<UserTaskView>>> AllPagesAsync(
        Func<TimeKey?, int, Task<Page<UserTaskView>>> read, int limit) =>
        PageWalk.AllPagesAsync(read, task => new TimeKey(task.CreatedAt, task.Id), limit);

    [Fact]
    public async Task Tasks_of_an_assignee_page_by_creation()
    {
        await using var h = await HarnessAsync();
        // Two pairs share a creation time, so the order must fall back to the id.
        foreach (var seconds in new[] { 0, 0, 1, 1, 2 })
        {
            h.Time.SetUtcNow(RuntimeHarness.StartTime.AddSeconds(seconds));
            await h.StartAsync(vars: Initiator("alice"));
        }

        await h.StartAsync(vars: Initiator("bob"));
        var expected = await QueryAsync<Guid>(
            "SELECT id FROM user_task WHERE assignee = 'alice' ORDER BY created_at, id");

        var pages = await AllPagesAsync(
            (after, limit) => Store.ListByAssigneeAsync(RuntimeHarness.Tenant, "alice", after, limit, Ct), 2);

        Assert.Equal([2, 2, 1], pages.Select(page => page.Items.Count));
        Assert.Equal([true, true, false], pages.Select(page => page.HasMore));
        Assert.Equal(expected, pages.SelectMany(page => page.Items).Select(task => task.Id).ToList());
        Assert.All(pages.SelectMany(page => page.Items), task => Assert.Equal("alice", task.Assignee));
    }

    [Fact]
    public async Task A_view_carries_every_column_of_the_task()
    {
        await using var h = await HarnessAsync();
        var instanceId = await h.StartAsync(vars: Initiator("alice"));

        var page = await Store.ListByAssigneeAsync(RuntimeHarness.Tenant, "alice", null, 5, Ct);

        var task = Assert.Single(page.Items);
        var row = Assert.Single(await h.TasksAsync(instanceId));
        Assert.Equal(
            (row.Id, instanceId, "t", "alice", "leave-form", row.CreatedAt),
            (task.Id, task.InstanceId, task.ElementId, task.Assignee, task.FormKey, task.CreatedAt));
        Assert.Equal(["hr", "it"], task.CandidateGroups.Order());
        Assert.Null(task.DueAt);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task Tasks_of_a_candidate_group_include_assigned_ones()
    {
        await using var h = await HarnessAsync();
        var assigned = await TaskOfAsync(await h.StartAsync(vars: Initiator("alice")));
        var unassigned = await UnassignedTaskAsync(h);

        var hr = await Store.ListByCandidateGroupAsync(RuntimeHarness.Tenant, "hr", null, 10, Ct);
        var it = await Store.ListByCandidateGroupAsync(RuntimeHarness.Tenant, "it", null, 10, Ct);
        var finance = await Store.ListByCandidateGroupAsync(RuntimeHarness.Tenant, "finance", null, 10, Ct);

        Assert.Equal(new[] { assigned, unassigned }.Order(), hr.Items.Select(task => task.Id).Order());
        Assert.Equal([assigned], it.Items.Select(task => task.Id));
        Assert.Empty(finance.Items);
    }

    [Fact]
    public async Task Tasks_of_a_candidate_group_page_by_creation()
    {
        await using var h = await HarnessAsync();
        foreach (var seconds in new[] { 0, 0, 1, 1, 2 })
        {
            h.Time.SetUtcNow(RuntimeHarness.StartTime.AddSeconds(seconds));
            await h.StartAsync(GroupProcess);
        }

        var expected = await QueryAsync<Guid>("SELECT id FROM user_task ORDER BY created_at, id");

        var pages = await AllPagesAsync(
            (after, limit) => Store.ListByCandidateGroupAsync(RuntimeHarness.Tenant, "hr", after, limit, Ct), 2);

        Assert.Equal([2, 2, 1], pages.Select(page => page.Items.Count));
        Assert.Equal([true, true, false], pages.Select(page => page.HasMore));
        Assert.Equal(expected, pages.SelectMany(page => page.Items).Select(task => task.Id).ToList());
    }

    [Fact]
    public async Task Other_tenant_tasks_are_not_listed()
    {
        await using var h = await HarnessAsync();
        await h.StartAsync(vars: Initiator("alice"));
        var unassigned = await UnassignedTaskAsync(h);

        Assert.Empty((await Store.ListByAssigneeAsync(OtherTenant, "alice", null, 10, Ct)).Items);
        Assert.Empty((await Store.ListByCandidateGroupAsync(OtherTenant, "hr", null, 10, Ct)).Items);
        Assert.Null(await Store.FindAsync(OtherTenant, unassigned, Ct));
        Assert.Equal(
            ClaimStatus.NotFound, (await Store.ClaimAsync(OtherTenant, unassigned, "dave", ["hr"], anyGroup: true, Ct)).Status);
        Assert.Null(await TaskRows.AssigneeAsync(Db, unassigned, Ct));
    }

    [Fact]
    public async Task A_due_time_is_read_back()
    {
        await using var h = await HarnessAsync();
        var taskId = await UnassignedTaskAsync(h);
        var due = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await TaskRows.SetDueAsync(Db, taskId, due, Ct);

        var found = await Store.FindAsync(RuntimeHarness.Tenant, taskId, Ct);
        var listed = await Store.ListByCandidateGroupAsync(RuntimeHarness.Tenant, "hr", null, 5, Ct);

        Assert.Equal(due, found!.DueAt);
        Assert.Equal(due, Assert.Single(listed.Items).DueAt);
    }

    [Fact]
    public void Classify_says_how_a_task_stands_for_a_user()
    {
        var task = new UserTaskView(Guid.NewGuid(), Guid.NewGuid(), "t", null, ["hr"], null, null, DateTimeOffset.UnixEpoch);
        var held = task with { Assignee = "alice" };

        Assert.Equal((ClaimStatus.NotFound, (UserTaskView?)null), Unpack(UserTaskStore.Classify(null, "alice")));
        Assert.Equal((ClaimStatus.NotCandidate, (UserTaskView?)null), Unpack(UserTaskStore.Classify(task, "alice")));
        Assert.Equal((ClaimStatus.Claimed, held), Unpack(UserTaskStore.Classify(held, "alice")));
        Assert.Equal((ClaimStatus.ClaimedByOther, (UserTaskView?)null), Unpack(UserTaskStore.Classify(held, "bob")));
    }

    private static (ClaimStatus, UserTaskView?) Unpack(ClaimResult result) => (result.Status, result.Task);

    [Fact]
    public async Task Find_returns_the_task_or_nothing()
    {
        await using var h = await HarnessAsync();
        var taskId = await UnassignedTaskAsync(h);

        var task = await Store.FindAsync(RuntimeHarness.Tenant, taskId, Ct);

        Assert.NotNull(task);
        Assert.Equal((taskId, "t", (string?)null, "review-form"), (task.Id, task.ElementId, task.Assignee, task.FormKey));
        Assert.Equal(["hr"], task.CandidateGroups);
        Assert.Null(await Store.FindAsync(RuntimeHarness.Tenant, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Claim_sets_the_assignee_once()
    {
        await using var h = await HarnessAsync();
        var first = await UnassignedTaskAsync(h);
        var second = await UnassignedTaskAsync(h);

        var alice = await Store.ClaimAsync(RuntimeHarness.Tenant, first, "alice", ["hr"], anyGroup: false, Ct);
        var bob = await Store.ClaimAsync(RuntimeHarness.Tenant, first, "bob", ["hr"], anyGroup: false, Ct);
        var aliceAgain = await Store.ClaimAsync(RuntimeHarness.Tenant, first, "alice", ["hr"], anyGroup: false, Ct);
        var carol = await Store.ClaimAsync(RuntimeHarness.Tenant, second, "carol", ["finance"], anyGroup: false, Ct);
        var carolAnyGroup = await Store.ClaimAsync(RuntimeHarness.Tenant, second, "carol", ["finance"], anyGroup: true, Ct);
        var unknown = await Store.ClaimAsync(RuntimeHarness.Tenant, Guid.NewGuid(), "alice", ["hr"], anyGroup: false, Ct);

        Assert.Equal(ClaimStatus.Claimed, alice.Status);
        Assert.Equal((first, "alice"), (alice.Task!.Id, alice.Task.Assignee));
        Assert.Equal((ClaimStatus.ClaimedByOther, (UserTaskView?)null), (bob.Status, bob.Task));
        Assert.Equal(ClaimStatus.Claimed, aliceAgain.Status);
        Assert.Equal((first, "alice"), (aliceAgain.Task!.Id, aliceAgain.Task.Assignee));
        Assert.Equal((ClaimStatus.NotCandidate, (UserTaskView?)null), (carol.Status, carol.Task));
        Assert.Equal(ClaimStatus.Claimed, carolAnyGroup.Status);
        Assert.Equal("carol", carolAnyGroup.Task!.Assignee);
        Assert.Equal((ClaimStatus.NotFound, (UserTaskView?)null), (unknown.Status, unknown.Task));
        Assert.Equal("alice", await TaskRows.AssigneeAsync(Db, first, Ct));
        Assert.Equal("carol", await TaskRows.AssigneeAsync(Db, second, Ct));
    }

    [Fact]
    public async Task A_task_assigned_to_someone_cannot_be_claimed_by_a_member_or_an_admin()
    {
        await using var h = await HarnessAsync();
        var taskId = await TaskOfAsync(await h.StartAsync(vars: Initiator("alice")));

        var bob = await Store.ClaimAsync(RuntimeHarness.Tenant, taskId, "bob", ["hr"], anyGroup: false, Ct);
        var admin = await Store.ClaimAsync(RuntimeHarness.Tenant, taskId, "admin-1", [], anyGroup: true, Ct);

        Assert.Equal(ClaimStatus.ClaimedByOther, bob.Status);
        Assert.Equal(ClaimStatus.ClaimedByOther, admin.Status);
        Assert.Equal("alice", await TaskRows.AssigneeAsync(Db, taskId, Ct));
    }

    [Fact]
    public async Task A_claim_by_the_assignee_writes_nothing()
    {
        await using var h = await HarnessAsync();
        var claimed = await UnassignedTaskAsync(h);
        await Store.ClaimAsync(RuntimeHarness.Tenant, claimed, "alice", ["hr"], anyGroup: false, Ct);
        var assigned = await TaskOfAsync(await h.StartAsync(vars: Initiator("bob")));
        var claimedVersion = await VersionOfRowAsync(claimed);
        var assignedVersion = await VersionOfRowAsync(assigned);

        var again = await Store.ClaimAsync(RuntimeHarness.Tenant, claimed, "alice", [], anyGroup: false, Ct);
        var owner = await Store.ClaimAsync(RuntimeHarness.Tenant, assigned, "bob", [], anyGroup: false, Ct);

        Assert.Equal(ClaimStatus.Claimed, again.Status);
        Assert.Equal(ClaimStatus.Claimed, owner.Status);
        Assert.Equal(claimedVersion, await VersionOfRowAsync(claimed));
        Assert.Equal(assignedVersion, await VersionOfRowAsync(assigned));
    }

    [Fact]
    public async Task Concurrent_claims_have_one_winner()
    {
        await using var h = await HarnessAsync();
        var taskId = await UnassignedTaskAsync(h);

        var results = await Task.WhenAll(Enumerable.Range(1, 20).Select(number => Task.Run(
            () => Store.ClaimAsync(RuntimeHarness.Tenant, taskId, $"u{number}", ["hr"], anyGroup: false, Ct), Ct)));

        var winners = results.Where(result => result.Status == ClaimStatus.Claimed).ToList();
        var winner = Assert.Single(winners);
        Assert.Equal(19, results.Count(result => result.Status == ClaimStatus.ClaimedByOther));
        Assert.Equal(winner.Task!.Assignee, await TaskRows.AssigneeAsync(Db, taskId, Ct));
    }
}
