using Engine.Api.Auth;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Persistence.Paging;
using Engine.Persistence.Tasks;
using Engine.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Engine.Api.Endpoints;

/// <summary>Listing, claiming and completing user tasks.</summary>
internal static class TaskEndpoints
{
    private const string Tag = "Tasks";
    internal const string TasksPath = "/tasks";
    private const string TaskPath = TasksPath + "/{id:guid}";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet(TasksPath, ListAsync)
            .EngineQuery("ListTasks", Tag, EnginePolicies.Tasks)
            .Produces<PageResponse<TaskResponse>>();
        // A claim is no command with a key: a repeat by the holder is already a success.
        api.MapPost(TaskPath + "/claim", ClaimAsync)
            .EngineQuery("ClaimTask", Tag, EnginePolicies.Tasks)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Produces<TaskResponse>();
        api.MapPost(TaskPath + "/complete", CompleteAsync)
            .EngineCommand("CompleteTask", Tag, EnginePolicies.Tasks)
            .Produces<CommandResponse>();
    }

    private static async Task<IResult> ListAsync(
        Caller caller,
        [AsParameters] TaskFilter filter,
        [AsParameters] PageQuery query,
        IOptions<ApiOptions> options,
        UserTaskStore tasks,
        CancellationToken ct)
    {
        if (TaskAccess.CheckListFilter(caller, filter.Assignee, filter.CandidateGroup) is { } refused)
        {
            return refused;
        }

        if (!Pagination.TryResolve<TimeKey>(query, options.Value, out var after, out var limit, out var problem))
        {
            return problem;
        }

        // CheckListFilter has made sure that exactly one of them is there.
        var page = filter.Assignee is { } assignee
            ? await tasks.ListByAssigneeAsync(caller.TenantId, assignee, after, limit, ct)
            : await tasks.ListByCandidateGroupAsync(caller.TenantId, filter.CandidateGroup!, after, limit, ct);
        return TypedResults.Ok(Pagination.ToResponse(page, task => new TimeKey(task.CreatedAt, task.Id), ToResponse));
    }

    private static async Task<IResult> ClaimAsync(Caller caller, Guid id, UserTaskStore tasks, CancellationToken ct)
    {
        var claim = await tasks.ClaimAsync(caller.TenantId, id, caller.UserId, caller.Groups, anyGroup: caller.IsAdmin, ct);
        return claim is { Status: ClaimStatus.Claimed, Task: { } task }
            ? TypedResults.Ok(ToResponse(task))
            : TaskAccess.ProblemFor(claim.Status);
    }

    // The idempotency key is passed through unchanged: the runtime checks it, applies it and says what it found.
    private static async Task<IResult> CompleteAsync(
        Caller caller,
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CompleteRequest? body,
        [FromHeader(Name = IdempotencyKey.Header)] string? idempotencyKey,
        IProcessEngine engine,
        UserTaskStore tasks,
        HttpContext http,
        CancellationToken ct)
    {
        // Before the claim: a body the engine would never see must not leave the task claimed.
        if (!VariablesBinding.TryRead(body?.Variables, "variables", required: false, out var variables, out var problem))
        {
            return problem;
        }

        if (await TaskAccess.CheckCompletionAsync(caller, tasks, id, ct) is { } refused)
        {
            return refused;
        }

        return CommandResults.Ok(http, await engine.CompleteUserTaskAsync(caller.TenantId, id, variables, caller.UserId, idempotencyKey, ct));
    }

    // The API's view of a task; the one place that maps it.
    private static TaskResponse ToResponse(UserTaskView task) => new(
        task.Id,
        task.InstanceId,
        task.ElementId,
        task.Assignee,
        task.CandidateGroups,
        task.FormKey,
        task.DueAt,
        task.CreatedAt);
}
