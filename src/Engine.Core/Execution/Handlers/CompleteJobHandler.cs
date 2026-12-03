using System.Text.Json.Nodes;

namespace Engine.Core.Execution.Handlers;

/// <summary>Takes the variables a job produced and moves its token on.</summary>
internal sealed class CompleteJobHandler : JobCommandHandler<CompleteJob>
{
    protected override Guid JobIdOf(CompleteJob command) => command.JobId;

    protected override JsonObject? VariablesOf(CompleteJob command) => command.Variables;

    protected override void Apply(RunContext ctx, CompleteJob command, CommandTarget target)
    {
        var token = target.TokenIn(ctx.State);
        ctx.MergeVariables(command.Variables, token);
        ctx.Leave(token);
    }
}
