using System.Data;
using Dapper;
using Engine.Core.Execution;
using Engine.Persistence.Definitions;
using Engine.Persistence.Jobs;
using Npgsql;

namespace Engine.Persistence.Instances;

/// <summary>
/// The instances in PostgreSQL. An active instance is one row of <c>process_instance</c>, guarded by its version;
/// when it ends, the row gives way to one in <c>instance_summary</c>.
/// </summary>
public sealed class PostgresInstanceStore(NpgsqlDataSource dataSource) : IInstanceStore
{
    // What a load reads of the active instance i, in the order StoredInstance takes it.
    private const string InstanceColumns = "i.id, i.definition_id, i.version, i.state";

    private const string LoadByInstance = $"""
        SELECT {InstanceColumns} FROM process_instance i
        WHERE i.tenant_id = $1 AND i.id = $2
        """;

    private const string LoadByUserTask = $"""
        SELECT {InstanceColumns} FROM user_task t
        JOIN process_instance i ON i.tenant_id = t.tenant_id AND i.id = t.instance_id
        WHERE t.tenant_id = $1 AND t.id = $2
        """;

    private const string LoadByIncident = $"""
        SELECT {InstanceColumns} FROM incident x
        JOIN process_instance i ON i.tenant_id = x.tenant_id AND i.id = x.instance_id
        WHERE x.tenant_id = $1 AND x.id = $2
        """;

