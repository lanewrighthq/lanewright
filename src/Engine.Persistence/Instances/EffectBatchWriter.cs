using Engine.Core.Execution;
using Engine.Persistence.Outbox;
using Npgsql;

namespace Engine.Persistence.Instances;

/// <summary>The rows a commit's effects describe, as commands of the commit's batch.</summary>
internal static class EffectBatchWriter
{
    /// <summary>Deletes a job of a tenant (<c>$1</c>) by its id (<c>$2</c>); no row if it is gone already.</summary>
    public const string DeleteJobSql = "DELETE FROM job WHERE tenant_id = $1 AND id = $2";

    /// <summary>Deletes a job of a tenant only while the lease still holds it; no row otherwise (P13).</summary>
    public static NpgsqlBatchCommand DeleteLeasedJob(string tenantId, Guid jobId, JobLease lease) => Pg.Command(
        "DELETE FROM job WHERE " + Jobs.JobStore.LeasedJob,
        Pg.Text(tenantId),
        Pg.Uuid(jobId),
        Pg.Text(lease.WorkerId),
        Pg.Timestamp(lease.LockedUntil));

    /// <summary>
    /// Adds a command for each effect that changes a row, in the order of the effects, then the outbox row that
    /// carries the commit's history, if it has any.
    /// </summary>
    /// <param name="newVersion">The version the commit stores, which the history names.</param>
    /// <exception cref="NotSupportedException">
    /// An effect is of a type the store does not know, so its meaning would be lost.
    /// </exception>
    public static void Append(NpgsqlBatch batch, InstanceCommit commit, long newVersion)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(commit);

        foreach (var effect in commit.Effects)
        {
            if (Command(commit, effect) is { } command)
            {
                batch.BatchCommands.Add(command);
            }
        }

        if (HistoryPayload.Write(commit.InstanceId, newVersion, commit.Effects, commit.Now) is { } history)
        {
            batch.BatchCommands.Add(Pg.Command(
                OutboxStore.InsertSql,
                Pg.Text(commit.TenantId),
                Pg.Text(HistoryPayload.OutboxKind),
                Pg.Jsonb(history),
                Pg.Timestamp(commit.Now)));
        }
    }

    public static NpgsqlBatchCommand DeleteJob(string tenantId, Guid jobId) =>
        Pg.Command(DeleteJobSql, Pg.Text(tenantId), Pg.Uuid(jobId));

    // Null for an effect that has no row of its own.
    private static NpgsqlBatchCommand? Command(InstanceCommit commit, EngineEffect effect) => effect switch
    {
        UserTaskCreated created => Pg.Command(
            """
            INSERT INTO user_task
                (tenant_id, id, instance_id, element_id, assignee, candidate_groups, form_key, created_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            """,
            Pg.Text(commit.TenantId),
            Pg.Uuid(created.TaskId),
            Pg.Uuid(commit.InstanceId),
            Pg.Text(created.ElementId),
            Pg.Text(created.Assignee),
            Pg.TextArray(created.CandidateGroups),
            Pg.Text(created.FormKey),
            Pg.Timestamp(created.CreatedAt)),
        UserTaskCompleted completed => DeleteUserTask(commit.TenantId, completed.TaskId),
        UserTaskCancelled cancelled => DeleteUserTask(commit.TenantId, cancelled.TaskId),
        JobScheduled scheduled => Pg.Command(
            """
            INSERT INTO job (tenant_id, id, kind, instance_id, element_id, handler_type, due_at, retries)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            """,
            Pg.Text(commit.TenantId),
            Pg.Uuid(scheduled.JobId),
            Pg.Text(scheduled.Kind.ToString()),
            Pg.Uuid(commit.InstanceId),
            Pg.Text(scheduled.ElementId),
            Pg.Text(scheduled.HandlerType),
            Pg.Timestamp(scheduled.DueAt),
            Pg.Integer(scheduled.Retries)),
        JobCancelled cancelled => DeleteJob(commit.TenantId, cancelled.JobId),
        IncidentRaised raised => Pg.Command(
            """
            INSERT INTO incident (tenant_id, id, instance_id, element_id, job_id, code, message, created_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            """,
            Pg.Text(commit.TenantId),
            Pg.Uuid(raised.IncidentId),
            Pg.Uuid(commit.InstanceId),
            Pg.Text(raised.ElementId),
            Pg.Uuid(raised.JobId),
            Pg.Text(raised.Code),
            Pg.Text(raised.Message),
            Pg.Timestamp(commit.Now)),
        IncidentResolved resolved => Pg.Command(
            "DELETE FROM incident WHERE tenant_id = $1 AND id = $2",
            Pg.Text(commit.TenantId),
            Pg.Uuid(resolved.IncidentId)),

        // The history goes to the outbox row, the end of the instance to the state command.
        HistoryRecorded or InstanceEnded => null,
        _ => throw new NotSupportedException(
            $"The effect {effect.GetType().Name} cannot be stored: the store does not know what it means."),
    };

    private static NpgsqlBatchCommand DeleteUserTask(string tenantId, Guid taskId) => Pg.Command(
        "DELETE FROM user_task WHERE tenant_id = $1 AND id = $2", Pg.Text(tenantId), Pg.Uuid(taskId));
}
