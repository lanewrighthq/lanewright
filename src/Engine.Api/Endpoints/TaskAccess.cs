using Engine.Api.Auth;
using Engine.Api.Problems;
using Engine.Persistence.Tasks;
using Microsoft.AspNetCore.Http;

namespace Engine.Api.Endpoints;

/// <summary>Who may list, claim and complete which task (spec 5.9): the rules the task endpoints share.</summary>
internal static class TaskAccess
{
    /// <summary>
    /// Checks the filter of a task list: exactly one of the two, not blank; and a caller who is not an admin may ask only
    /// for their own tasks or for a group they belong to.
    /// </summary>
    /// <returns><c>null</c> if the list may be read; else the problem to answer with.</returns>
    public static IResult? CheckListFilter(Caller caller, string? assignee, string? candidateGroup)
    {
        ArgumentNullException.ThrowIfNull(caller);

        if ((assignee is null) == (candidateGroup is null))
        {
            return ApiProblem.Invalid("Exactly one of assignee and candidateGroup must be given.");
        }

        if (string.IsNullOrWhiteSpace(assignee ?? candidateGroup))
        {
            return ApiProblem.Invalid("The filter must not be blank.");
        }

        var allowed = caller.IsAdmin
            || (assignee is null ? caller.Groups.Contains(candidateGroup!) : assignee == caller.UserId);
        return allowed ? null : new ApiProblem(ApiErrors.Forbidden, "The caller may list only their own tasks and those of their groups.");
    }

    /// <summary>The problem of a claim that did not end as <see cref="ClaimStatus.Claimed"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is <see cref="ClaimStatus.Claimed"/>, which is no problem.</exception>
    public static IResult ProblemFor(ClaimStatus status) => status switch
    {
        ClaimStatus.ClaimedByOther => new ApiProblem(ApiErrors.TaskClaimed, "The task is claimed by someone else."),
        ClaimStatus.NotCandidate => new ApiProblem(ApiErrors.Forbidden, "The caller is not a candidate for the task."),
        ClaimStatus.NotFound => new ApiProblem(ApiErrors.TaskNotFound, "No such task."),
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "The status is no problem."),
    };

    /// <summary>
    /// What completing a task needs of its caller (spec 5.9: completing an unassigned task claims it). An admin may complete
    /// any task, so for them nothing happens. For anyone else, in the fewest statements the cases allow:
    /// <list type="number">
    /// <item>one read of the task;</item>
    /// <item>none found: nothing to refuse, the engine answers (a keyed retry of a completed task is a replay, else it is
    /// <see cref="ApiErrors.TaskNotFound"/>);</item>
    /// <item>assigned to the caller: nothing to claim, so no write;</item>
    /// <item>unassigned: the guarded claim, whose own outcomes decide;</item>
    /// <item>assigned to someone else: <see cref="ApiErrors.TaskClaimed"/>.</item>
    /// </list>
    /// A claim stays when the completion is then refused.
    /// </summary>
    /// <remarks>
    /// Races stay harmless because an assigned task never changes its assignee (see <see cref="UserTaskStore.ClaimAsync"/>):
    /// what <see cref="UserTaskStore.Classify"/> finds assigned cannot become untrue.
    /// </remarks>
    /// <returns><c>null</c> if the engine may complete the task; else the problem to answer with.</returns>
    public static async Task<IResult?> CheckCompletionAsync(
        Caller caller, UserTaskStore tasks, Guid taskId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(tasks);

        if (caller.IsAdmin)
        {
            return null;
        }

        var status = UserTaskStore.Classify(await tasks.FindAsync(caller.TenantId, taskId, ct), caller.UserId).Status;
        if (status == ClaimStatus.NotCandidate)
        {
            // No one holds it: the guarded claim decides.
            status = (await tasks.ClaimAsync(caller.TenantId, taskId, caller.UserId, caller.Groups, anyGroup: false, ct)).Status;
        }

        // NotFound defers to the engine, which has the answer for a task that is gone.
        return status is ClaimStatus.Claimed or ClaimStatus.NotFound ? null : ProblemFor(status);
    }
}
