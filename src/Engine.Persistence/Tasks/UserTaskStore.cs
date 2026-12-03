using Engine.Persistence.Paging;
using Npgsql;

namespace Engine.Persistence.Tasks;

/// <summary>An open user task, as the API reads it.</summary>
/// <param name="Assignee">Who the task is assigned to; <c>null</c> while no one holds it.</param>
/// <param name="CandidateGroups">The groups whose members may claim the task.</param>
public sealed record UserTaskView(
    Guid Id,
    Guid InstanceId,
    string ElementId,
    string? Assignee,
    IReadOnlyList<string> CandidateGroups,
    string? FormKey,
    DateTimeOffset? DueAt,
    DateTimeOffset CreatedAt);

/// <summary>How a claim ended.</summary>
public enum ClaimStatus
{
    /// <summary>The user holds the task: it was unassigned and is theirs now, or it was theirs already.</summary>
    Claimed,

    /// <summary>Someone else holds the task.</summary>
    ClaimedByOther,

    /// <summary>No one holds the task, but none of the user's groups is a candidate and the user may not claim any.</summary>
    NotCandidate,

    /// <summary>The tenant has no such open task.</summary>
    NotFound,
}

/// <summary>The outcome of a claim.</summary>
/// <param name="Status">How the claim ended.</param>
/// <param name="Task">The task as the user holds it; set when <paramref name="Status"/> is <see cref="ClaimStatus.Claimed"/>.</param>
public sealed record ClaimResult(ClaimStatus Status, UserTaskView? Task);

/// <summary>The open user tasks: what the API lists, finds and claims. The engine's own writes are the effect batch writer's.</summary>
public sealed class UserTaskStore(NpgsqlDataSource dataSource)
{
    // The columns of a view, in the order ReadView takes them; every statement below returns exactly these.
    private const string Columns = "id, instance_id, element_id, assignee, candidate_groups, form_key, due_at, created_at";

    // The one statement that reads a single task: the completion path's read and the claim's classification.
    private const string FindSql = $"SELECT {Columns} FROM user_task WHERE tenant_id = $1 AND id = $2";

    // Served by user_task_assignee (tenant_id, assignee, created_at, id).
    private const string ByAssigneeSql = $"""
        SELECT {Columns} FROM user_task
        WHERE tenant_id = $1 AND assignee = $2 AND (created_at, id) > ($3, $4)
        ORDER BY created_at, id
        LIMIT $5
        """;

    // Served by the GIN index on candidate_groups. The tasks already assigned are listed too (spec 5.9).
    private const string ByCandidateGroupSql = $"""
        SELECT {Columns} FROM user_task
        WHERE tenant_id = $1 AND candidate_groups @> ARRAY[$2]::text[] AND (created_at, id) > ($3, $4)
        ORDER BY created_at, id
        LIMIT $5
        """;

    // One guarded statement, no read before it: only an unassigned task changes, and only for a candidate ($4: for anyone).
    private const string ClaimSql = $"""
        UPDATE user_task SET assignee = $3
        WHERE tenant_id = $1 AND id = $2 AND assignee IS NULL AND ($4 OR candidate_groups && $5)
        RETURNING {Columns}
        """;

    /// <summary>The tenant's tasks that are assigned to the user, oldest first.</summary>
    /// <param name="after">The last task of the previous page; <c>null</c> for the first page.</param>
    /// <param name="limit">At least 1.</param>
    public Task<Page<UserTaskView>> ListByAssigneeAsync(
        string tenantId, string assignee, TimeKey? after, int limit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignee);

