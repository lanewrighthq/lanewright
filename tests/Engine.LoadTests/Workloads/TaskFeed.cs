using System.Threading.Channels;
using Engine.LoadTests.Client;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Populations;

namespace Engine.LoadTests.Workloads;

/// <summary>Which list a task came from; an item goes back to the queue it was taken from.</summary>
internal enum FeedKind
{
    Assigned,
    Group,
}

/// <summary>A task to work on, and the user who works on it (the assignee, or a member of the group).</summary>
internal sealed record FeedItem(LoadUser User, Guid TaskId, Guid InstanceId, FeedKind Source = FeedKind.Assigned);

/// <summary>What the feed counted of the reads of ended instances; <c>Asked - Fallback</c> were really of ended instances.</summary>
internal sealed record FeedCounters(long EndedReadsAsked, long EndedReadsFallback);

/// <summary>An instance, for a read.</summary>
/// <remarks>A class, so that a slot of the feed's rings is one reference, written and read whole without a lock.</remarks>
internal sealed record InstanceRef(string Tenant, Guid Id);

/// <summary>
/// Where the actions get their tasks: the API's own lists, read as a client would. One cursor per user and one per (tenant, group)
/// are visited in a fixed cycle, a visit reads one page and hands each task of it to exactly one user, and a task is handed out
/// once in a run, so two virtual users never race for one task by construction. The queues are bounded: a poll that finds one
/// nearly full sends no request.
/// </summary>
internal sealed class TaskFeed
{
    private const int RingSize = 4096;
    private const int FeedSeconds = 2;
    private const int MinimumPages = 4;

    // How many queue loads of hand-outs the feed remembers: far more than a task waits in the queue or runs.
    private const int HandedGenerationsOfCapacity = 16;

    private readonly ITaskSource _client;
    private readonly Population _population;
    private readonly Channel<FeedItem> _assigned;
    private readonly Channel<FeedItem> _group;
    private readonly HandedSet _handed;
    private readonly string?[] _userCursors;
    private readonly string?[] _groupCursors;
    private readonly (string Tenant, string Group)[] _groupKeys;
    private static readonly int PageSize = EngineClient.PageSize;

    private readonly InstanceRing _recent = new(RingSize);
    private readonly InstanceRing _ended = new(RingSize);
    private long _assignedVisit = -1;
    private long _groupVisit = -1;
    private long _memberTurn = -1;
    private long _endedReadsAsked;
    private long _endedReadsFallback;

