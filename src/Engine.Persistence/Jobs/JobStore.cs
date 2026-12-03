using Npgsql;

namespace Engine.Persistence.Jobs;

/// <summary>
/// The due jobs of every tenant, taken by workers under a lease. Taking a job is one statement that locks the rows
/// it takes with <c>FOR UPDATE SKIP LOCKED</c>, so concurrent workers never take the same job; the lease is what keeps
/// it taken once that statement has committed.
/// </summary>
/// <remarks>
/// Timers and services are taken in separate lanes (P17): a backlog of service jobs whose handlers hang never keeps a
/// timer from being taken.
/// </remarks>
public sealed class JobStore(NpgsqlDataSource dataSource)
{
    // Due, and held by no worker: a job whose lease ran out is due again. "Now" is $1.
    private const string DueAndFree = "due_at <= $1 AND (locked_until IS NULL OR locked_until <= $1)";

    /// <summary>
    /// The job held under a lease: tenant <c>$1</c>, id <c>$2</c>, worker <c>$3</c>, end of the lease <c>$4</c>. Every
    /// write a worker makes for a job it holds is fenced by it, so a worker whose lease ran out writes nothing.
    /// </summary>
    internal const string LeasedJob = "tenant_id = $1 AND id = $2 AND locked_by = $3 AND locked_until = $4";

    // The lanes' filters, written as the predicates of their partial indexes so that the planner uses them.
    private const string TimerKinds = "kind <> 'Service'";
    private const string ServiceKinds = "kind = 'Service'";

    // One of the scans across tenants: job acquisition. $1 now, $2 worker, $3 lease, $4 limit.
    private const string AcquireHead = $"""
        WITH due AS (
            SELECT tenant_id, id FROM job
            WHERE {DueAndFree}
        """;

    private const string AcquireTail = """

            ORDER BY due_at
            LIMIT $4
            FOR UPDATE SKIP LOCKED)
        UPDATE job j SET locked_by = $2, locked_until = $1 + $3
        FROM due WHERE j.tenant_id = due.tenant_id AND j.id = due.id
        RETURNING j.tenant_id, j.id, j.kind, j.instance_id, j.definition_id, j.element_id, j.handler_type, j.due_at,
                  j.retries, j.attempts, j.locked_until, j.payload::text, j.locked_by
        """;

    private const string AcquireAnySql = AcquireHead + AcquireTail;
    private const string AcquireTimersSql = AcquireHead + $" AND {TimerKinds}" + AcquireTail;
    private const string AcquireServicesSql = AcquireHead + $" AND {ServiceKinds}" + AcquireTail;

    // A monitoring scan (F20): the oldest of the two lanes, each through its own index.
    private const string OldestDueSql = $"""
        SELECT LEAST(
            (SELECT min(due_at) FROM job WHERE {TimerKinds} AND {DueAndFree}),
            (SELECT min(due_at) FROM job WHERE {ServiceKinds} AND {DueAndFree}))
        """;

    // Fenced by the lease too. The worker's name stays, as the last one that held the job.
    private const string ReleaseSql = $"UPDATE job SET locked_until = $5 WHERE {LeasedJob}";

    // Fenced by the lease: only the worker that holds this very lease may write the job back.
    private const string RescheduleSql = $"""
        UPDATE job SET due_at = $5, attempts = attempts + 1, retries = retries - $6, locked_by = NULL, locked_until = NULL
        WHERE {LeasedJob}
        """;

    /// <summary>Leases up to <paramref name="limit"/> due jobs of any kind, of any tenant, to the worker.</summary>
    /// <returns>The jobs, the earliest due first.</returns>
    public Task<IReadOnlyList<AcquiredJob>> AcquireAsync(
        string workerId, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken ct = default) =>
        AcquireAsync(workerId, now, lease, limit, JobLane.Any, ct);

