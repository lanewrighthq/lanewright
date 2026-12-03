namespace Engine.Core.Execution.Handlers;

/// <summary>Takes the variables a user task was completed with and moves its token on.</summary>
internal sealed class CompleteUserTaskHandler : CommandHandler<CompleteUserTask>
{
    // A task is open exactly as long as a token waits for it. A completed one is gone for good, so unlike a
    // job there is no stale case: completing it again is an error the client should see.
    protected override CommandTarget? Resolve(InstanceState state, CompleteUserTask command)
    {
        var index = state.Tokens.FindIndex(
            token => token.Wait == WaitKind.UserTask && token.WaitRefId == command.TaskId);
        if (index < 0)
        {
            throw new ExecutionException(
                ExecutionErrorCode.TaskNotFound, $"Instance {state.InstanceId} has no open user task {command.TaskId}.");
        }

        IncomingVariables.Validate(command.Variables);
        return new CommandTarget(index);
    }

    protected override void Apply(RunContext ctx, CompleteUserTask command, CommandTarget target)
    {
        var token = target.TokenIn(ctx.State);
        ctx.MergeVariables(command.Variables, token);
        ctx.Emit(new UserTaskCompleted(command.TaskId, command.CompletedBy));
        ctx.Leave(token);
    }
}
