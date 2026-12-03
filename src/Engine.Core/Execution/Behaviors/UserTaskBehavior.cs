using Engine.Core.Expressions;
using Engine.Core.Model;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// A user task opens a task for someone and makes its token wait for <see cref="CompleteUserTask"/>. Who may
/// do it is evaluated on entry, after its boundary timers are resolved; if either fails, the token gets an
/// incident and no task is created. The boundary timers are scheduled once the task is.
/// </summary>
internal sealed class UserTaskBehavior : IFlowNodeBehavior
{
    public void Enter(RunContext ctx, Token token)
    {
        var task = (UserTask)ctx.NodeOf(token);
        if (BoundaryTimerSupport.Resolve(ctx, token) is not { } boundaries)
        {
            return;
        }

        string? assignee;
        IReadOnlyList<string> candidateGroups;
        var attribute = "assignee";
        try
        {
            assignee = task.Assignee?.EvaluateString(ctx.Evaluation);
            attribute = "candidateGroups";
            candidateGroups = task.CandidateGroups?.EvaluateStringList(ctx.Evaluation) ?? [];
        }
        catch (ExpressionEvaluationException exception)
        {
            ctx.RaiseIncident(
                token,
                IncidentCodes.AssignmentError,
                $"The {attribute} of '{task.Id}' failed: {exception.Message}",
                IncidentResume.Enter);
            return;
        }

        var taskId = ctx.NewId();
        RunContext.WaitFor(token, WaitKind.UserTask, taskId);
        ctx.Emit(new UserTaskCreated(taskId, token.Id, task.Id, assignee, candidateGroups, task.FormKey, ctx.Now));
        BoundaryTimerSupport.Schedule(ctx, token, boundaries);
    }
}