    /// <summary>Leases up to <paramref name="limit"/> due jobs of the lane, of any tenant, to the worker.</summary>
    /// <returns>The jobs, the earliest due first.</returns>
    public async Task<IReadOnlyList<AcquiredJob>> AcquireAsync(
        string workerId, DateTimeOffset now, TimeSpan lease, int limit, JobLane lane, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(workerId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lease, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var command = dataSource.CreateCommand(lane switch
        {
            JobLane.Any => AcquireAnySql,
            JobLane.Timers => AcquireTimersSql,
            JobLane.Services => AcquireServicesSql,
            _ => throw new ArgumentOutOfRangeException(nameof(lane), lane, "Unknown lane."),
        });
        command.Parameters.Add(Pg.Timestamp(now));
        command.Parameters.Add(Pg.Text(workerId));
        command.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = lease });
        command.Parameters.Add(Pg.Integer(limit));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var acquired = new List<AcquiredJob>();
        while (await reader.ReadAsync(ct))
        {
            acquired.Add(new AcquiredJob(
                reader.GetString(0),
                reader.GetGuid(1),
                Enum.Parse<StoredJobKind>(reader.GetString(2)),
                reader.GetGuidOrNull(3),
                reader.GetGuidOrNull(4),
                reader.GetString(5),
                reader.GetStringOrNull(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.GetInt32(8),
                reader.GetInt32(9),
                reader.GetFieldValue<DateTimeOffset>(10),
                reader.GetStringOrNull(11),
                reader.GetString(12)));
        }

        // RETURNING keeps no order.
        acquired.Sort((left, right) => left.DueAt != right.DueAt
            ? left.DueAt.CompareTo(right.DueAt)
            : left.Id.CompareTo(right.Id));
        return acquired;
    }

    // The parameters of LeasedJob.
    private static void AddLeasedJob(NpgsqlCommand command, AcquiredJob job)
    {
        command.Parameters.Add(Pg.Text(job.TenantId));
        command.Parameters.Add(Pg.Uuid(job.Id));
        command.Parameters.Add(Pg.Text(job.LockedBy));
        command.Parameters.Add(Pg.Timestamp(job.LockedUntil));
    }

    /// <summary>
    /// Gives the job back without an attempt counted: its lease ends now, so any worker may take it at once. For a
    /// worker that stops before the job is done.
    /// </summary>
    /// <returns><c>false</c> if the lease no longer holds; then nothing was written.</returns>
    public async Task<bool> ReleaseAsync(AcquiredJob job, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var command = dataSource.CreateCommand(ReleaseSql);
        AddLeasedJob(command, job);
        command.Parameters.Add(Pg.Timestamp(now));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>
    /// When the oldest job that is due and that no worker holds was due, of every tenant; <c>null</c> if none waits.
    /// A monitoring scan (F20).
    /// </summary>
    public async Task<DateTimeOffset?> GetOldestDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(OldestDueSql);
        command.Parameters.Add(Pg.Timestamp(now));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return reader.GetDateTimeOffsetOrNull(0);
    }

    /// <summary>
    /// Gives the job back to be due at <paramref name="dueAt"/>, as one more attempt, and with one retry fewer if
    /// <paramref name="consumeRetry"/>. The lease ends.
    /// </summary>
    /// <returns>
    /// <c>false</c> if the job's lease no longer holds (it ran out and another worker took the job, or the job is
    /// gone); then nothing was written.
    /// </returns>
    public async Task<bool> RescheduleAsync(AcquiredJob job, DateTimeOffset dueAt, bool consumeRetry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var command = dataSource.CreateCommand(RescheduleSql);
        AddLeasedJob(command, job);
        command.Parameters.Add(Pg.Timestamp(dueAt));
        command.Parameters.Add(Pg.Integer(consumeRetry ? 1 : 0));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}

/// <summary>Which jobs an acquisition takes.</summary>
public enum JobLane
{
    /// <summary>Every kind, the earliest due first; for tests and tools.</summary>
    Any,

    /// <summary><see cref="StoredJobKind.Timer"/> and <see cref="StoredJobKind.TimerStart"/>, which run no handler.</summary>
    Timers,

    /// <summary><see cref="StoredJobKind.Service"/>, whose handlers may take long.</summary>
    Services,
}
