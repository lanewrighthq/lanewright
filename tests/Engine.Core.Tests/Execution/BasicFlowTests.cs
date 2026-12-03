using System.Text;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Core.Tests.Execution;

public class BasicFlowTests
{
    private const string StartToEnd =
        """<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""";

    private static string Condition(string text) =>
        $"""<conditionExpression xsi:type="tFormalExpression">{text}</conditionExpression>""";

    // s splits into e1 .. e{count}.
    private static string SplitToEnds(int count) => """<startEvent id="s"/>""" + string.Concat(
        Enumerable.Range(1, count).Select(i =>
            $"""<sequenceFlow id="f{i}" sourceRef="s" targetRef="e{i}"/><endEvent id="e{i}"/>"""));

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    [Fact]
    public void Start_to_end_completes()
    {
        var h = EngineHarness.FromProcessBody(StartToEnd);

        var r = h.Start();

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Contains(r.Effects, e => e is InstanceEnded { FinalStatus: InstanceStatus.Completed });
        Assert.Equal<IEnumerable<HistoryKind>>(
            [HistoryKind.InstanceStarted, HistoryKind.ElementActivated, HistoryKind.ElementCompleted,
             HistoryKind.ElementActivated, HistoryKind.ElementCompleted, HistoryKind.InstanceEnded],
            r.Effects.OfType<HistoryRecorded>().Select(x => x.Kind));
    }

    [Fact]
    public void Start_to_end_records_elements_time_and_identity()
    {
        var h = EngineHarness.FromProcessBody(StartToEnd);

        var r = h.Start();

        Assert.Equal(
            [(HistoryKind.InstanceStarted, null), (HistoryKind.ElementActivated, "s"),
             (HistoryKind.ElementCompleted, "s"), (HistoryKind.ElementActivated, "e"),
             (HistoryKind.ElementCompleted, "e"), (HistoryKind.InstanceEnded, null)],
            History(r));
        Assert.All(r.Effects.OfType<HistoryRecorded>(), e => Assert.Equal(EngineHarness.StartTime, e.At));
        Assert.Equal(new InstanceEnded(InstanceStatus.Completed, EngineHarness.StartTime), r.Effects[^1]);
        Assert.Equal(EngineHarness.InstanceId, h.State.InstanceId);
        Assert.Equal("p", h.State.DefinitionKey);
        Assert.Empty(h.State.Tokens);
        Assert.Empty(h.State.Scopes);
        Assert.True(r.Changed);
    }

    [Fact]
    public void Start_keeps_business_key_and_variables()
    {
        var h = EngineHarness.FromProcessBody(StartToEnd);

        h.Execute(new StartInstance(EngineHarness.InstanceId, "order-7", new JsonObject { ["amount"] = 5 }));

        Assert.Equal("order-7", h.State.BusinessKey);
        Assert.Equal(5, h.State.Variables["amount"]!.GetValue<int>());
    }

    [Fact]
    public void Implicit_split_from_start()
    {
        var h = EngineHarness.FromProcessBody(SplitToEnds(2));

        var r = h.Start();

        Assert.Equal(InstanceStatus.Completed, h.Status);
        // Tokens run in the order of the outgoing flows in the document.
        Assert.Equal(
            [(HistoryKind.InstanceStarted, null), (HistoryKind.ElementActivated, "s"),
             (HistoryKind.ElementCompleted, "s"), (HistoryKind.ElementActivated, "e1"),
             (HistoryKind.ElementCompleted, "e1"), (HistoryKind.ElementActivated, "e2"),
             (HistoryKind.ElementCompleted, "e2"), (HistoryKind.InstanceEnded, null)],
            History(r));
        Assert.Single(r.Effects, e => e is InstanceEnded);
    }

    [Fact]
    public void Only_flows_whose_condition_holds_are_taken()
    {
        var h = EngineHarness.FromProcessBody($"""
            <startEvent id="s"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="e1">{Condition("amount &gt; 10")}</sequenceFlow>
            <sequenceFlow id="f2" sourceRef="s" targetRef="e2">{Condition("amount &lt; 10")}</sequenceFlow>
            <sequenceFlow id="f3" sourceRef="s" targetRef="e3"/>
            <endEvent id="e1"/><endEvent id="e2"/><endEvent id="e3"/>
            """);

        var r = h.Start(new JsonObject { ["amount"] = 20 });

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Equal<IEnumerable<string?>>(
            ["s", "e1", "e3"],
            r.Effects.OfType<HistoryRecorded>().Where(e => e.Kind == HistoryKind.ElementActivated).Select(e => e.ElementId));
    }

