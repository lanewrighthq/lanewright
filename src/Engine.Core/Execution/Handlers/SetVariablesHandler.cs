namespace Engine.Core.Execution.Handlers;

/// <summary>Merges variables into the instance; no token moves.</summary>
internal sealed class SetVariablesHandler : CommandHandler<SetVariables>
{
    protected override CommandTarget? Resolve(InstanceState state, SetVariables command)
    {
        IncomingVariables.Validate(command.Variables);
        return CommandTarget.Instance;
    }

    protected override void Apply(RunContext ctx, SetVariables command, CommandTarget target) =>
        ctx.MergeVariables(command.Variables, null);
}
