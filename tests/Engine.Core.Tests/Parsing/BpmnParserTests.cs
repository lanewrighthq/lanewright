using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Core.Timers;
using Engine.Expressions;

namespace Engine.Core.Tests.Parsing;

public class BpmnParserTests
{
    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    private static ProcessDefinition Parse(string xml)
    {
        var result = Parser.Parse(xml);
        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Empty(result.Errors);
        return result.Definition!;
    }

    // Nodes that no flow enters get one from the start event, for documents in which only the nodes matter.
    private static ProcessDefinition ParseBody(string body) => Parse(BpmnXml.WithIncomingFlows(BpmnXml.Wrap(body)));

    private static T Node<T>(ProcessDefinition definition, string id)
        where T : FlowNode => Assert.IsType<T>(definition.Nodes[id]);

    [Fact]
    public void Parses_bpmnjs_fixture()
    {
        var d = Parse(Fixtures.Read("bpmnjs-leave-request.bpmn"));

        Assert.IsType<UserTask>(d.Nodes["managerApproval"]);
        Assert.True(((UserTask)d.Nodes["managerApproval"]).Assignee!.IsExpression);
        Assert.Equal("send-email", ((ServiceTask)d.Nodes["notify"]).HandlerType);
        Assert.NotNull(((ExclusiveGateway)d.Nodes["approved"]).DefaultFlowId);
    }

    [Fact]
    public void Fixture_yields_the_whole_graph_and_nothing_from_the_diagram()
    {
        var d = Parse(Fixtures.Read("bpmnjs-leave-request.bpmn"));

        Assert.Equal("leave-request", d.Key);
        Assert.Equal("Leave request", d.Name);
        Assert.Equal("StartEvent_1", d.NoneStartEventId);
        Assert.Empty(d.TimerStartEvents);
        Assert.Equal<IEnumerable<string>>(
            ["StartEvent_1", "managerApproval", "approved", "rejected", "notify", "done"],
            d.NodesInScope(null).Select(n => n.Id));
        Assert.Equal(6, d.Nodes.Count);
        Assert.All(d.Nodes.Values, n => Assert.Null(n.ScopeId));
        Assert.Equal(5, d.Flows.Count);

        var gateway = Node<ExclusiveGateway>(d, "approved");
        Assert.Equal("approved?", gateway.Name);
        Assert.Equal("Flow_rejected", gateway.DefaultFlowId);
        Assert.Equal<IEnumerable<string>>(["Flow_toDecision"], gateway.Incoming);
        Assert.Equal<IEnumerable<string>>(["Flow_rejected", "Flow_approved"], gateway.Outgoing);

        var flow = d.Flows["Flow_approved"];
        Assert.Equal("approved", flow.SourceId);
        Assert.Equal("notify", flow.TargetId);
        Assert.Equal("approved == true", flow.Condition!.Source);
        Assert.Null(d.Flows["Flow_rejected"].Condition);
    }

    [Fact]
    public void User_task_extension_attributes_are_read()
    {
        var task = Node<UserTask>(
            ParseBody("""
                <startEvent id="s"/>
                <userTask id="t" name="Review" ext:assignee="ali" ext:candidateGroups="${groups}" ext:formKey="leave-form"/>
                """ + BpmnXml.ToEnd("s", "t")),
            "t");

        Assert.Equal("Review", task.Name);
        Assert.False(task.Assignee!.IsExpression);
        Assert.True(task.CandidateGroups!.IsExpression);
        Assert.Equal("leave-form", task.FormKey);
    }

    [Fact]
    public void Blank_extension_attributes_count_as_absent()
    {
        var d = ParseBody("""
            <startEvent id="s"/>
            <userTask id="t" ext:assignee="" ext:candidateGroups="  " ext:formKey=""/>
            <serviceTask id="v" ext:type="x" ext:retries=" "/>
            """ + BpmnXml.ToEnd("s", "t", "v"));

        var task = Node<UserTask>(d, "t");
        Assert.Null(task.Name);
        Assert.Null(task.Assignee);
        Assert.Null(task.CandidateGroups);
        Assert.Null(task.FormKey);
        Assert.Equal(3, Node<ServiceTask>(d, "v").Retries);
    }

    [Theory]
    [InlineData("", 3)]
    [InlineData("ext:retries=\"5\"", 5)]
    [InlineData("ext:retries=\"1\"", 1)]
    [InlineData("ext:retries=\"100\"", 100)]
    public void Service_task_retries_default_to_three(string attribute, int expected)
    {
        var d = ParseBody(
            $"""<startEvent id="s"/><serviceTask id="v" ext:type="send-email" {attribute}/>"""
            + BpmnXml.ToEnd("s", "v"));

        var task = Node<ServiceTask>(d, "v");
        Assert.Equal("send-email", task.HandlerType);
        Assert.Equal(expected, task.Retries);
    }