    [Fact]
    public void No_flow_taken_raises_incident_and_waits()
    {
        var h = EngineHarness.FromProcessBody($"""
            <startEvent id="s"/>
            <sequenceFlow id="f" sourceRef="s" targetRef="e">{Condition("amount &gt; 10")}</sequenceFlow>
            <endEvent id="e"/>
            """);

        var r = h.Start(new JsonObject { ["amount"] = 5 });

        var incident = Assert.Single(h.OpenIncidents);
        Assert.Equal(IncidentCodes.NoOutgoingFlowTaken, incident.Code);
        Assert.Equal("s", incident.ElementId);
        Assert.Null(incident.JobId);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal(["s"], h.ActiveElementIds);

        var token = Assert.Single(h.State.Tokens);
        Assert.Equal(WaitKind.Incident, token.Wait);
        Assert.Equal(incident.IncidentId, token.WaitRefId);
        Assert.Equal(
            new IncidentRecord(incident.IncidentId, token.Id, "s", null, incident.Code, incident.Message, IncidentResume.Leave),
            Assert.Single(h.State.Incidents));
        // The node was entered but not left.
        Assert.Equal([(HistoryKind.InstanceStarted, null), (HistoryKind.ElementActivated, "s")], History(r));
    }

    [Theory]
    [InlineData("amount &gt; \"abc\"")]
    [InlineData("missing &gt; 1")]
    [InlineData("amount")]
    public void Condition_that_cannot_be_decided_raises_incident(string condition)
    {
        var h = EngineHarness.FromProcessBody($"""
            <startEvent id="s"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="e1"/>
            <sequenceFlow id="f2" sourceRef="s" targetRef="e2">{Condition(condition)}</sequenceFlow>
            <endEvent id="e1"/><endEvent id="e2"/>
            """);

        h.Start(new JsonObject { ["amount"] = 5 });

        var incident = Assert.Single(h.OpenIncidents);
        Assert.Equal(IncidentCodes.ConditionError, incident.Code);
        Assert.Equal("s", incident.ElementId);
        Assert.Contains("f2", incident.Message, StringComparison.Ordinal);
        Assert.Equal(IncidentResume.Leave, Assert.Single(h.State.Incidents).ResumeAt);
        // No token left the node, not even on the flow without a condition.
        Assert.Equal(["s"], h.ActiveElementIds);
        Assert.Equal(InstanceStatus.Active, h.Status);
    }

    [Fact]
    public void Input_state_is_not_mutated()
    {
        var h = EngineHarness.FromProcessBody($"""
            <startEvent id="s"/>
            <sequenceFlow id="f" sourceRef="s" targetRef="e">{Condition("go")}</sequenceFlow>
            <endEvent id="e"/>
            """);
        var executor = new ProcessExecutor(new FakeTimeProvider(EngineHarness.StartTime), new SequentialIds());
        var variables = new JsonObject { ["go"] = true, ["nested"] = new JsonObject { ["a"] = 1 } };
        var command = new StartInstance(EngineHarness.InstanceId, null, variables);

        var first = executor.Execute(h.Definition, null, command).State;
        var second = executor.Execute(h.Definition, null, command).State;

        // Both runs completed from the same command, and none of them took the command's nodes.
        Assert.Equal(InstanceStatus.Completed, first.Status);
        Assert.Equal(InstanceStatus.Completed, second.Status);
        Assert.Null(variables.Parent);
        Assert.Same(variables, variables["nested"]!.Parent);
        Assert.NotSame(variables, first.Variables);
        Assert.NotSame(first.Variables, second.Variables);
        first.Variables["nested"]!["a"] = 2;
        Assert.Equal(1, second.Variables["nested"]!["a"]!.GetValue<int>());
        Assert.Equal(1, variables["nested"]!["a"]!.GetValue<int>());

        // The same state, run on twice: each run starts from the state as it was given.
        var waiting = executor.Execute(h.Definition, null, command with { Variables = new() { ["go"] = false } }).State;
        var before = Encoding.UTF8.GetString(InstanceStateSerializer.Serialize(waiting));
        var resume = new StandInHandler(new JsonObject { ["go"] = true });
        var run1 = executor.Run(h.Definition, waiting, new FireTimer(Guid.Empty), resume);
        var run2 = executor.Run(h.Definition, waiting, new FireTimer(Guid.Empty), resume);
        Assert.Equal(InstanceStatus.Completed, run1.State.Status);
        Assert.Equal(InstanceStatus.Completed, run2.State.Status);
        Assert.Single(waiting.Tokens);
        Assert.Equal(before, Encoding.UTF8.GetString(InstanceStateSerializer.Serialize(waiting)));

        // A refused command on a state leaves that state as it was.
        Assert.Throws<ExecutionException>(() => executor.Execute(h.Definition, waiting, command));
        Assert.Equal(before, Encoding.UTF8.GetString(InstanceStateSerializer.Serialize(waiting)));
    }

