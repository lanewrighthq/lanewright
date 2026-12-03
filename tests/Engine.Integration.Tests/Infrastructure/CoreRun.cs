using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;
using Engine.Persistence.Instances;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>Runs the core without a database, to give the store tests results and the commits that store them.</summary>
public sealed class CoreRun
{
    private readonly ProcessExecutor _executor;

    private CoreRun(ProcessDefinition definition)
    {
        Definition = definition;
        _executor = new ProcessExecutor(Time, new GuidV7IdGenerator(Time));
    }

    public ProcessDefinition Definition { get; }

    public FakeTimeProvider Time { get; } = new(RuntimeHarness.StartTime);

    public static CoreRun Parse(string processBody, string processId = "p")
    {
        var parsed = new BpmnParser(new ExpressionCompiler()).Parse(BpmnXml.Wrap(processBody, processId));
        return new CoreRun(parsed.Definition
            ?? throw new InvalidOperationException("The process does not parse: " + string.Join("; ", parsed.Errors)));
    }

    public ExecutionResult Start(Guid instanceId, JsonObject? vars = null, string? businessKey = null) =>
        _executor.Execute(Definition, null, new StartInstance(instanceId, businessKey, vars));

    public ExecutionResult Execute(InstanceState state, EngineCommand command) =>
        _executor.Execute(Definition, state, command);

    public InstanceCommit Commit(string tenantId, Guid definitionId, long expectedVersion, ExecutionResult result) => new()
    {
        TenantId = tenantId,
        InstanceId = result.State.InstanceId,
        DefinitionId = definitionId,
        ExpectedVersion = expectedVersion,
        State = result.State,
        StateJson = InstanceStateSerializer.Serialize(result.State),
        Effects = result.Effects,
        Now = Time.GetUtcNow(),
    };
}
