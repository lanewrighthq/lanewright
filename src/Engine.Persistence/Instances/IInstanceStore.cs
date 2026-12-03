using Engine.Core.Execution;
using Engine.Persistence.Jobs;

namespace Engine.Persistence.Instances;

/// <summary>An active instance as it is stored.</summary>
/// <param name="DefinitionId">The definition version the instance started on.</param>
/// <param name="Version">1 after the command that started the instance, then one more for each later commit.</param>
/// <param name="StateJson">
/// The state as UTF-8 JSON, to be read with <see cref="InstanceStateSerializer"/>. The database keeps the value,
/// not the text: member order and spacing differ from what was written.
/// </param>
public sealed record StoredInstance(Guid InstanceId, Guid DefinitionId, long Version, byte[] StateJson);

public enum InstanceTargetKind
{
    Instance,
    UserTask,
    Incident,
}

/// <summary>Names an active instance by its own id or by the id of something that belongs to it.</summary>
public readonly record struct InstanceTarget(InstanceTargetKind Kind, Guid Id)
{
    public static InstanceTarget Instance(Guid instanceId) => new(InstanceTargetKind.Instance, instanceId);

    public static InstanceTarget UserTask(Guid taskId) => new(InstanceTargetKind.UserTask, taskId);

    public static InstanceTarget Incident(Guid incidentId) => new(InstanceTargetKind.Incident, incidentId);
}

/// <summary>What is known about an instance, active or ended.</summary>
/// <param name="EndedAt"><c>null</c> while the instance is active.</param>
public sealed record InstanceView(
    Guid Id,
    Guid DefinitionId,
    string? BusinessKey,
    InstanceStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt);

/// <summary>The outcome of one command, to be stored whole or not at all.</summary>
public sealed record InstanceCommit
{
    public required string TenantId { get; init; }

    public required Guid InstanceId { get; init; }

    public required Guid DefinitionId { get; init; }

    /// <summary>The version the command ran on; 0 for the command that starts the instance.</summary>
    public required long ExpectedVersion { get; init; }

    /// <summary>The state the command returned. The store only reads it.</summary>
    public required InstanceState State { get; init; }

    /// <summary>
    /// <see cref="State"/> as <see cref="InstanceStateSerializer"/> writes it; not used when the command ended
    /// the instance.
    /// </summary>
    public required ReadOnlyMemory<byte> StateJson { get; init; }

    /// <summary>
    /// The effects the command returned, in its order. When the command ended the instance, they hold its
    /// <see cref="InstanceEnded"/>.
    /// </summary>
    public required IReadOnlyList<EngineEffect> Effects { get; init; }

    /// <summary>The time of the commit; the start time of an instance it creates.</summary>
    public required DateTimeOffset Now { get; init; }

    /// <summary>The job the command consumed, if it was a job or timer command.</summary>
    public Guid? ConsumedJobId { get; init; }

    /// <summary>
    /// The lease under which a worker ran the consumed job. When given, the job is consumed only if that lease still
    /// holds it; otherwise the commit is <see cref="CommitOutcome.JobGone"/>.
    /// </summary>
    public JobLease? ConsumedJobLease { get; init; }

    /// <summary>The client's key for the command, which no other commit of the tenant may use.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>What the key is used for: a hash of the request, stored with the key to be compared when it comes again.</summary>
    public byte[]? IdempotencyFingerprint { get; init; }
}

public enum CommitOutcome
{
    Committed,

    /// <summary>
    /// The instance is no longer at the expected version, or is not there. Nothing was written: load it again and
    /// run the command again, discarding the earlier result and its effects.
    /// </summary>
    Conflict,

    /// <summary>The idempotency key was used before. Nothing was written.</summary>
    DuplicateKey,

    /// <summary>
    /// The job the commit was to consume is no longer there, or no longer under the commit's
    /// <see cref="InstanceCommit.ConsumedJobLease"/>: another worker holds it now and decides it. Nothing was written.
    /// </summary>
    JobGone,
}