    public TaskFeed(ITaskSource client, Population population, int capacity)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(population);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);

        _client = client;
        _population = population;
        _handed = new HandedSet(capacity * HandedGenerationsOfCapacity);
        // Wait, not DropWrite: a full queue refuses the write (TryWrite is false) instead of dropping it unseen, and the task is forgotten.
        var options = new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = false, SingleWriter = false };
        _assigned = Channel.CreateBounded<FeedItem>(options);
        _group = Channel.CreateBounded<FeedItem>(options);
        _groupKeys = [.. population.Tenants.SelectMany(tenant => population.GroupNames.Select(group => (tenant, group)))];
        _userCursors = new string?[population.Users.Count];
        _groupCursors = new string?[_groupKeys.Length];
        Capacity = capacity;
    }

    /// <summary>The capacity that holds <see cref="FeedSeconds"/> seconds of the commands that take a task, and never less than a few pages.</summary>
    public static int CapacityFor(double commandsPerSecond) => Math.Max(MinimumPages * PageSize, (int)(commandsPerSecond * FeedSeconds));

    public int Capacity { get; }

    /// <summary>The tasks waiting in the two queues; the report shows that the supply was ahead of the demand.</summary>
    public int Queued => _assigned.Reader.Count + _group.Reader.Count;

    /// <summary>The list-assigned action: the next user, one page, every new task of it into the queue.</summary>
    public async Task<ActionOutcome> PollAssignedAsync(CancellationToken ct)
    {
        if (_assigned.Reader.Count > Capacity - PageSize)
        {
            return ActionOutcome.Skipped;
        }

        var index = (int)(Interlocked.Increment(ref _assignedVisit) % _population.Users.Count);
        var user = _population.Users[index];
        var (outcome, page) = await _client.ListTasksAsync(user, new TaskListFilter(user.UserId, null), _userCursors[index], ct);
        if (page is null)
        {
            return outcome;
        }

        // A list that ended starts from its first page on the next visit.
        _userCursors[index] = page.NextPage;
        foreach (var task in page.Tasks.Where(task => _handed.TryAdd(task.Id)))
        {
            _recent.Add(new InstanceRef(user.Tenant, task.InstanceId));
            Hand(_assigned, new FeedItem(user, task.Id, task.InstanceId, FeedKind.Assigned));
        }

        return outcome;
    }

    /// <summary>The list-group action: the next (tenant, group), one page, each unclaimed task to a member of the group in turn.</summary>
    public async Task<ActionOutcome> PollGroupAsync(CancellationToken ct)
    {
        if (_group.Reader.Count > Capacity - PageSize)
        {
            return ActionOutcome.Skipped;
        }

        var index = (int)(Interlocked.Increment(ref _groupVisit) % _groupKeys.Length);
        var (tenant, group) = _groupKeys[index];
        var members = _population.MembersOf(tenant, group);
        if (members.Count == 0)
        {
            return ActionOutcome.Starved;
        }

        var (outcome, page) = await _client.ListTasksAsync(members[0], new TaskListFilter(null, group), _groupCursors[index], ct);
        if (page is null)
        {
            return outcome;
        }

        _groupCursors[index] = page.NextPage;
        foreach (var task in page.Tasks.Where(task => task.Assignee is null && _handed.TryAdd(task.Id)))
        {
            var member = members[(int)(Interlocked.Increment(ref _memberTurn) % members.Count)];
            _recent.Add(new InstanceRef(tenant, task.InstanceId));
            Hand(_group, new FeedItem(member, task.Id, task.InstanceId, FeedKind.Group));
        }

        return outcome;
    }

    public bool TryTakeAssigned(out FeedItem item) => _assigned.Reader.TryRead(out item!);

    public bool TryTakeGroup(out FeedItem item) => _group.Reader.TryRead(out item!);

    /// <summary>An item of either queue, the assigned one first.</summary>
    public bool TryTakeAny(out FeedItem item) => TryTakeAssigned(out item) || TryTakeGroup(out item);

    /// <summary>Puts an item back, after an action that left its task open.</summary>
    public void Return(FeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        Hand(item.Source == FeedKind.Assigned ? _assigned : _group, item);
    }

    // A task the queue has no room for is not handed out: it is forgotten, so that a later visit offers it again.
    private void Hand(Channel<FeedItem> queue, FeedItem item)
    {
        if (!queue.Writer.TryWrite(item))
        {
            _handed.Forget(item.TaskId);
        }
    }

    /// <summary>Notes an instance this run ended (an approval, a cancellation), for the reads of ended instances.</summary>
    public void NoteEnded(string tenant, Guid instanceId) => _ended.Add(new InstanceRef(tenant, instanceId));

    /// <summary>How many tasks are remembered as handed out (bounded).</summary>
    public int HandedCount => _handed.Count;

    /// <summary>The reads of ended instances asked for and the ones that had to read a recent instance because none had ended yet.</summary>
    public FeedCounters Counters => new(Interlocked.Read(ref _endedReadsAsked), Interlocked.Read(ref _endedReadsFallback));

    /// <summary>An instance to read: an ended one when asked and there is one, otherwise a recent one (counted, so that a report can say how many reads were of ended instances).</summary>
    public bool TryPickInstance(bool ended, long counter, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out InstanceRef? instance)
    {
        if (ended)
        {
            Interlocked.Increment(ref _endedReadsAsked);
            if (_ended.TryPick(counter, out instance))
            {
                return true;
            }

            Interlocked.Increment(ref _endedReadsFallback);
        }

        return _recent.TryPick(counter, out instance);
    }

    // A fixed ring of the latest instances seen; picking one is a read of a slot, with no lock.
    private sealed class InstanceRing(int size)
    {
        private readonly InstanceRef?[] _slots = new InstanceRef?[size];
        private long _written = -1;

        public void Add(InstanceRef item) => Volatile.Write(ref _slots[(int)(Interlocked.Increment(ref _written) % size)], item);

        public bool TryPick(long counter, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out InstanceRef? item)
        {
            var filled = (int)Math.Min(Interlocked.Read(ref _written) + 1, size);
            item = filled > 0 ? Volatile.Read(ref _slots[(int)(counter % filled)]) : null;
            return item is not null;
        }
    }
}
