using System.Text.Json.Nodes;

namespace Engine.Core.Execution.Handlers;

/// <summary>Cancels everything the instance is doing and ends it; the reason is kept in the history.</summary>
internal sealed class CancelInstanceHandler : CommandHandler<CancelInstance>
{
    protected override CommandTarget? Resolve(InstanceState state, CancelInstance command) => CommandTarget.Instance;

    protected override void Apply(RunContext ctx, CancelInstance command, CommandTarget target) =>
        ctx.CancelAllAndEnd(InstanceStatus.Cancelled, new JsonObject { ["reason"] = command.Reason });
}
