using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;

namespace Engine.Core.Tests.Parsing;

/// <summary>
/// The deploy rules, one code at a time. Apart from the problem named, each document is valid, so no
/// other code may appear: one mistake must not be reported again as something else.
/// </summary>
public class ValidationTests
{
    /// <summary>A start event that leads to an end event; the ids are not used by the cases.</summary>
    private const string Valid = """
        <startEvent id="s0"/><endEvent id="e0"/><sequenceFlow id="f0" sourceRef="s0" targetRef="e0"/>
        """;

    private const string Hourly = "<timerEventDefinition><timeCycle>R/PT1H</timeCycle></timerEventDefinition>";

    private const string InAnHour =
        "<timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>";

    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    private static IReadOnlyList<ParseError> AssertOnly(ParseResult result, string code, string? elementId)
    {
        var listed = string.Join("\n", result.Errors);
        Assert.False(result.Success);
        Assert.Null(result.Definition);
        Assert.True(result.Errors.All(e => e.Code == code), $"Only {code} was expected:\n{listed}");
        Assert.True(result.Errors.Any(e => e.ElementId == elementId), $"No {code} for '{elementId}':\n{listed}");
        return result.Errors;
    }

    // Each node gets an incoming flow if it has none, so that only the rule a case is about can fail; the
    // cases about incoming flows themselves parse as written (ParseAsWritten).
    private static ParseResult ParseBeside(string body) =>
        Parser.Parse(BpmnXml.WithIncomingFlows(BpmnXml.Wrap(Valid + body)));

    private static ParseResult ParseAsWritten(string body) => Parser.Parse(BpmnXml.Wrap(Valid + body));

    private static void AssertValid(string body)
    {
        var result = ParseBeside(body);

        Assert.True(result.Success, string.Join("\n", result.Errors));
    }

    [Theory]
    [InlineData("not xml")]
    [InlineData("<!DOCTYPE definitions><definitions/>")]
    public void Invalid_xml(string xml) => AssertOnly(Parser.Parse(xml), ParseErrorCodes.InvalidXml, null);

    [Theory]
    [InlineData("")]
    [InlineData("""<collaboration id="c"><participant id="pa"/></collaboration>""")]
    public void No_process(string content) =>
        AssertOnly(Parser.Parse(BpmnXml.Definitions(content)), ParseErrorCodes.NoProcess, null);

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void Ambiguous_process(string isExecutable) => AssertOnly(
        Parser.Parse(BpmnXml.Definitions(
            $"""<process id="a" isExecutable="{isExecutable}"/><process id="b" isExecutable="{isExecutable}"/>""")),
        ParseErrorCodes.AmbiguousProcess,
        null);