/// <summary>The start of an instance by a timer start event: it consumes the job that fired and schedules the next one.</summary>
/// <param name="Start">The commit of the new instance, at version 0; it consumes no job and has no idempotency key.</param>
/// <param name="DefinitionKey">The key of the process, whose definitions the firing locks.</param>
/// <param name="JobId">The <c>TimerStart</c> job that fired.</param>
/// <param name="Next">The job for the next firing, or <c>null</c> if the timer is done.</param>
public sealed record TimerStartFire(InstanceCommit Start, string DefinitionKey, Guid JobId, string StartEventId, NextTimerStart? Next);

/// <summary>An idempotency key that a commit stored.</summary>
/// <param name="InstanceId">The instance the commit was for.</param>
/// <param name="Fingerprint">What the request was; <c>null</c> for a key stored before fingerprints were.</param>
public sealed record AppliedKey(Guid InstanceId, byte[]? Fingerprint);

/// <summary>A worker's lease on a job, as the job row holds it.</summary>
/// <param name="LockedUntil">The end of the lease, as the database returned it when the job was taken.</param>
public sealed record JobLease(string WorkerId, DateTimeOffset LockedUntil);

/// <summary>The stored instances. Every call is limited to one tenant.</summary>
public interface IInstanceStore
{
    /// <summary>
    /// The active instance the target names, or <c>null</c>: there is none, or it has ended. Nothing is locked;
    /// <see cref="CommitAsync"/> detects a change made in the meantime.
    /// </summary>
    Task<StoredInstance?> LoadAsync(string tenantId, InstanceTarget target, CancellationToken ct = default);

    /// <summary>The instance, active or ended, or <c>null</c> if the tenant never had it.</summary>
    Task<InstanceView?> FindAsync(string tenantId, Guid instanceId, CancellationToken ct = default);

    /// <summary>
    /// Stores the commit in one transaction, if the instance is still at the expected version. An instance that
    /// stays active has its state stored under the next version; one that ended is removed from the active
    /// instances and recorded in the summary. With the state go, in this order: the rows the effects describe
    /// (tasks, jobs, incidents), in the order of the effects; one outbox row with the commit's history; the
    /// deletion of the consumed job; the idempotency key.
    /// </summary>
    /// <remarks>
    /// A commit comes from a fresh run. After a failure, even one whose outcome is unknown, it is never sent again:
    /// the caller loads the instance and runs the command again.
    /// </remarks>
    /// <returns>
    /// <see cref="CommitOutcome.Conflict"/> whenever the instance was not at the expected version (for a start, version
    /// 0: an instance with the id exists already), even if more was
    /// wrong as well; otherwise <see cref="CommitOutcome.JobGone"/> if the consumed job is not under the commit's lease;
    /// otherwise <see cref="CommitOutcome.DuplicateKey"/> if the tenant used the key before.
    /// Nothing is written unless the outcome is <see cref="CommitOutcome.Committed"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The state has ended and the effects hold no <see cref="InstanceEnded"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">An effect is of a type the store does not know.</exception>
    Task<CommitOutcome> CommitAsync(InstanceCommit commit, CancellationToken ct = default);

    /// <summary>
    /// Stores a firing of a timer start event in one transaction: the job that fired is deleted, the new instance
    /// committed and the next job inserted. The versions of the process are locked shared, so that a deployment
    /// either comes first and cancels the job, or waits and then cancels the job this firing inserts.
    /// </summary>
    /// <returns>
    /// <see cref="CommitOutcome.Committed"/>, or <see cref="CommitOutcome.JobGone"/> if the job is not there any more:
    /// another worker fired it, or a new version cancelled it. Then nothing was written.
    /// </returns>
    /// <exception cref="ArgumentException">The start is not at version 0, or consumes a job or a key.</exception>
    Task<CommitOutcome> CommitTimerStartAsync(TimerStartFire fire, CancellationToken ct = default);

    /// <summary>
    /// Deletes the job, for a job or timer command that changed nothing, which consumes its job all the same.
    /// A job that is not there (any more) is no error.
    /// </summary>
    Task ConsumeJobAsync(string tenantId, Guid jobId, CancellationToken ct = default);

    /// <summary>The key as a commit stored it, or <c>null</c> if the tenant has not used it.</summary>
    Task<AppliedKey?> FindAppliedKeyAsync(string tenantId, string idempotencyKey, CancellationToken ct = default);
}
