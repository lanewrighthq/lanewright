using System.Text.Json.Nodes;
using Engine.LoadTests.Client;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Workloads;

/// <summary>
/// What one call of each action does (K105). An action that finds the feed empty returns <see cref="ActionOutcome.Starved"/> and
/// sends nothing. Counters are the only state: no <see cref="Random"/> decides anything.
/// </summary>
internal sealed class Actions
{
    private readonly LoadProfile _profile;
    private readonly EngineClient _client;
    private readonly TaskFeed _feed;
    private readonly Population _population;
    private readonly IReadOnlyList<LoadUser> _hotUsers;
    private readonly string _startKey;
    private long _starts = -1;
    private long _reads = -1;
    private long _patches = -1;

    public Actions(LoadProfile profile, EngineClient client, TaskFeed feed, Population population)
    {
        _profile = profile;
        _client = client;
        _feed = feed;
        _population = population;
        _hotUsers = [.. population.Users.Where(user => user.Tenant == profile.HotTenant)];
        _startKey = profile.ParallelStartsOnly ? LoadProcesses.ParallelKey : LoadProcesses.MainKey;
    }

    /// <summary>A new instance, started by the service client of its tenant; its route is the next of the sequence.</summary>
    public Task<ActionOutcome> StartAsync(CancellationToken ct)
    {
        var index = Interlocked.Increment(ref _starts);
        var plan = _population.PlanFor(index) with { AtApprove = false, Route = Workload.RouteFor(index, _profile) };
        if (_hotUsers.Count > 0 && Shares.Hit(index, _profile.HotTenantShare))
        {
            // The fairness scenario: one tenant gets its share of the starts.
            var hot = _hotUsers[(int)(index % _hotUsers.Count)];
            plan = plan with { Owner = hot, Group = hot.Groups[0] };
        }

        return _client.StartAsync(plan.Owner.Tenant, _startKey, Payloads.Variables(plan, _profile), ct);
    }

    /// <summary>The owner completes a review task; the variables carry the time of the call, for the lane delay of the handler (J8).</summary>
    public Task<ActionOutcome> CompleteAssignedAsync(CancellationToken ct) =>
        _feed.TryTakeAssigned(out var item)
            ? _client.CompleteAsync(item.User, item.TaskId, ReviewVariables(), ct)
            : Task.FromResult(ActionOutcome.Starved);

    /// <summary>A member of the group claims an approval and completes it, which ends the instance.</summary>
    public async Task<ActionOutcome> CompleteGroupAsync(CancellationToken ct)
    {
        if (!_feed.TryTakeGroup(out var item))
        {
            return ActionOutcome.Starved;
        }

        var claimed = await _client.ClaimAsync(item.User, item.TaskId, ct);
        if (claimed != ActionOutcome.Ok)
        {
            return claimed;
        }

        var completed = await _client.CompleteAsync(item.User, item.TaskId, variables: null, ct);
        if (completed == ActionOutcome.Ok)
        {
            _feed.NoteEnded(item.User.Tenant, item.InstanceId);
        }

        return completed;
    }

    /// <summary>An admin patches the variables of the instance of a task, which stays open: the item goes back.</summary>
    public async Task<ActionOutcome> SetVariablesAsync(CancellationToken ct)
    {
        if (!_feed.TryTakeAny(out var item))
        {
            return ActionOutcome.Starved;
        }

        var patch = new JsonObject { [LoadProcesses.Variables.Touched] = Interlocked.Increment(ref _patches) };
        var outcome = await _client.SetVariablesAsync(item.User.Tenant, item.InstanceId, patch, ct);
        if (outcome == ActionOutcome.Ok)
        {
            _feed.Return(item);
        }

        return outcome;
    }

    /// <summary>An admin cancels the instance of a task; the item is not returned.</summary>
    public async Task<ActionOutcome> CancelAsync(CancellationToken ct)
    {
        if (!_feed.TryTakeAny(out var item))
        {
            return ActionOutcome.Starved;
        }

        var outcome = await _client.CancelAsync(item.User.Tenant, item.InstanceId, ct);
        if (outcome == ActionOutcome.Ok)
        {
            _feed.NoteEnded(item.User.Tenant, item.InstanceId);
        }

        return outcome;
    }

    /// <summary>Reads an instance this run touched; the share of the ended ones is the profile's.</summary>
    public Task<ActionOutcome> GetInstanceAsync(CancellationToken ct)
    {
        var count = Interlocked.Increment(ref _reads);
        return _feed.TryPickInstance(Shares.Hit(count, _profile.EndedInstanceReadShare), count, out var instance)
            ? _client.GetInstanceAsync(instance.Tenant, instance.Id, ct)
            : Task.FromResult(ActionOutcome.Starved);
    }

    private static JsonObject ReviewVariables() => new()
    {
        [LoadProcesses.Variables.DueMs] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        [LoadProcesses.Variables.Reviewed] = true,
    };
}