    [Theory]
    // Every row is the whole of what is added to a valid process.
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<scriptTask id="x"/>""")]
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<inclusiveGateway id="x"/>""")]
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<callActivity id="x"/>""")]
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<endEvent id="x"><messageEventDefinition/></endEvent>""")]
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<userTask id="x"><multiInstanceLoopCharacteristics/></userTask><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    // A flow to or from an unsupported element is not dangling: the element is there.
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<userTask id="t"/><scriptTask id="x"/><sequenceFlow id="f1" sourceRef="t" targetRef="x"/><sequenceFlow id="f2" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", $$"""<scriptTask id="x"/><boundaryEvent id="b" attachedToRef="x">{{InAnHour}}</boundaryEvent><sequenceFlow id="f" sourceRef="b" targetRef="e0"/>""")]
    // An event sub-process is not told to add a flow, which BPMN would not let it have.
    [InlineData(ParseErrorCodes.UnsupportedElement, "x", """<subProcess id="x" triggeredByEvent="true"><startEvent id="a"/><endEvent id="ie"/><sequenceFlow id="f" sourceRef="a" targetRef="ie"/></subProcess>""")]
    [InlineData(ParseErrorCodes.DuplicateId, "x", """<endEvent id="x"/><endEvent id="x"/>""")]
    [InlineData(ParseErrorCodes.MissingStartEvent, "sp", """<subProcess id="sp"/><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.MultipleNoneStartEvents, "p", """<startEvent id="s1"/><sequenceFlow id="f" sourceRef="s1" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.UnsupportedElement, "b", $$"""<subProcess id="sp"><startEvent id="a"/><startEvent id="b">{{InAnHour}}</startEvent><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="ie"/><sequenceFlow id="f2" sourceRef="b" targetRef="ie"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    // Dangling: no such source, no such target, an end that is not named, or one that is not a node.
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<sequenceFlow id="x" sourceRef="nowhere" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="nowhere"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<userTask id="t"/><sequenceFlow id="x" sourceRef="t"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<sequenceFlow id="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="f0"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<userTask id="t"/><textAnnotation id="note"/><sequenceFlow id="x" sourceRef="t" targetRef="note"/>""")]
    // Dangling: into a sub-process, out of one, or drawn in another scope than both its ends.
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<userTask id="t"/><subProcess id="sp"><startEvent id="a"/><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="ie"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/><sequenceFlow id="x" sourceRef="t" targetRef="ie"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<subProcess id="sp"><startEvent id="a"/><sequenceFlow id="x" sourceRef="a" targetRef="e0"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<userTask id="t"/><subProcess id="sp"><startEvent id="a"/><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="ie"/><sequenceFlow id="x" sourceRef="t" targetRef="e0"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", """<userTask id="x"/>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", """<startEvent id="x"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></startEvent>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", """<exclusiveGateway id="x"/>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", """<parallelGateway id="x"/>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", $$"""<intermediateCatchEvent id="x">{{InAnHour}}</intermediateCatchEvent>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", $$"""<userTask id="t"/><sequenceFlow id="f" sourceRef="t" targetRef="e0"/><boundaryEvent id="x" attachedToRef="t">{{InAnHour}}</boundaryEvent>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", """<subProcess id="x"><startEvent id="a"/><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="ie"/></subProcess>""")]
    [InlineData(ParseErrorCodes.NoOutgoingFlow, "x", """<subProcess id="sp"><startEvent id="a"/><userTask id="x"/><sequenceFlow id="f1" sourceRef="a" targetRef="x"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.MissingHandlerType, "x", """<serviceTask id="x"/><sequenceFlow id="f1" sourceRef="x" targetRef="e0"/>""")]
    // What cannot be built is still there: nothing that refers to it is wrong.
    [InlineData(ParseErrorCodes.MissingHandlerType, "x", $$"""<userTask id="t"/><serviceTask id="x"/><sequenceFlow id="f1" sourceRef="t" targetRef="x"/><sequenceFlow id="f2" sourceRef="x" targetRef="e0"/><boundaryEvent id="b" attachedToRef="x">{{InAnHour}}</boundaryEvent><sequenceFlow id="f3" sourceRef="b" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidExpression, "x", """<userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="e0"><conditionExpression>a &gt;</conditionExpression></sequenceFlow>""")]
    [InlineData(ParseErrorCodes.InvalidExpression, "x", """<userTask id="x" ext:assignee="${1 +}"/><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidTimer, "x", """<intermediateCatchEvent id="x"><timerEventDefinition><timeDuration>soon</timeDuration></timerEventDefinition></intermediateCatchEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidTimer, "x", $$"""<intermediateCatchEvent id="x">{{Hourly}}</intermediateCatchEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidTimer, "x", """<intermediateCatchEvent id="x"><timerEventDefinition><timeCycle>${cycle}</timeCycle></timerEventDefinition></intermediateCatchEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidTimer, "x", $$"""<userTask id="t"/><sequenceFlow id="f1" sourceRef="t" targetRef="e0"/><boundaryEvent id="x" attachedToRef="t">{{Hourly}}</boundaryEvent><sequenceFlow id="f2" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidTimer, "x", $$"""<userTask id="t"/><sequenceFlow id="f1" sourceRef="t" targetRef="e0"/><boundaryEvent id="x" attachedToRef="t" cancelActivity="true">{{Hourly}}</boundaryEvent><sequenceFlow id="f2" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidDefaultFlow, "x", """<exclusiveGateway id="x" default="nowhere"/><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    // A flow of another node, here one that leads to the gateway.
    [InlineData(ParseErrorCodes.InvalidDefaultFlow, "x", """<userTask id="t"/><exclusiveGateway id="x" default="in"/><sequenceFlow id="in" sourceRef="t" targetRef="x"/><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidDefaultFlow, "x", """<userTask id="x" default="f"/><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.ConditionOnParallelGateway, "x", """<parallelGateway id="g"/><sequenceFlow id="x" sourceRef="g" targetRef="e0"><conditionExpression>true</conditionExpression></sequenceFlow>""")]
    [InlineData(ParseErrorCodes.InvalidBoundaryAttachment, "x", $$"""<boundaryEvent id="x">{{InAnHour}}</boundaryEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidBoundaryAttachment, "x", $$"""<boundaryEvent id="x" attachedToRef="nowhere">{{InAnHour}}</boundaryEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidBoundaryAttachment, "x", $$"""<boundaryEvent id="x" attachedToRef="s0">{{InAnHour}}</boundaryEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidBoundaryAttachment, "x", $$"""<exclusiveGateway id="g"/><sequenceFlow id="f1" sourceRef="g" targetRef="e0"/><boundaryEvent id="x" attachedToRef="g">{{InAnHour}}</boundaryEvent><sequenceFlow id="f2" sourceRef="x" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidBoundaryAttachment, "x", $$"""<boundaryEvent id="x" attachedToRef="f0">{{InAnHour}}</boundaryEvent><sequenceFlow id="f" sourceRef="x" targetRef="e0"/>""")]
    // The activity is inside a sub-process, the event outside it.
    [InlineData(ParseErrorCodes.InvalidBoundaryAttachment, "x", $$"""<subProcess id="sp"><startEvent id="a"/><userTask id="t"/><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="t"/><sequenceFlow id="f2" sourceRef="t" targetRef="ie"/></subProcess><sequenceFlow id="f3" sourceRef="sp" targetRef="e0"/><boundaryEvent id="x" attachedToRef="t">{{InAnHour}}</boundaryEvent><sequenceFlow id="f4" sourceRef="x" targetRef="e0"/>""")]
    // Nothing may lead into a start or boundary event, and nothing may leave an end event.
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", """<userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="s0"/>""")]
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", $$"""<startEvent id="timed">{{InAnHour}}</startEvent><sequenceFlow id="f" sourceRef="timed" targetRef="e0"/><userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="timed"/>""")]
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", $$"""<userTask id="t"/><sequenceFlow id="f1" sourceRef="t" targetRef="e0"/><boundaryEvent id="b" attachedToRef="t">{{InAnHour}}</boundaryEvent><sequenceFlow id="f2" sourceRef="b" targetRef="e0"/><sequenceFlow id="x" sourceRef="t" targetRef="b"/>""")]
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", """<sequenceFlow id="x" sourceRef="e0" targetRef="e0"/>""")]
    // The same inside a sub-process.
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", """<subProcess id="sp"><startEvent id="a"/><userTask id="t"/><sequenceFlow id="f1" sourceRef="a" targetRef="t"/><sequenceFlow id="x" sourceRef="t" targetRef="a"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", """<subProcess id="sp"><startEvent id="a"/><endEvent id="ie"/><userTask id="t"/><sequenceFlow id="f1" sourceRef="a" targetRef="ie"/><sequenceFlow id="f2" sourceRef="t" targetRef="ie"/><sequenceFlow id="x" sourceRef="ie" targetRef="t"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/>""")]
    // A flow with a forbidden end is still the outgoing flow of its source: only the flow is wrong.
    [InlineData(ParseErrorCodes.InvalidFlowConnection, "x", """<userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="s0"><conditionExpression>true</conditionExpression></sequenceFlow>""")]
    // An end that is already dangling is reported only as that.
    [InlineData(ParseErrorCodes.DanglingFlow, "x", """<subProcess id="sp"><startEvent id="a"/><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="ie"/></subProcess><sequenceFlow id="f" sourceRef="sp" targetRef="e0"/><userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="a"/>""")]
    public void A_broken_rule_is_reported_under_its_code(string code, string elementId, string body) =>
        Assert.Single(AssertOnly(ParseBeside(body), code, elementId));

    [Theory]
    [InlineData("""<userTask id="t"/>""")]
    [InlineData("""<subProcess id="sp"><userTask id="t"/></subProcess>""")]
    public void Missing_start_event_in_the_process(string body) => Assert.Contains(
        Parser.Parse(BpmnXml.Wrap(body)).Errors,
        e => e.Code == ParseErrorCodes.MissingStartEvent && e.ElementId == "p");

    [Theory]
    [InlineData("""<sequenceFlow id="x" sourceRef="nowhere" targetRef="e0"/>""", "'sourceRef'", "'nowhere'")]
    [InlineData("""<userTask id="t"/><sequenceFlow id="x" sourceRef="t" targetRef="gone"/>""", "'targetRef'", "'gone'")]
    public void A_dangling_flow_names_the_attribute_and_the_reference(string body, string attribute, string reference)
    {
        var error = Assert.Single(AssertOnly(ParseBeside(body), ParseErrorCodes.DanglingFlow, "x"));

        Assert.Contains(attribute, error.Message, StringComparison.Ordinal);
        Assert.Contains(reference, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_flow_that_dangles_at_both_ends_is_reported_for_each() => Assert.Equal(
        2,
        AssertOnly(
            ParseBeside("""<sequenceFlow id="x" sourceRef="a" targetRef="b"/>"""),
            ParseErrorCodes.DanglingFlow,
            "x").Count);

    [Theory]
    [InlineData("""<exclusiveGateway id="g" default="f"/><sequenceFlow id="f" sourceRef="g" targetRef="e0"/>""")]
    // A parallel gateway may be reached over a conditional flow; only what leaves it is unconditional.
    [InlineData("""<userTask id="t"/><parallelGateway id="g"/><sequenceFlow id="in" sourceRef="t" targetRef="g"><conditionExpression>true</conditionExpression></sequenceFlow><sequenceFlow id="f" sourceRef="g" targetRef="e0"/>""")]
    [InlineData($$"""<userTask id="t"/><sequenceFlow id="f1" sourceRef="t" targetRef="e0"/><boundaryEvent id="b" attachedToRef="t" cancelActivity="false">{{Hourly}}</boundaryEvent><sequenceFlow id="f2" sourceRef="b" targetRef="e0"/>""")]
    [InlineData($$"""<startEvent id="timed">{{Hourly}}</startEvent><sequenceFlow id="f" sourceRef="timed" targetRef="e0"/>""")]
    // Attached to a sub-process, and both inside one.
    [InlineData($$"""<subProcess id="sp"><startEvent id="a"/><serviceTask id="v" ext:type="h"/><endEvent id="ie"/><sequenceFlow id="f1" sourceRef="a" targetRef="v"/><sequenceFlow id="f2" sourceRef="v" targetRef="ie"/><boundaryEvent id="ib" attachedToRef="v">{{InAnHour}}</boundaryEvent><sequenceFlow id="f3" sourceRef="ib" targetRef="ie"/></subProcess><sequenceFlow id="f4" sourceRef="sp" targetRef="e0"/><boundaryEvent id="b" attachedToRef="sp">{{InAnHour}}</boundaryEvent><sequenceFlow id="f5" sourceRef="b" targetRef="e0"/>""")]
    public void What_the_rules_allow_is_accepted(string body) => AssertValid(body);

    [Theory]
    [InlineData("""<userTask id="t"/><sequenceFlow id="f" sourceRef="t" targetRef="s0"/>""", "sequenceFlow 'f' targets start event 's0'")]
    [InlineData($$"""<userTask id="t"/><sequenceFlow id="f1" sourceRef="t" targetRef="e0"/><boundaryEvent id="b" attachedToRef="t">{{InAnHour}}</boundaryEvent><sequenceFlow id="f2" sourceRef="b" targetRef="e0"/><sequenceFlow id="f" sourceRef="t" targetRef="b"/>""", "sequenceFlow 'f' targets boundary event 'b'")]
    [InlineData("""<sequenceFlow id="f" sourceRef="e0" targetRef="e0"/>""", "sequenceFlow 'f' leaves end event 'e0'")]
    public void A_forbidden_connection_names_the_offending_end(string body, string message) => Assert.Equal(
        message,
        Assert.Single(AssertOnly(ParseBeside(body), ParseErrorCodes.InvalidFlowConnection, "f")).Message);

    [Fact]
    public void A_flow_from_an_end_event_into_a_start_event_is_reported_for_each_end() => Assert.Equal(
        2,
        AssertOnly(
            ParseBeside("""<sequenceFlow id="x" sourceRef="e0" targetRef="s0"/>"""),
            ParseErrorCodes.InvalidFlowConnection,
            "x").Count);

    // Start to task, into and out of a sub-process with its own start and end, boundary to task, task to end.
    [Fact]
    public void Every_kind_of_legal_connection_is_accepted()
    {
        var result = Parser.Parse(BpmnXml.Wrap($$"""
            <startEvent id="s"/><userTask id="t"/>
            <subProcess id="sp">
              <startEvent id="a"/><userTask id="it"/><endEvent id="ie"/>
              <sequenceFlow id="i1" sourceRef="a" targetRef="it"/>
              <sequenceFlow id="i2" sourceRef="it" targetRef="ie"/>
            </subProcess>
            <boundaryEvent id="b" attachedToRef="sp">{{InAnHour}}</boundaryEvent>
            <userTask id="late"/><endEvent id="e"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="sp"/>
            <sequenceFlow id="f3" sourceRef="sp" targetRef="e"/>
            <sequenceFlow id="f4" sourceRef="b" targetRef="late"/>
            <sequenceFlow id="f5" sourceRef="late" targetRef="e"/>
            """));

        Assert.True(result.Success, string.Join("\n", result.Errors));
    }

    // Nothing inside is looked at: the start events it would not be allowed elsewhere, a node without an
    // outgoing flow, an unsupported element and ids that repeat among themselves.
    [Theory]
    [InlineData("subProcess triggeredByEvent=\"true\"", "subProcess", "<timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>")]
    [InlineData("subProcess triggeredByEvent=\"true\"", "subProcess", "<messageEventDefinition/>")]
    [InlineData("transaction", "transaction", "")]
    [InlineData("adHocSubProcess", "adHocSubProcess", "")]
    public void An_unsupported_container_is_one_error_whatever_is_in_it(string open, string close, string trigger)
    {
        var errors = AssertOnly(
            ParseBeside($"""
                <{open} id="x">
                  <startEvent id="a">{trigger}</startEvent>
                  <userTask id="stuck"/><scriptTask id="script"/><userTask id="twice"/><userTask id="twice"/>
                  <sequenceFlow id="i1" sourceRef="a" targetRef="nowhere"/>
                  <subProcess id="deeper"><userTask/></subProcess>
                </{close}>
                """),
            ParseErrorCodes.UnsupportedElement,
            "x");

        Assert.Single(errors);
    }

    // Whether the other use of the id comes before the container or after it.
    [Theory]
    [InlineData("subProcess triggeredByEvent=\"true\"", "subProcess", true)]
    [InlineData("subProcess triggeredByEvent=\"true\"", "subProcess", false)]
    [InlineData("transaction", "transaction", true)]
    [InlineData("transaction", "transaction", false)]
    public void An_id_inside_an_unsupported_container_is_still_taken(string open, string close, bool containerFirst)
    {
        var container = $"""<{open} id="x"><startEvent id="a"/><subProcess id="deeper"><userTask id="taken"/></subProcess></{close}>""";
        const string outer = """<endEvent id="taken"/>""";

        var result = ParseBeside(containerFirst ? container + outer : outer + container);

        Assert.Equal<IEnumerable<(string, string?)>>(
            [(ParseErrorCodes.DuplicateId, "taken"), (ParseErrorCodes.UnsupportedElement, "x")],
            result.Errors.Select(e => (e.Code, e.ElementId)).Order());
    }

    // Two uses outside the container and one inside are still one duplicated id.
    [Fact]
    public void A_duplicated_id_is_reported_once_even_if_a_container_has_it_too() => Assert.Single(
        ParseBeside("""<endEvent id="taken"/><endEvent id="taken"/><transaction id="x"><userTask id="taken"/></transaction>""")
            .Errors,
        e => e.Code == ParseErrorCodes.DuplicateId);

    [Fact]
    public void Collects_all_errors()
    {
        var r = Parser.Parse(BpmnXml.Wrap("""<startEvent id="s"/><scriptTask id="x"/><serviceTask id="y"/>"""));

        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Code == "UnsupportedElement" && e.ElementId == "x");
        Assert.Contains(r.Errors, e => e.Code == "MissingHandlerType" && e.ElementId == "y");
        Assert.Contains(r.Errors, e => e.Code == "NoOutgoingFlow" && e.ElementId == "s");
    }

    [Fact]
    public void Rejects_dtd() => Assert.Equal(
        "InvalidXml",
        Parser.Parse("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>").Errors.Single().Code);

    // A node with this markup between s0 and e0, so that it has an incoming and an outgoing flow.
    private static string Between(string node, string id) =>
        $"""<sequenceFlow id="in_{id}" sourceRef="s0" targetRef="{id}"/>{node}<sequenceFlow id="out_{id}" sourceRef="{id}" targetRef="e0"/>""";

    [Theory]
    // M1: an expression is a whole value; anything else with "${" in it would be silently literal.
    [InlineData(ParseErrorCodes.InvalidExpression, "t", """<userTask id="t" ext:assignee="user-${initiator}"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidExpression, "t", """<userTask id="t" ext:candidateGroups="hr,${dept}"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidExpression, "t", """<userTask id="t" ext:assignee="${initiator"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidExpression, "t", """<intermediateCatchEvent id="t"><timerEventDefinition><timeDuration>PT${n}M</timeDuration></timerEventDefinition></intermediateCatchEvent>""", true)]
    // M2: attributes in the engine's namespace that the element does not have.
    [InlineData(ParseErrorCodes.InvalidAttribute, "t", """<userTask id="t" ext:asignee="ali"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidAttribute, "t", """<userTask id="t" ext:type="send-email"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidAttribute, "t", """<serviceTask id="t" ext:type="send-email" ext:assignee="ali"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidAttribute, "t", """<exclusiveGateway id="t" ext:formKey="f"/>""", true)]
    // M3: retries are a count of tries, from 1 to 100.
    [InlineData(ParseErrorCodes.InvalidAttribute, "t", """<serviceTask id="t" ext:type="send-email" ext:retries="0"/>""", true)]
    [InlineData(ParseErrorCodes.InvalidAttribute, "t", """<serviceTask id="t" ext:type="send-email" ext:retries="101"/>""", true)]
    // M8: only start and boundary events may be without an incoming flow. (wire: put the node between s0 and e0.)
    [InlineData(ParseErrorCodes.NoIncomingFlow, "t", """<userTask id="t"/><sequenceFlow id="out_t" sourceRef="t" targetRef="e0"/>""", false)]
    [InlineData(ParseErrorCodes.NoIncomingFlow, "t", """<endEvent id="t"/>""", false)]
    [InlineData(ParseErrorCodes.NoIncomingFlow, "t", """<exclusiveGateway id="t"/><sequenceFlow id="out_t" sourceRef="t" targetRef="e0"/>""", false)]
    [InlineData(ParseErrorCodes.NoIncomingFlow, "t", """<subProcess id="t"><startEvent id="ss"/><sequenceFlow id="i" sourceRef="ss" targetRef="se"/><endEvent id="se"/></subProcess><sequenceFlow id="out_t" sourceRef="t" targetRef="e0"/>""", false)]
    [InlineData(ParseErrorCodes.NoIncomingFlow, "se", """<sequenceFlow id="in_sp" sourceRef="s0" targetRef="sp"/><subProcess id="sp"><startEvent id="ss"/><sequenceFlow id="i" sourceRef="ss" targetRef="ie"/><endEvent id="ie"/><endEvent id="se"/></subProcess><sequenceFlow id="out_sp" sourceRef="sp" targetRef="e0"/>""", false)]
    public void A_stricter_rule_is_reported_under_its_code(string code, string elementId, string body, bool wire) =>
        Assert.Single(AssertOnly(ParseAsWritten(wire ? Between(body, "t") : body), code, elementId));

    [Fact]
    public void An_expression_on_a_timer_start_event_is_rejected()
    {
        // M4: no instance, and so no variable, exists when the runtime schedules a timer start.
        var result = Parser.Parse(BpmnXml.Wrap(Valid + """
            <startEvent id="ts"><timerEventDefinition><timeDuration>${wait}</timeDuration></timerEventDefinition></startEvent>
            <sequenceFlow id="tf" sourceRef="ts" targetRef="e0"/>
            """));

        Assert.Single(AssertOnly(result, ParseErrorCodes.InvalidTimer, "ts"));
    }

    [Theory]
    [InlineData("""<userTask id="t" ext:assignee="$initiator" ext:candidateGroups="hr,it" ext:formKey="f"/>""")]
    [InlineData("""<userTask id="t" ext:assignee="${initiator}" ext:candidateGroups="${groups}"/>""")]
    [InlineData("""<serviceTask id="t" ext:type="send-email" ext:retries="1"/>""")]
    [InlineData("""<serviceTask id="t" ext:type="send-email" ext:retries="100"/>""")]
    [InlineData("""<userTask id="t" other:assignee="x" xmlns:other="urn:other"/>""")]
    [InlineData("""<intermediateCatchEvent id="t"><timerEventDefinition><timeDuration>${wait}</timeDuration></timerEventDefinition></intermediateCatchEvent>""")]
    public void Values_within_the_stricter_rules_are_accepted(string node) => AssertValid(Between(node, "t"));

    [Fact]
    public void A_literal_timer_on_a_start_event_is_accepted() => AssertValid("""
        <startEvent id="ts"><timerEventDefinition><timeCycle>R/PT1H</timeCycle></timerEventDefinition></startEvent>
        <sequenceFlow id="tf" sourceRef="ts" targetRef="e0"/>
        """);

    [Fact]
    public void Ext_attribute_on_unsupported_element_reports_only_UnsupportedElement()
    {
        var result = Parser.Parse(BpmnXml.Wrap("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
            <scriptTask id="x" ext:type="a"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>
            """));

        var error = Assert.Single(result.Errors, e => e.ElementId == "x");
        Assert.Equal(ParseErrorCodes.UnsupportedElement, error.Code);
    }

    [Fact]
    public void Ext_attribute_on_supported_element_without_ext_attributes_is_still_rejected()
    {
        var result = Parser.Parse(BpmnXml.Wrap("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
            <exclusiveGateway id="x" ext:type="a"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>
            """));

        Assert.Contains(result.Errors, e => e.ElementId == "x" && e.Code == ParseErrorCodes.InvalidAttribute);
    }
}