    [Theory]
    [InlineData("amount &gt; 10")]
    [InlineData("${amount &gt; 10}")]
    public void Condition_is_compiled_with_or_without_a_placeholder(string text)
    {
        var d = ParseBody($"""
            <startEvent id="s"/><endEvent id="e"/>
            <sequenceFlow id="f" sourceRef="s" targetRef="e">
              <conditionExpression xsi:type="tFormalExpression">{text}</conditionExpression>
            </sequenceFlow>
            """);

        Assert.Equal("amount > 10", d.Flows["f"].Condition!.Source);
    }

    [Theory]
    [InlineData("timeDuration", "PT5M", TimerKind.Duration)]
    [InlineData("timeDate", "2026-01-01T00:00:00Z", TimerKind.Date)]
    [InlineData("timeCycle", "R3/PT1H", TimerKind.Cycle)]
    public void Timer_element_decides_the_timer_kind(string element, string text, TimerKind expected)
    {
        var d = ParseBody($"""
            <startEvent id="wait">
              <timerEventDefinition id="td"><{element} xsi:type="tFormalExpression">{text}</{element}></timerEventDefinition>
            </startEvent>
            """ + BpmnXml.ToEnd("wait"));

        Assert.Equal(expected, Node<StartEvent>(d, "wait").Timer!.Kind);
    }

    [Fact]
    public void Surrounding_whitespace_is_trimmed()
    {
        var d = ParseBody("""
            <startEvent id="s"/>
            <userTask id="t" ext:assignee="  ${initiator} " ext:formKey=" form "/>
            <serviceTask id="v" ext:type=" send-email " ext:retries=" 7 "/>
            <intermediateCatchEvent id="wait">
              <timerEventDefinition>
                <timeDuration>
                  PT5M
                </timeDuration>
              </timerEventDefinition>
            </intermediateCatchEvent>
            <sequenceFlow id="f" sourceRef="s" targetRef="t">
              <conditionExpression>
                ${ready}
              </conditionExpression>
            </sequenceFlow>
            """ + BpmnXml.ToEnd("t", "v", "wait"));

        var task = Node<UserTask>(d, "t");
        Assert.True(task.Assignee!.IsExpression);
        Assert.Equal("form", task.FormKey);
        var service = Node<ServiceTask>(d, "v");
        Assert.Equal("send-email", service.HandlerType);
        Assert.Equal(7, service.Retries);
        Assert.False(Node<IntermediateTimerCatchEvent>(d, "wait").Timer.Value.IsExpression);
        Assert.Equal("ready", d.Flows["f"].Condition!.Source);
    }

    [Fact]
    public void Comments_and_cdata_are_part_of_no_value_but_the_text()
    {
        var d = ParseBody("""
            <startEvent id="s"/><endEvent id="e"/>
            <sequenceFlow id="f" sourceRef="s" targetRef="e">
              <conditionExpression><!-- why --><![CDATA[amount > 10]]></conditionExpression>
            </sequenceFlow>
            """);

        Assert.Equal("amount > 10", d.Flows["f"].Condition!.Source);
    }

    [Fact]
    public void An_empty_default_attribute_counts_as_absent()
    {
        var d = ParseBody(
            """<startEvent id="s"/><userTask id="t" default=""/><exclusiveGateway id="g" default=""/>"""
            + BpmnXml.ToEnd("s", "t", "g"));

        Assert.Null(Node<ExclusiveGateway>(d, "g").DefaultFlowId);
    }

    [Fact]
    public void Terminate_end_event_is_flagged()
    {
        var d = ParseBody("""
            <startEvent id="s"/>
            <endEvent id="plain"/>
            <endEvent id="stop"><terminateEventDefinition id="td"/></endEvent>
            """ + BpmnXml.ToEnd("s"));

        Assert.False(Node<EndEvent>(d, "plain").IsTerminate);
        Assert.True(Node<EndEvent>(d, "stop").IsTerminate);
    }

    [Fact]
    public void Parallel_gateway_is_read()
    {
        var d = ParseBody("""<startEvent id="s"/><parallelGateway id="fork"/>""" + BpmnXml.ToEnd("s", "fork"));

        Node<ParallelGateway>(d, "fork");
    }