    [Fact]
    public void Starting_twice_throws()
    {
        var h = EngineHarness.FromProcessBody(StartToEnd);
        h.Start();
        var completed = h.State;

        var ex = Assert.Throws<ExecutionException>(() => h.Start());

        Assert.Equal(ExecutionErrorCode.InstanceAlreadyStarted, ex.Code);
        Assert.Same(completed, h.State);
    }

    [Fact]
    public void Command_on_ended_instance_throws_InstanceNotActive()
    {
        var h = EngineHarness.FromProcessBody(StartToEnd);
        h.Start();

        var ex = Assert.Throws<ExecutionException>(() => h.SetVariables(new JsonObject { ["a"] = 1 }));

        Assert.Equal(ExecutionErrorCode.InstanceNotActive, ex.Code);
    }

    [Fact]
    public void Starts_at_the_named_start_event()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/>
            <startEvent id="ts"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></startEvent>
            <sequenceFlow id="tf" sourceRef="ts" targetRef="e"/>
            <endEvent id="e"/>
            """);

        var r = h.Start(startEventId: "ts");

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Equal((HistoryKind.ElementActivated, "ts"), History(r)[1]);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("e")]
    [InlineData("ss")]
    public void Unknown_start_event_throws(string startEventId)
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="sp"/>
            <subProcess id="sp">
              <startEvent id="ss"/><sequenceFlow id="sf" sourceRef="ss" targetRef="se"/><endEvent id="se"/>
            </subProcess>
            <sequenceFlow id="f2" sourceRef="sp" targetRef="e"/><endEvent id="e"/>
            """);

        var ex = Assert.Throws<ExecutionException>(() => h.Start(startEventId: startEventId));

        Assert.Equal(ExecutionErrorCode.UnknownStartEvent, ex.Code);
    }

    [Fact]
    public void Timer_only_process_needs_a_named_start_event()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="ts"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></startEvent>
            <sequenceFlow id="f" sourceRef="ts" targetRef="e"/><endEvent id="e"/>
            """);

        var ex = Assert.Throws<ExecutionException>(() => h.Start());

        Assert.Equal(ExecutionErrorCode.UnknownStartEvent, ex.Code);
    }

    [Fact]
    public void Node_entries_up_to_the_limit_run()
    {
        // The start event and its end events are exactly the limit.
        var h = EngineHarness.FromProcessBody(SplitToEnds(ProcessExecutor.MaxNodeEntriesPerCommand - 1));

        h.Start();

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Too_many_node_entries_stop_the_run_with_incidents()
    {
        // a500 would be entry 1001; b500 is still waiting in the queue.
        var h = EngineHarness.FromProcessBody(BpmnXml.TwoLongChains());

        var r = h.Start();

        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal(["a500", "b500"], h.ActiveElementIds);
        Assert.All(h.OpenIncidents, i => Assert.Equal(IncidentCodes.LoopLimitExceeded, i.Code));
        Assert.Equal<IEnumerable<string>>(["a500", "b500"], h.OpenIncidents.Select(i => i.ElementId));
        Assert.All(h.State.Tokens, t => Assert.Equal(WaitKind.Incident, t.Wait));
        // Those tokens never entered their nodes, so a retry enters them.
        Assert.All(h.State.Incidents, i => Assert.Equal(IncidentResume.Enter, i.ResumeAt));
        // What ran before the limit is kept: s, fork and a1 .. b499 were entered, the rest were not.
        Assert.Equal(
            ProcessExecutor.MaxNodeEntriesPerCommand,
            r.Effects.OfType<HistoryRecorded>().Count(e => e.Kind == HistoryKind.ElementActivated));
        Assert.DoesNotContain(r.Effects, e => e is InstanceEnded);
    }

    [Fact]
    public void Harness_loads_fixtures_and_lists_why_a_process_cannot_deploy()
    {
        Assert.Equal("leave-request", EngineHarness.FromFixture("bpmnjs-leave-request.bpmn").Definition.Key);

        var ex = Assert.Throws<InvalidOperationException>(
            () => EngineHarness.FromProcessBody("""<startEvent id="s"/><userTask id="t"/>"""));

        Assert.Contains("NoOutgoingFlow", ex.Message, StringComparison.Ordinal);
    }
}
