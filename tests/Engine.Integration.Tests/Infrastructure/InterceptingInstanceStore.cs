using Engine.Persistence.Instances;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>The instance store of the runtime under test, with a hook in front of every commit.</summary>
public sealed class InterceptingInstanceStore(IInstanceStore inner) : IInstanceStore
{
    private int _commitCalls;

    /// <summary>
    /// Runs before each commit. When it returns <c>null</c> the commit goes to the real store; otherwise its value
    /// is the outcome and nothing is stored. It may also throw, as a failing database would.
    /// </summary>
    public Func<InstanceCommit, Task<CommitOutcome?>>? BeforeCommit { get; set; }

    /// <summary>How often a commit was asked for (<see cref="CommitAsync"/> or a timer start), whatever the outcome.</summary>
    public int CommitCalls => Volatile.Read(ref _commitCalls);

    public Task<StoredInstance?> LoadAsync(string tenantId, InstanceTarget target, CancellationToken ct = default) =>
        inner.LoadAsync(tenantId, target, ct);

    public Task<InstanceView?> FindAsync(string tenantId, Guid instanceId, CancellationToken ct = default) =>
        inner.FindAsync(tenantId, instanceId, ct);

    public async Task<CommitOutcome> CommitAsync(InstanceCommit commit, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _commitCalls);
        if (BeforeCommit is { } hook && await hook(commit) is { } outcome)
        {
            return outcome;
        }

        return await inner.CommitAsync(commit, ct);
    }

    public async Task<CommitOutcome> CommitTimerStartAsync(TimerStartFire fire, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fire);
        Interlocked.Increment(ref _commitCalls);
        if (BeforeCommit is { } hook && await hook(fire.Start) is { } outcome)
        {
            return outcome;
        }

        return await inner.CommitTimerStartAsync(fire, ct);
    }

    public Task ConsumeJobAsync(string tenantId, Guid jobId, CancellationToken ct = default) =>
        inner.ConsumeJobAsync(tenantId, jobId, ct);

    public Task<AppliedKey?> FindAppliedKeyAsync(string tenantId, string idempotencyKey, CancellationToken ct = default) =>
        inner.FindAppliedKeyAsync(tenantId, idempotencyKey, ct);
}