    [Fact]
    public void Boundary_defaults_to_interrupting()
    {
        var d = ParseBody("""
            <startEvent id="s"/>
            <userTask id="t"/>
            <boundaryEvent id="b" attachedToRef="t">
              <timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>
            </boundaryEvent>
            """ + BpmnXml.ToEnd("s", "t", "b"));

        var boundary = Assert.Single(d.BoundariesOf("t"));
        Assert.Same(d.Nodes["b"], boundary);
        Assert.Equal("t", boundary.AttachedToId);
        Assert.True(boundary.CancelActivity);
        Assert.Equal(TimerKind.Duration, boundary.Timer.Kind);
        Assert.Empty(d.BoundariesOf("s"));
        Assert.Empty(d.BoundariesOf("unknown"));
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData("true", true)]
    [InlineData("1", true)]
    public void Boundary_reads_cancel_activity(string text, bool expected)
    {
        var d = ParseBody($"""
            <startEvent id="s"/>
            <userTask id="t"/>
            <boundaryEvent id="b" attachedToRef="t" cancelActivity="{text}">
              <timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>
            </boundaryEvent>
            """ + BpmnXml.ToEnd("s", "t", "b"));

        Assert.Equal(expected, Assert.Single(d.BoundariesOf("t")).CancelActivity);
    }

    [Fact]
    public void Subprocess_nodes_have_scope()
    {
        var d = ParseBody("""
            <startEvent id="s"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="sp"/>
            <subProcess id="sp">
              <incoming>f1</incoming>
              <startEvent id="inner-start"/>
              <sequenceFlow id="f2" sourceRef="inner-start" targetRef="outer"/>
              <subProcess id="outer">
                <startEvent id="deep-start"/>
                <userTask id="deep-task"/>
                <sequenceFlow id="f4" sourceRef="deep-start" targetRef="deep-task"/>
                <sequenceFlow id="f5" sourceRef="deep-task" targetRef="deep-task"/>
              </subProcess>
              <sequenceFlow id="f6" sourceRef="outer" targetRef="task"/>
              <userTask id="task"/>
              <sequenceFlow id="f7" sourceRef="task" targetRef="task"/>
            </subProcess>
            <sequenceFlow id="f3" sourceRef="sp" targetRef="e"/>
            <endEvent id="e"/>
            """);

        Assert.Equal("sp", d.Nodes["task"].ScopeId);
        Assert.Equal("outer", d.Nodes["deep-task"].ScopeId);
        Assert.Null(d.Nodes["sp"].ScopeId);
        Assert.Equal("inner-start", Node<SubProcess>(d, "sp").StartEventId);
        Assert.Equal("deep-start", Node<SubProcess>(d, "outer").StartEventId);
        Assert.Equal("s", d.NoneStartEventId);
        Assert.Equal<IEnumerable<string>>(["s", "sp", "e"], d.NodesInScope(null).Select(n => n.Id));
        Assert.Equal<IEnumerable<string>>(["inner-start", "outer", "task"], d.NodesInScope("sp").Select(n => n.Id));
        Assert.Equal<IEnumerable<string>>(["deep-start", "deep-task"], d.NodesInScope("outer").Select(n => n.Id));
        Assert.Empty(d.NodesInScope("task"));
        Assert.Equal<IEnumerable<string>>(["f1"], d.Nodes["sp"].Incoming);
        Assert.Equal<IEnumerable<string>>(["f2"], d.Nodes["inner-start"].Outgoing);
    }

    [Fact]
    public void Timer_start_event_listed()
    {
        var d = ParseBody("""
            <startEvent id="nightly">
              <timerEventDefinition><timeCycle>R/P1D</timeCycle></timerEventDefinition>
            </startEvent>
            <startEvent id="manual"/>
            <startEvent id="once">
              <timerEventDefinition><timeDate>2026-01-01T00:00:00Z</timeDate></timerEventDefinition>
            </startEvent>
            """ + BpmnXml.ToEnd("nightly", "manual", "once"));

        Assert.Equal("manual", d.NoneStartEventId);
        Assert.Equal<IEnumerable<string>>(["nightly", "once"], d.TimerStartEvents.Select(e => e.Id));
        Assert.Equal(TimerKind.Cycle, d.TimerStartEvents[0].Timer!.Kind);
        Assert.Null(Node<StartEvent>(d, "manual").Timer);
    }

