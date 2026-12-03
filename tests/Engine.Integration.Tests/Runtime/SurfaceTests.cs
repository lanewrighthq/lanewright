using System.Reflection;
using Engine.Runtime;
using Engine.Runtime.Commands;

namespace Engine.Integration.Tests.Runtime;

/// <summary>What Engine.Runtime shows its clients, and what it keeps to the worker (Plan 2 hand-over M13).</summary>
public class SurfaceTests
{
    [Fact]
    public void Runtime_exports_only_the_client_surface()
    {
        var exported = typeof(IProcessEngine).Assembly.GetExportedTypes().Select(t => t.FullName!).Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "Engine.Runtime.CommandResult", "Engine.Runtime.CommandStatus", "Engine.Runtime.Commands.CommandProcessorOptions",
                "Engine.Runtime.Commands.StorableText", "Engine.Runtime.EngineErrorCode", "Engine.Runtime.EngineException",
                "Engine.Runtime.Health.EngineHealthChecksBuilderExtensions", "Engine.Runtime.Health.HealthOptions",
                "Engine.Runtime.History.OutboxOptions", "Engine.Runtime.Hosting.EngineOptions",
                "Engine.Runtime.Hosting.EngineServiceCollectionExtensions", "Engine.Runtime.IProcessEngine",
                "Engine.Runtime.Jobs.IServiceTaskHandler", "Engine.Runtime.Jobs.JobExecutorOptions",
                "Engine.Runtime.Jobs.ServiceTaskContext", "Engine.Runtime.Maintenance.MaintenanceOptions",
                "Engine.Runtime.OptionChecks", "Engine.Runtime.Telemetry.EngineTelemetry",
            ],
            exported);
    }

    [Fact]
    public void StorableText_shows_only_its_check()
    {
        var methods = typeof(StorableText).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);

        Assert.Equal([nameof(StorableText.IsStorable)], methods.Select(method => method.Name));
    }

    [Fact]
    public void A_client_gets_only_applied_or_duplicate() =>
        Assert.Equal([CommandStatus.Applied, CommandStatus.Duplicate], Enum.GetValues<CommandStatus>());

    [Theory]
    [InlineData(nameof(CommandOutcome.Applied), CommandStatus.Applied)]
    [InlineData(nameof(CommandOutcome.Duplicate), CommandStatus.Duplicate)]
    public void Applied_and_duplicate_map_to_the_same_instance_and_status(string outcome, CommandStatus status)
    {
        var id = Guid.NewGuid();

        Assert.Equal(new CommandResult(id, status), new ProcessedCommand(id, Enum.Parse<CommandOutcome>(outcome)).ToClientResult());
    }

    // A client command that changes nothing (an empty variables patch) was accepted: it is applied.
    [Fact]
    public void Unchanged_is_applied_for_a_client()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new CommandResult(id, CommandStatus.Applied), new ProcessedCommand(id, CommandOutcome.Unchanged).ToClientResult());
    }

    [Fact]
    public void JobGone_never_becomes_a_client_result() =>
        Assert.Throws<InvalidOperationException>(
            () => new ProcessedCommand(Guid.NewGuid(), CommandOutcome.JobGone).ToClientResult());
}
