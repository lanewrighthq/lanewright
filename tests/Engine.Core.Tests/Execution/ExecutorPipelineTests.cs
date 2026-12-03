using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Core.Tests.Execution;

/// <summary>
/// A stand-in for the command handlers later tasks add, run through <see cref="ProcessExecutor.Run"/>. A
/// <see cref="FireTimer"/> for <see cref="UnknownJob"/> is unknown, one for <see cref="StaleJob"/> is stale, any
/// other merges the variables and moves on the token that has an incident.
/// </summary>
internal sealed class StandInHandler(JsonObject? variables = null) : ICommandHandler
{
    public static readonly Guid StaleJob = new("00000000-0000-0000-0000-0000000000e1");
    public static readonly Guid UnknownJob = new("00000000-0000-0000-0000-0000000000e2");

    public bool IgnoredOnceEnded => false;

    public CommandTarget? Resolve(InstanceState state, EngineCommand command)
    {
        var jobId = ((FireTimer)command).JobId;
        if (jobId == UnknownJob)
        {
            throw new ExecutionException(ExecutionErrorCode.IncidentNotFound, "No such incident.");
        }

        return jobId == StaleJob ? null : new CommandTarget(state.Tokens.FindIndex(t => t.Wait == WaitKind.Incident));
    }

    public void Apply(RunContext ctx, EngineCommand command, CommandTarget target)
    {
        ctx.MergeVariables(variables, null);
        ctx.Leave(target.TokenIn(ctx.State));
    }
}

public class ExecutorPipelineTests
{
    // s -(f: go)-> e
    private static readonly ProcessDefinition Definition = EngineHarness.FromProcessBody("""
        <startEvent id="s"/>
        <sequenceFlow id="f" sourceRef="s" targetRef="e"><conditionExpression>go</conditionExpression></sequenceFlow>
        <endEvent id="e"/>
        """).Definition;

    private readonly ProcessExecutor _executor = new(new FakeTimeProvider(EngineHarness.StartTime), new SequentialIds());

    // Stopped on s with a NoOutgoingFlowTaken incident.
    private InstanceState Waiting() => _executor.Execute(
        Definition, null, new StartInstance(EngineHarness.InstanceId, null, new JsonObject { ["go"] = false })).State;

    private static byte[] Bytes(InstanceState state) => InstanceStateSerializer.Serialize(state);

    [Fact]
    public void Stale_command_returns_the_input_state_without_effects()
    {
        var waiting = Waiting();

        var r = _executor.Run(Definition, waiting, new FireTimer(StandInHandler.StaleJob), new StandInHandler());

        Assert.Same(waiting, r.State);
        Assert.Empty(r.Effects);
        Assert.False(r.Changed);
    }

    [Fact]
    public void Unknown_target_throws_and_leaves_the_state()
    {
        var waiting = Waiting();
        var before = Bytes(waiting);

        var ex = Assert.Throws<ExecutionException>(
            () => _executor.Run(Definition, waiting, new FireTimer(StandInHandler.UnknownJob), new StandInHandler()));

        Assert.Equal(ExecutionErrorCode.IncidentNotFound, ex.Code);
        Assert.Equal(before, Bytes(waiting));
    }

    [Fact]
    public void Resolved_command_runs_on_a_copy()
    {
        var waiting = Waiting();

        var r = _executor.Run(
            Definition, waiting, new FireTimer(Guid.Empty), new StandInHandler(new JsonObject { ["go"] = true }));

        Assert.NotSame(waiting, r.State);
        Assert.Equal(InstanceStatus.Completed, r.State.Status);
        Assert.Equal(InstanceStatus.Active, waiting.Status);
        Assert.Contains(r.Effects, e => e is HistoryRecorded { Kind: HistoryKind.VariablesChanged });
    }

    [Fact]
    public void State_of_another_process_is_rejected()
    {
        var waiting = Waiting();
        var other = new BpmnParser(new ExpressionCompiler()).Parse(BpmnXml.Wrap(
            """<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""",
            processId: "q")).Definition!;

        var ex = Assert.Throws<ArgumentException>(
            () => _executor.Execute(other, waiting, new SetVariables(new JsonObject { ["go"] = true })));

        Assert.Equal("state", ex.ParamName);
    }
}
