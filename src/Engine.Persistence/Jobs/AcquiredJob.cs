namespace Engine.Persistence.Jobs;

/// <summary>The kinds of job, as the <c>kind</c> column names them.</summary>
public enum StoredJobKind
{
    /// <summary>A service task's work, done by a handler.</summary>
    Service,

    /// <summary>A timer of an instance: an intermediate timer event or a boundary timer.</summary>
    Timer,

    /// <summary>A timer start event, which belongs to a definition and starts instances.</summary>
    TimerStart,
}

/// <summary>A job a worker has leased: until <see cref="LockedUntil"/> no other worker takes it.</summary>
/// <param name="InstanceId">The instance the job belongs to; <c>null</c> for a <see cref="StoredJobKind.TimerStart"/>.</param>
/// <param name="DefinitionId">The definition of a <see cref="StoredJobKind.TimerStart"/>; otherwise <c>null</c>.</param>
/// <param name="Retries">The attempts left, the one about to run included.</param>
/// <param name="Attempts">The attempts made so far.</param>
/// <param name="LockedUntil">The end of the lease, as the database holds it: it fences what the worker writes back.</param>
/// <param name="Payload">The job's JSON details, if it has any.</param>
/// <param name="LockedBy">The worker the lease is for.</param>
public sealed record AcquiredJob(
    string TenantId,
    Guid Id,
    StoredJobKind Kind,
    Guid? InstanceId,
    Guid? DefinitionId,
    string ElementId,
    string? HandlerType,
    DateTimeOffset DueAt,
    int Retries,
    int Attempts,
    DateTimeOffset LockedUntil,
    string? Payload,
    string LockedBy)
{
    /// <summary>The lease, as every write the worker makes on the job's behalf is fenced by it.</summary>
    public Engine.Persistence.Instances.JobLease Lease => new(LockedBy, LockedUntil);
}