        return ListAsync(ByAssigneeSql, tenantId, assignee, after, limit, ct);
    }

    /// <summary>The tenant's tasks that the group is a candidate for, assigned or not, oldest first.</summary>
    /// <param name="after">The last task of the previous page; <c>null</c> for the first page.</param>
    /// <param name="limit">At least 1.</param>
    public Task<Page<UserTaskView>> ListByCandidateGroupAsync(
        string tenantId, string group, TimeKey? after, int limit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);

        return ListAsync(ByCandidateGroupSql, tenantId, group, after, limit, ct);
    }

    /// <returns>The tenant's open task, or <c>null</c> if it has no such task.</returns>
    public async Task<UserTaskView?> FindAsync(string tenantId, Guid taskId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        await using var command = dataSource.CreateCommand(FindSql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Uuid(taskId));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadView(reader) : null;
    }

    /// <summary>
    /// Makes the user the assignee of an unassigned task, if they may hold it: one of their groups is a candidate, or they
    /// may claim whatever the groups. A task the user holds already is theirs, and nothing is written.
    /// </summary>
    /// <remarks>
    /// Race-free because an assigned task never changes its assignee: there is no unclaim and no reassign, and the
    /// statement only touches a task with <c>assignee IS NULL</c>, so of any number of claims at once exactly one
    /// updates the row, and a read of an assignee that is set stays true. <see cref="Classify"/> and the completion path
    /// (<c>TaskAccess.CheckCompletionAsync</c>), which uses it, rely on the same fact: a future unclaim or reassign must
    /// revisit <see cref="Classify"/> and that path.
    /// </remarks>
    /// <param name="groups">The groups of the user.</param>
    /// <param name="anyGroup">The user may claim an unassigned task whatever its candidate groups (an admin).</param>
    public async Task<ClaimResult> ClaimAsync(
        string tenantId,
        Guid taskId,
        string userId,
        IReadOnlyCollection<string> groups,
        bool anyGroup,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(groups);

        if (await UpdateAsync(tenantId, taskId, userId, groups, anyGroup, ct) is { } claimed)
        {
            return new ClaimResult(ClaimStatus.Claimed, claimed);
        }

        // The guard has decided already; this read only says why it refused.
        return Classify(await FindAsync(tenantId, taskId, ct), userId);
    }

    /// <summary>
    /// The one place that says how a task stands for a user who wants it, from what a read of it found.
    /// <see cref="ClaimStatus.NotCandidate"/> is a task that no one holds: the user may claim it if their groups allow,
    /// and after a refused claim it is the reason for the refusal.
    /// </summary>
    /// <param name="task">What <see cref="FindAsync"/> returned.</param>
    /// <returns>
    /// <see cref="ClaimStatus.NotFound"/> for no task; <see cref="ClaimStatus.NotCandidate"/> for an unassigned one;
    /// <see cref="ClaimStatus.Claimed"/> (with the task) if the user holds it; else <see cref="ClaimStatus.ClaimedByOther"/>.
    /// </returns>
    public static ClaimResult Classify(UserTaskView? task, string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);

        return task switch
        {
            null => new ClaimResult(ClaimStatus.NotFound, null),
            { Assignee: null } => new ClaimResult(ClaimStatus.NotCandidate, null),
            { Assignee: var holder } when holder == userId => new ClaimResult(ClaimStatus.Claimed, task),
            _ => new ClaimResult(ClaimStatus.ClaimedByOther, null),
        };
    }

    private async Task<UserTaskView?> UpdateAsync(
        string tenantId, Guid taskId, string userId, IReadOnlyCollection<string> groups, bool anyGroup, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(ClaimSql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Uuid(taskId));
        command.Parameters.Add(Pg.Text(userId));
        command.Parameters.Add(Pg.Boolean(anyGroup));
        command.Parameters.Add(Pg.TextArray([.. groups]));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadView(reader) : null;
    }

    // The statement takes the tenant, the filter value and the key (the first page starts before everything, so one SQL
    // text serves every page); the limit is the paging's.
    private async Task<Page<UserTaskView>> ListAsync(
        string sql, string tenantId, string filter, TimeKey? after, int limit, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        var start = after ?? Paging.Paging.Start;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(Pg.Text(tenantId));
        command.Parameters.Add(Pg.Text(filter));
        command.Parameters.Add(Pg.Timestamp(start.At));
        command.Parameters.Add(Pg.Uuid(start.Id));
        return await Paging.Paging.ReadAsync(command, limit, ReadView, ct);
    }

    private static UserTaskView ReadView(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetString(2),
        reader.GetStringOrNull(3),
        reader.GetFieldValue<string[]>(4),
        reader.GetStringOrNull(5),
        reader.GetDateTimeOffsetOrNull(6),
        reader.GetFieldValue<DateTimeOffset>(7));
}