    [Fact]
    public void Timer_only_process_has_no_none_start_event()
    {
        var d = ParseBody("""
            <startEvent id="nightly">
              <timerEventDefinition><timeCycle>R/P1D</timeCycle></timerEventDefinition>
            </startEvent>
            """ + BpmnXml.ToEnd("nightly"));

        Assert.Null(d.NoneStartEventId);
        Assert.Single(d.TimerStartEvents);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void A_single_process_is_picked_whatever_its_executable_flag(string isExecutable)
    {
        var d = Parse(BpmnXml.Definitions(
            $"""<process id="only" isExecutable="{isExecutable}"><startEvent id="s"/>{BpmnXml.ToEnd("s")}</process>"""));

        Assert.Equal("only", d.Key);
        Assert.Null(d.Name);
    }

    [Fact]
    public void Picks_single_executable_process_in_collaboration()
    {
        var d = Parse(BpmnXml.Definitions($"""
            <collaboration id="c">
              <participant id="pa" processRef="partner"/>
              <participant id="pb" processRef="order"/>
              <messageFlow id="mf" sourceRef="pa" targetRef="pb"/>
            </collaboration>
            <message id="m" name="ping"/>
            <process id="partner" isExecutable="false"><scriptTask id="ignored"/></process>
            <process id="order" name="Order" isExecutable="true"><startEvent id="s"/>{BpmnXml.ToEnd("s")}</process>
            """));

        Assert.Equal("order", d.Key);
        Assert.Equal<IEnumerable<string>>(["s", "end"], d.Nodes.Keys);
    }

    [Fact]
    public void Incoming_outgoing_keep_xml_order()
    {
        // The flows come before their nodes, and neither the ids nor <outgoing> follow the flow order.
        var d = ParseBody("""
            <sequenceFlow id="z" sourceRef="x" targetRef="b"/>
            <sequenceFlow id="a" sourceRef="x" targetRef="c"/>
            <sequenceFlow id="m" sourceRef="x" targetRef="a1"/>
            <sequenceFlow id="in2" sourceRef="b" targetRef="x"/>
            <sequenceFlow id="in1" sourceRef="s" targetRef="x"/>
            <startEvent id="s"/>
            <exclusiveGateway id="x"><outgoing>a</outgoing><outgoing>m</outgoing><outgoing>z</outgoing></exclusiveGateway>
            <userTask id="a1"/>
            <userTask id="b"/>
            <userTask id="c"/>
            <userTask id="a2"/>
            <sequenceFlow id="a1-a2" sourceRef="a1" targetRef="a2"/>
            """ + BpmnXml.ToEnd("a2", "c"));

        Assert.Equal<IEnumerable<string>>(["z", "a", "m"], d.Nodes["x"].Outgoing);
        Assert.Equal<IEnumerable<string>>(["in2", "in1"], d.Nodes["x"].Incoming);
        Assert.Empty(d.Nodes["end"].Outgoing);
    }

    [Fact]
    public void Ignored_and_foreign_elements_are_accepted()
    {
        var d = Parse(BpmnXml.Definitions("""
            <process id="p" xmlns:other="urn:other">
              <documentation>text</documentation>
              <extensionElements><other:anything/></extensionElements>
              <laneSet id="ls"><lane id="l"><flowNodeRef>s</flowNodeRef></lane></laneSet>
              <textAnnotation id="ta"><text>note</text></textAnnotation>
              <association id="as" sourceRef="s" targetRef="ta"/>
              <group id="g" categoryValueRef="cv"/>
              <other:scriptTask id="foreign"/>
              <startEvent id="s">
                <documentation>text</documentation>
                <extensionElements/>
                <other:marker/>
              </startEvent>
              <subProcess id="sp">
                <documentation>text</documentation>
                <extensionElements/>
                <laneSet id="ls2"/>
                <textAnnotation id="ta2"/>
                <association id="as2" sourceRef="sp" targetRef="ta2"/>
                <group id="g2"/>
                <startEvent id="inner"/>
                <endEvent id="inner-end"/>
                <sequenceFlow id="f-inner" sourceRef="inner" targetRef="inner-end"/>
              </subProcess>
              <sequenceFlow id="f-sp" sourceRef="sp" targetRef="sp"/>
              <sequenceFlow id="f" sourceRef="s" targetRef="sp">
                <documentation>text</documentation>
                <extensionElements/>
              </sequenceFlow>
            </process>
            <category id="cat"><categoryValue id="cv" value="v"/></category>
            """));

        Assert.Equal<IEnumerable<string>>(
            ["inner", "inner-end", "s", "sp"], d.Nodes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal<IEnumerable<string>>(["f", "f-inner", "f-sp"], d.Flows.Keys.Order(StringComparer.Ordinal));
    }
}
