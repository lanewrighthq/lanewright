using Engine.Api.Contracts;
using Engine.LoadTests.Client;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Workloads;

namespace Engine.Integration.Tests.Load;

// The feed gives every task to one user once (review focus: a task handed out twice is a double claim, which must not hide).
public sealed class TaskFeedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskResponse Open(Guid id, string? assignee = null) =>
        new(id, Guid.NewGuid(), "review", assignee, [], null, null, DateTimeOffset.UnixEpoch);

    // Every list, whoever asks and however often, returns the same open tasks: the real lists do until a task is completed.
    private sealed class RepeatingSource(IReadOnlyList<TaskResponse> assigned, IReadOnlyList<TaskResponse> group) : ITaskSource
    {
        public Task<(ActionOutcome Outcome, TaskPage? Page)> ListTasksAsync(LoadUser caller, TaskListFilter filter, string? page, CancellationToken ct) =>
            Task.FromResult((ActionOutcome.Ok, (TaskPage?)new TaskPage(filter.Assignee is null ? group : assigned, NextPage: null)));
    }

    private static (TaskFeed Feed, Population Population) NewFeed(ITaskSource source, int capacity = 100_000)
    {
        var population = new Population(LoadProfile.Read(LoadProfile.Ci));
        return (new TaskFeed(source, population, capacity), population);
    }

    [Fact]
    public async Task A_task_in_every_list_and_in_both_queues_is_handed_out_once()
    {
        var shared = Open(Guid.NewGuid());
        var others = Enumerable.Range(0, 5).Select(_ => Open(Guid.NewGuid())).ToList();
        var (feed, population) = NewFeed(new RepeatingSource([shared, .. others], [shared, .. others]));

        // Three visits to every user and every group: the same six tasks come back each time, from every user's list and every group's.
        for (var poll = 0; poll < 3 * (population.Users.Count + (population.Tenants.Count * population.GroupNames.Count)); poll++)
        {
            await feed.PollAssignedAsync(Ct);
            await feed.PollGroupAsync(Ct);
        }

        var taken = new List<FeedItem>();
        while (feed.TryTakeAny(out var item))
        {
            taken.Add(item);
        }

        Assert.Equal(6, taken.Count);
        Assert.Equal(6, taken.Select(item => item.TaskId).Distinct().Count());
    }

    [Fact]
    public async Task A_task_the_full_queue_has_no_room_for_is_offered_again_once_there_is_room()
    {
        // A page that holds two tasks more than the queue: the two do not fit and must not count as handed out.
        var pageSize = new Engine.Api.ApiOptions().MaxPageSize;
        var tasks = Enumerable.Range(0, pageSize + 2).Select(_ => Open(Guid.NewGuid())).ToList();
        var (feed, _) = NewFeed(new RepeatingSource(tasks, []), capacity: pageSize);

        await feed.PollAssignedAsync(Ct);
        var taken = new List<Guid>();
        while (feed.TryTakeAssigned(out var item))
        {
            taken.Add(item.TaskId);
        }

        await feed.PollAssignedAsync(Ct);
        while (feed.TryTakeAssigned(out var item))
        {
            taken.Add(item.TaskId);
        }

        Assert.Equal(pageSize, taken.Take(pageSize).Distinct().Count());
        Assert.Equal(tasks.Select(task => task.Id).Order(), taken.Order());
    }

    [Fact]
    public async Task A_claimed_task_of_a_group_list_is_not_handed_to_a_member()
    {
        var open = Open(Guid.NewGuid());
        var claimed = Open(Guid.NewGuid(), assignee: "u0007");
        var (feed, population) = NewFeed(new RepeatingSource([], [open, claimed]));

        for (var poll = 0; poll < population.Tenants.Count * population.GroupNames.Count; poll++)
        {
            await feed.PollGroupAsync(Ct);
        }

        Assert.True(feed.TryTakeGroup(out var item));
        Assert.Equal(open.Id, item.TaskId);
        Assert.False(feed.TryTakeGroup(out _));
    }

    [Fact]
    public async Task A_returned_item_goes_back_to_its_own_queue_and_is_not_listed_again()
    {
        var task = Open(Guid.NewGuid());
        var (feed, population) = NewFeed(new RepeatingSource([task], []));
        for (var poll = 0; poll < 2 * population.Users.Count; poll++)
        {
            await feed.PollAssignedAsync(Ct);
        }

        Assert.True(feed.TryTakeAssigned(out var item));
        feed.Return(item);

        Assert.True(feed.TryTakeAssigned(out var again));
        Assert.Equal(item.TaskId, again.TaskId);
        Assert.False(feed.TryTakeAny(out _));
    }

    [Fact]
    public async Task A_poll_of_a_nearly_full_queue_sends_no_request()
    {
        var source = new CountingSource();
        var (feed, _) = NewFeed(source, capacity: 1);

        var outcome = await feed.PollAssignedAsync(Ct);

        Assert.Equal(ActionOutcome.Skipped, outcome);
        Assert.Equal(0, source.Requests);
    }

    private sealed class CountingSource : ITaskSource
    {
        public int Requests { get; private set; }

        public Task<(ActionOutcome Outcome, TaskPage? Page)> ListTasksAsync(LoadUser caller, TaskListFilter filter, string? page, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult((ActionOutcome.Ok, (TaskPage?)new TaskPage([], null)));
        }
    }

    [Fact]
    public void The_memory_of_handed_out_tasks_is_bounded_and_forgets_the_oldest_first()
    {
        var handed = new HandedSet(generationSize: 10);
        var first = Guid.NewGuid();
        Assert.True(handed.TryAdd(first));
        Assert.False(handed.TryAdd(first));

        for (var count = 0; count < 1000; count++)
        {
            handed.TryAdd(Guid.NewGuid());
        }

        Assert.True(handed.Count <= 20, $"The set holds {handed.Count} tasks.");
        // After two generations the first task is forgotten (it left the lists long ago); the newest is not.
        Assert.True(handed.TryAdd(first));
        var newest = Guid.NewGuid();
        handed.TryAdd(newest);
        Assert.False(handed.TryAdd(newest));
    }

    [Fact]
    public async Task Reads_of_ended_instances_that_fell_back_to_a_recent_one_are_counted()
    {
        var (feed, population) = NewFeed(new RepeatingSource([Open(Guid.NewGuid())], []));
        for (var poll = 0; poll < population.Users.Count; poll++)
        {
            await feed.PollAssignedAsync(Ct);
        }

        Assert.True(feed.TryPickInstance(ended: true, counter: 0, out _));
        Assert.Equal(new FeedCounters(1, 1), feed.Counters);

        feed.NoteEnded("t01", Guid.NewGuid());
        Assert.True(feed.TryPickInstance(ended: true, counter: 1, out _));
        Assert.True(feed.TryPickInstance(ended: false, counter: 2, out _));
        Assert.Equal(new FeedCounters(2, 1), feed.Counters);
    }
}
