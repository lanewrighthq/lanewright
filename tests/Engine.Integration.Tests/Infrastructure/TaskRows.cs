using Dapper;
using Npgsql;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>What the task tests read and set in the <c>user_task</c> table directly.</summary>
public static class TaskRows
{
    /// <summary>Who holds the task; <c>null</c> if no one does.</summary>
    public static async Task<string?> AssigneeAsync(NpgsqlDataSource db, Guid taskId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var connection = await db.OpenConnectionAsync(ct);
        return await connection.ExecuteScalarAsync<string?>(
            new CommandDefinition("SELECT assignee FROM user_task WHERE id = @taskId", new { taskId }, cancellationToken: ct));
    }

    /// <summary>Gives the task a due time: no engine path sets one yet, so a test sets it.</summary>
    public static async Task SetDueAsync(NpgsqlDataSource db, Guid taskId, DateTimeOffset dueAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var connection = await db.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE user_task SET due_at = @dueAt WHERE id = @taskId", new { taskId, dueAt }, cancellationToken: ct));
    }
}