    public async Task<StoredInstance?> LoadAsync(string tenantId, InstanceTarget target, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        var sql = target.Kind switch
        {
            InstanceTargetKind.Instance => LoadByInstance,
            InstanceTargetKind.UserTask => LoadByUserTask,
            InstanceTargetKind.Incident => LoadByIncident,
            _ => throw new ArgumentOutOfRangeException(nameof(target), target.Kind, "Unknown target kind."),
        };
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Uuid(target.Id));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new StoredInstance(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2), await reader.GetFieldValueAsync<byte[]>(3, ct))
            : null;
    }

    public async Task<InstanceView?> FindAsync(string tenantId, Guid instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        // The row holds the variables too, which the runtime does not need: this lookup is rare (a command that finds no row to load).
        var row = await InstanceSql.FindAsync(dataSource, tenantId, instanceId, ct);
        return row?.ToView();
    }

    public async Task ConsumeJobAsync(string tenantId, Guid jobId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        await using var command = dataSource.CreateCommand(EffectBatchWriter.DeleteJobSql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Uuid(jobId));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<AppliedKey?> FindAppliedKeyAsync(string tenantId, string idempotencyKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);
        ArgumentNullException.ThrowIfNull(idempotencyKey);

        await using var command = dataSource.CreateCommand(
            "SELECT instance_id, fingerprint FROM idempotency_key WHERE tenant_id = $1 AND key = $2");
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Text(idempotencyKey));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new AppliedKey(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetFieldValue<byte[]>(1))
            : null;
    }

    public async Task<CommitOutcome> CommitAsync(InstanceCommit commit, CancellationToken ct = default)
    {
        EnsureCommit(commit);

        // Built whole before a connection is opened: an effect the store cannot write fails the commit here.
        await using var batch = new NpgsqlBatch();
        var commands = AppendCommit(batch, commit);
        return await RunAsync(batch, () => commands.Outcome, ct);
    }

    public async Task<CommitOutcome> CommitTimerStartAsync(TimerStartFire fire, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fire);
        EnsureCommit(fire.Start);
        ArgumentException.ThrowIfNullOrEmpty(fire.DefinitionKey, nameof(fire));
        ArgumentException.ThrowIfNullOrEmpty(fire.StartEventId, nameof(fire));
        if (fire.Start is not { ExpectedVersion: 0, ConsumedJobId: null, IdempotencyKey: null })
        {
            throw new ArgumentException(
                "A timer start commits a new instance and consumes only the job that fired.", nameof(fire));
        }

        var tenantId = fire.Start.TenantId;
        await using var batch = new NpgsqlBatch();
        // Shared, against the exclusive lock of a deployment of the same process.
        batch.BatchCommands.Add(Pg.Command(DefinitionLock.Shared, Pg.Text(tenantId), Pg.Text(fire.DefinitionKey)));
        // Deletes one row, or none if another worker fired the job or a new version cancelled it.
        var fired = EffectBatchWriter.DeleteJob(tenantId, fire.JobId);
        batch.BatchCommands.Add(fired);
        var commands = AppendCommit(batch, fire.Start);
        if (fire.Next is { } next)
        {
            batch.BatchCommands.Add(TimerStartJobs.Insert(
                tenantId, next.JobId, fire.Start.DefinitionId, fire.StartEventId, next.DueAt, next.PayloadJson));
        }

        return await RunAsync(batch, () => fired.RecordsAffected != 1 ? CommitOutcome.JobGone : commands.Outcome, ct);
    }

    private static void EnsureCommit(InstanceCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentException.ThrowIfNullOrEmpty(commit.TenantId, nameof(commit));
        ArgumentOutOfRangeException.ThrowIfNegative(commit.ExpectedVersion, nameof(commit));
    }

    // The statements of a commit, in order: the state, the rows its effects describe with the history's outbox row,
    // the consumed job, the idempotency key.
    private static CommitCommands AppendCommit(NpgsqlBatch batch, InstanceCommit commit)
    {
        var stateCommand = StateCommand(commit);
        batch.BatchCommands.Add(stateCommand);
        EffectBatchWriter.Append(batch, commit, commit.ExpectedVersion + 1);
        NpgsqlBatchCommand? leasedJobCommand = null;
        if (commit.ConsumedJobId is { } jobId)
        {
            if (commit.ConsumedJobLease is { } lease)
            {
                // A worker whose lease ran out decides nothing: the worker that holds the job now does (P13).
                leasedJobCommand = EffectBatchWriter.DeleteLeasedJob(commit.TenantId, jobId, lease);
                batch.BatchCommands.Add(leasedJobCommand);
            }
            else
            {
                batch.BatchCommands.Add(EffectBatchWriter.DeleteJob(commit.TenantId, jobId));
            }
        }

        // A key the tenant used before inserts no row, instead of failing, so the outcome comes from the row counts
        // alone. A key another commit is inserting waits for that commit's end: it then inserts no row if that one
        // committed, and its own if that one rolled back.
        NpgsqlBatchCommand? keyCommand = null;
        if (commit.IdempotencyKey is { } key)
        {
            keyCommand = Pg.Command(
                """
                INSERT INTO idempotency_key (tenant_id, key, instance_id, created_at, fingerprint) VALUES ($1, $2, $3, $4, $5)
                ON CONFLICT (tenant_id, key) DO NOTHING
                """,
                Pg.Text(commit.TenantId),
                Pg.Text(key),
                Pg.Uuid(commit.InstanceId),
                Pg.Timestamp(commit.Now),
                Pg.Bytea(commit.IdempotencyFingerprint));
            batch.BatchCommands.Add(keyCommand);
        }

        return new CommitCommands(stateCommand, leasedJobCommand, keyCommand);
    }

    // Runs the batch in one transaction, which commits only if the outcome of its row counts is Committed.
    private async Task<CommitOutcome> RunAsync(NpgsqlBatch batch, Func<CommitOutcome> outcomeOf, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        // Read committed, whatever the database's default: a writer that waited for another one's row then sees the
        // new version and affects no row, where a stricter level would fail with an error. Left uncommitted, the
        // transaction is rolled back when it is disposed.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        batch.Connection = connection;
        batch.Transaction = transaction;
        await batch.ExecuteNonQueryAsync(ct);

        var outcome = outcomeOf();
        if (outcome != CommitOutcome.Committed)
        {
            await transaction.RollbackAsync(ct);
            return outcome;
        }

        await transaction.CommitAsync(ct);
        return CommitOutcome.Committed;
    }

    // The one statement that moves the instance to its next version. It affects one row, or none if the instance
    // is not at the expected version.
    private static NpgsqlBatchCommand StateCommand(InstanceCommit commit)
    {
        if (commit.State.Status == InstanceStatus.Active)
        {
            return commit.ExpectedVersion == 0
                ? Pg.Command(
                    """
                    INSERT INTO process_instance (tenant_id, id, definition_id, business_key, state, version, started_at)
                    VALUES ($1, $2, $3, $4, $5, 1, $6)
                    ON CONFLICT (tenant_id, id) DO NOTHING
                    """,
                    Pg.Text(commit.TenantId),
                    Pg.Uuid(commit.InstanceId),
                    Pg.Uuid(commit.DefinitionId),
                    Pg.Text(commit.State.BusinessKey),
                    Pg.Jsonb(commit.StateJson),
                    Pg.Timestamp(commit.Now))
                : Pg.Command(
                    """
                    UPDATE process_instance SET state = $4, version = version + 1
                    WHERE tenant_id = $1 AND id = $2 AND version = $3
                    """,
                    Pg.Text(commit.TenantId),
                    Pg.Uuid(commit.InstanceId),
                    Pg.Bigint(commit.ExpectedVersion),
                    Pg.Jsonb(commit.StateJson));
        }

        var ended = commit.Effects.OfType<InstanceEnded>().SingleOrDefault()
            ?? throw new ArgumentException(
                "The instance has ended, but the effects hold no InstanceEnded.", nameof(commit));
        var status = commit.State.Status.ToString();
        return commit.ExpectedVersion == 0
            ? Pg.Command(
                """
                INSERT INTO instance_summary
                    (tenant_id, id, definition_id, business_key, status, started_at, ended_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7)
                """,
                Pg.Text(commit.TenantId),
                Pg.Uuid(commit.InstanceId),
                Pg.Uuid(commit.DefinitionId),
                Pg.Text(commit.State.BusinessKey),
                Pg.Text(status),
                Pg.Timestamp(commit.Now),
                Pg.Timestamp(ended.At))
            // What the summary says of the start comes from the row that is removed.
            : Pg.Command(
                """
                WITH gone AS (
                    DELETE FROM process_instance WHERE tenant_id = $1 AND id = $2 AND version = $3
                    RETURNING definition_id, business_key, started_at
                )
                INSERT INTO instance_summary
                    (tenant_id, id, definition_id, business_key, status, started_at, ended_at)
                SELECT $1, $2, definition_id, business_key, $4, started_at, $5 FROM gone
                """,
                Pg.Text(commit.TenantId),
                Pg.Uuid(commit.InstanceId),
                Pg.Bigint(commit.ExpectedVersion),
                Pg.Text(status),
                Pg.Timestamp(ended.At));
    }

    private sealed record CommitCommands(
        NpgsqlBatchCommand State, NpgsqlBatchCommand? LeasedJob, NpgsqlBatchCommand? Key)
    {
        // From the row counts of a batch that ran. First the version guard: a stale commit is a conflict, whatever
        // else in it would not have gone through. Then the lease on the consumed job, then the key.
        public CommitOutcome Outcome =>
            State.RecordsAffected != 1 ? CommitOutcome.Conflict
            : LeasedJob is { RecordsAffected: 0 } ? CommitOutcome.JobGone
            : Key is { RecordsAffected: 0 } ? CommitOutcome.DuplicateKey
            : CommitOutcome.Committed;
    }
}
