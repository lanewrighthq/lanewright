using System.Globalization;
using System.Text;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;

namespace Engine.Core.Tests.Parsing;

/// <summary>Bad input is reported in the result; parsing never throws for it.</summary>
public class BpmnParserErrorTests
{
    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    private static IReadOnlyList<ParseError> Errors(string xml)
    {
        var result = Parser.Parse(xml);
        Assert.False(result.Success);
        Assert.Null(result.Definition);
        return result.Errors;
    }

    private static ParseError AssertError(IReadOnlyList<ParseError> errors, string code, string? elementId)
    {
        var error = errors.FirstOrDefault(e => e.Code == code && e.ElementId == elementId);
        Assert.True(error is not null, $"No {code} for '{elementId}' in:\n{string.Join("\n", errors)}");
        return error;
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<definitions>")]
    public void Unreadable_xml_is_rejected(string xml)
    {
        var error = Assert.Single(Errors(xml));

        Assert.Equal(ParseErrorCodes.InvalidXml, error.Code);
    }

    [Theory]
    [InlineData("""<!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><x>&e;</x>""")]
    [InlineData("""<!DOCTYPE definitions><definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process id="p"><startEvent id="s"/></process></definitions>""")]
    public void A_document_type_definition_is_rejected(string xml) =>
        Assert.Equal(ParseErrorCodes.InvalidXml, Assert.Single(Errors(xml)).Code);

    [Theory]
    [InlineData("""<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"/>""")]
    [InlineData("""<process xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" id="p"/>""")]
    [InlineData("""<definitions><process id="p"/></definitions>""")]
    public void A_document_without_a_bpmn_process_is_rejected(string xml) =>
        Assert.Equal(ParseErrorCodes.NoProcess, Assert.Single(Errors(xml)).Code);

    [Theory]
    [InlineData("false", "false")]
    [InlineData("true", "true")]
    public void Several_processes_need_exactly_one_executable_one(string first, string second)
    {
        var errors = Errors(BpmnXml.Definitions($"""
            <process id="a" isExecutable="{first}"><startEvent id="s1"/></process>
            <process id="b" isExecutable="{second}"><startEvent id="s2"/></process>
            """));

        Assert.Equal(ParseErrorCodes.AmbiguousProcess, Assert.Single(errors).Code);
    }

    [Fact]
    public void A_process_without_an_id_is_rejected()
    {
        var errors = Errors(BpmnXml.Definitions("""<process><startEvent id="s"/></process>"""));

        AssertError(errors, ParseErrorCodes.MissingId, null);
    }

    [Theory]
    [InlineData("scriptTask")]
    [InlineData("task")]
    [InlineData("inclusiveGateway")]
    [InlineData("eventBasedGateway")]
    [InlineData("callActivity")]
    [InlineData("transaction")]
    [InlineData("intermediateThrowEvent")]
    [InlineData("dataStoreReference")]
    public void An_unsupported_element_is_reported_by_name(string element)
    {
        var errors = Errors(BpmnXml.Wrap($"""<startEvent id="s"/><{element} id="x"/>"""));

        var error = AssertError(errors, ParseErrorCodes.UnsupportedElement, "x");
        Assert.Contains($"'{element}'", error.Message, StringComparison.Ordinal);
    }

    // An element the engine does not know is reported for that, and only for that.
    [Fact]
    public void An_unsupported_element_with_a_default_flow_is_reported_only_as_unsupported()
    {
        var errors = Errors(BpmnXml.Wrap("""<startEvent id="s"/><inclusiveGateway id="x" default="f" ext:type="a"/>"""));

        Assert.Equal([ParseErrorCodes.UnsupportedElement], errors.Where(e => e.ElementId == "x").Select(e => e.Code));
    }

    // On an element the engine knows, the default flow is checked first, then the ext: attributes, then the element.
    [Fact]
    public void A_known_element_reports_its_default_flow_then_its_ext_attributes_then_its_own_errors()
    {
        var errors = Errors(BpmnXml.Wrap("""<startEvent id="s"/><serviceTask id="x" default="f" ext:typo="a"/>"""));

        Assert.Equal(
            [ParseErrorCodes.InvalidDefaultFlow, ParseErrorCodes.InvalidAttribute, ParseErrorCodes.MissingHandlerType],
            errors.Where(e => e.ElementId == "x").Select(e => e.Code).Take(3));
    }

    [Theory]
    [InlineData("""<startEvent id="x"><messageEventDefinition id="d"/></startEvent>""", "messageEventDefinition")]
    [InlineData("""<startEvent id="s"/><endEvent id="x"><errorEventDefinition id="d"/></endEvent>""", "errorEventDefinition")]
    [InlineData("""<startEvent id="s"/><intermediateCatchEvent id="x"><signalEventDefinition/></intermediateCatchEvent>""", "signalEventDefinition")]
    [InlineData("""<startEvent id="s"/><intermediateCatchEvent id="x"/>""", "intermediateCatchEvent")]
    [InlineData("""<startEvent id="s"/><userTask id="t"/><boundaryEvent id="x" attachedToRef="t"><errorEventDefinition/></boundaryEvent>""", "errorEventDefinition")]
    [InlineData("""<startEvent id="s"/><userTask id="t"/><boundaryEvent id="x" attachedToRef="t"/>""", "boundaryEvent")]
    [InlineData("""<startEvent id="s"/><userTask id="x"><multiInstanceLoopCharacteristics/></userTask>""", "multiInstanceLoopCharacteristics")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" ext:type="a"><standardLoopCharacteristics/></serviceTask>""", "standardLoopCharacteristics")]
    [InlineData("""<startEvent id="s"/><subProcess id="x"><multiInstanceLoopCharacteristics/><startEvent id="i"/></subProcess>""", "multiInstanceLoopCharacteristics")]
    [InlineData("""<startEvent id="s"/><subProcess id="x" triggeredByEvent="true"><startEvent id="i"/></subProcess>""", "triggeredByEvent")]
    [InlineData("""<startEvent id="x"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition><timerEventDefinition><timeDuration>PT2H</timeDuration></timerEventDefinition></startEvent>""", "timerEventDefinition")]
    public void An_unsupported_part_of_an_element_is_reported_once_on_that_element(string body, string mentioned)
    {
        var errors = Errors(BpmnXml.Wrap(body));

        var error = AssertError(errors, ParseErrorCodes.UnsupportedElement, "x");
        Assert.Contains(mentioned, error.Message, StringComparison.Ordinal);
        Assert.Single(errors, e => e.ElementId == "x" && e.Code == ParseErrorCodes.UnsupportedElement);
        Assert.DoesNotContain(errors, e => e.Code == ParseErrorCodes.MissingStartEvent);
    }

    [Theory]
    [InlineData("""<startEvent id="s"/><serviceTask id="x"/>""", ParseErrorCodes.MissingHandlerType, "x")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" ext:type="  "/>""", ParseErrorCodes.MissingHandlerType, "x")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" type="not-in-ext-namespace"/>""", ParseErrorCodes.MissingHandlerType, "x")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" ext:type="a" ext:retries="many"/>""", ParseErrorCodes.InvalidAttribute, "x")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" ext:type="a" ext:retries="-1"/>""", ParseErrorCodes.InvalidAttribute, "x")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" ext:type="a" ext:retries="99999999999"/>""", ParseErrorCodes.InvalidAttribute, "x")]
    [InlineData("""<startEvent id="s"/><userTask id="t"/><boundaryEvent id="x" attachedToRef="t" cancelActivity="no"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></boundaryEvent>""", ParseErrorCodes.InvalidAttribute, "x")]
    [InlineData("""<startEvent id="s"/><boundaryEvent id="x"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></boundaryEvent>""", ParseErrorCodes.InvalidBoundaryAttachment, "x")]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="x" sourceRef="s"/>""", ParseErrorCodes.DanglingFlow, "x")]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="x" targetRef="s"/>""", ParseErrorCodes.DanglingFlow, "x")]
    [InlineData("""<startEvent id="s"/><userTask/>""", ParseErrorCodes.MissingId, "p")]
    [InlineData("""<startEvent id="s"/><userTask id=""/>""", ParseErrorCodes.MissingId, "p")]
    [InlineData("""<startEvent id="s"/><sequenceFlow sourceRef="s" targetRef="s"/>""", ParseErrorCodes.MissingId, "p")]
    [InlineData("""<startEvent id="s"/><userTask id="x"/><endEvent id="x"/>""", ParseErrorCodes.DuplicateId, "x")]
    [InlineData("""<startEvent id="s"/><userTask id="x"/><sequenceFlow id="x" sourceRef="s" targetRef="x"/>""", ParseErrorCodes.DuplicateId, "x")]
    [InlineData("""<startEvent id="x"/><subProcess id="sp"><startEvent id="x"/></subProcess>""", ParseErrorCodes.DuplicateId, "x")]
    public void An_element_that_cannot_be_read_is_reported(string body, string code, string? elementId) =>
        AssertError(Errors(BpmnXml.Wrap(body)), code, elementId);

    [Theory]
    [InlineData("""<startEvent id="s"/><userTask id="x" ext:assignee="${1 +}"/>""")]
    [InlineData("""<startEvent id="s"/><userTask id="x" ext:candidateGroups="${}"/>""")]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="x" sourceRef="s" targetRef="s"><conditionExpression>amount &gt;</conditionExpression></sequenceFlow>""")]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="x" sourceRef="s" targetRef="s"><conditionExpression/></sequenceFlow>""")]
    [InlineData("""<startEvent id="x"><timerEventDefinition><timeDuration>${a $ b}</timeDuration></timerEventDefinition></startEvent>""")]
    public void An_expression_that_does_not_compile_is_reported(string body) =>
        AssertError(Errors(BpmnXml.Wrap(body)), ParseErrorCodes.InvalidExpression, "x");

    [Theory]
    [InlineData("${a $ b}", 4)]
    [InlineData("  ${a $ b}  ", 6)]
    [InlineData("a $ b", 2)]
    [InlineData("\n\t a $ b", 5)]
    public void A_condition_error_gives_the_position_in_the_raw_text(string condition, int position)
    {
        var errors = Errors(BpmnXml.Wrap($"""
            <startEvent id="s"/>
            <sequenceFlow id="f" sourceRef="s" targetRef="s"><conditionExpression>{condition}</conditionExpression></sequenceFlow>
            """));

        var error = AssertError(errors, ParseErrorCodes.InvalidExpression, "f");
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"position {position}"), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("${a $ b}", 4)]
    [InlineData("  ${a $ b} ", 6)]
    public void An_attribute_error_names_the_attribute_and_the_raw_position(string value, int position)
    {
        var errors = Errors(BpmnXml.Wrap($"""<startEvent id="s"/><userTask id="t" ext:assignee="{value}"/>"""));

        var error = AssertError(errors, ParseErrorCodes.InvalidExpression, "t");
        Assert.Contains("ext:assignee", error.Message, StringComparison.Ordinal);
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"position {position}"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_timer_error_gives_the_position_in_the_raw_text()
    {
        var errors = Errors(BpmnXml.Wrap("""
            <startEvent id="s"/>
            <intermediateCatchEvent id="x"><timerEventDefinition><timeDuration>   ${a $ b}</timeDuration></timerEventDefinition></intermediateCatchEvent>
            """));

        var error = AssertError(errors, ParseErrorCodes.InvalidExpression, "x");
        Assert.Contains("position 7", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<timeDuration>5 minutes</timeDuration>")]
    [InlineData("<timeDuration/>")]
    [InlineData("<timeCycle>0 0 * * *</timeCycle>")]
    [InlineData("<timeDate>tomorrow</timeDate>")]
    [InlineData("")]
    [InlineData("<timeDuration>PT1H</timeDuration><timeCycle>R/PT1H</timeCycle>")]
    public void A_timer_without_one_valid_value_is_reported(string value)
    {
        var errors = Errors(BpmnXml.Wrap($"""
            <startEvent id="s"/>
            <intermediateCatchEvent id="x"><timerEventDefinition>{value}</timerEventDefinition></intermediateCatchEvent>
            """));

        AssertError(errors, ParseErrorCodes.InvalidTimer, "x");
    }

    [Theory]
    [InlineData("""<userTask id="t"/>""", ParseErrorCodes.MissingStartEvent, "p")]
    [InlineData("""<startEvent id="s"/><startEvent id="s2"/>""", ParseErrorCodes.MultipleNoneStartEvents, "p")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><userTask id="t"/></subProcess>""", ParseErrorCodes.MissingStartEvent, "sp")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><startEvent id="a"/><startEvent id="b"/></subProcess>""", ParseErrorCodes.MultipleNoneStartEvents, "sp")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><startEvent id="a"/><startEvent id="b"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></startEvent></subProcess>""", ParseErrorCodes.UnsupportedElement, "b")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><startEvent id="a"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></startEvent></subProcess>""", ParseErrorCodes.MissingStartEvent, "sp")]
    public void Start_event_rules_are_enforced_per_scope(string body, string code, string elementId) =>
        AssertError(Errors(BpmnXml.Wrap(body)), code, elementId);

    [Fact]
    public void All_problems_are_collected()
    {
        var errors = Errors(BpmnXml.Wrap("""
            <startEvent id="s"/>
            <scriptTask id="a"/>
            <serviceTask id="b"/>
            <userTask id="c" ext:assignee="${}"/>
            <subProcess id="sp"><manualTask id="d"/></subProcess>
            """));

        AssertError(errors, ParseErrorCodes.UnsupportedElement, "a");
        AssertError(errors, ParseErrorCodes.MissingHandlerType, "b");
        AssertError(errors, ParseErrorCodes.InvalidExpression, "c");
        AssertError(errors, ParseErrorCodes.MissingStartEvent, "sp");
        AssertError(errors, ParseErrorCodes.UnsupportedElement, "d");
    }

    [Theory]
    [InlineData("""<startEvent id="s"/><userTask id="x" default="f"/>""")]
    [InlineData("""<startEvent id="s"/><parallelGateway id="x" default="f"/>""")]
    [InlineData("""<startEvent id="s"/><subProcess id="x" default="f"><startEvent id="i"/></subProcess>""")]
    [InlineData("""<startEvent id="s"/><serviceTask id="x" ext:type="a" default="f"/>""")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><startEvent id="i"/><userTask id="x" default="f"/></subProcess>""")]
    public void A_default_flow_outside_an_exclusive_gateway_is_rejected(string body) =>
        AssertError(Errors(BpmnXml.Wrap(body)), ParseErrorCodes.InvalidDefaultFlow, "x");

    [Theory]
    [InlineData("a<x/> == 1")]
    [InlineData("<x>amount</x>")]
    [InlineData("""true<other:x xmlns:other="urn:other"/>""")]
    public void An_element_inside_a_condition_is_reported(string content)
    {
        var errors = Errors(BpmnXml.Wrap($"""
            <startEvent id="s"/>
            <sequenceFlow id="f" sourceRef="s" targetRef="s"><conditionExpression>{content}</conditionExpression></sequenceFlow>
            """));

        AssertError(errors, ParseErrorCodes.InvalidExpression, "f");
    }

    [Theory]
    [InlineData("<timeDuration>PT<x/>1H</timeDuration>")]
    [InlineData("<timeDate>2026-01-01T00:00:00Z<x/></timeDate>")]
    [InlineData("<timeCycle><x>R/PT1H</x></timeCycle>")]
    public void An_element_inside_a_timer_value_is_reported(string value)
    {
        var errors = Errors(BpmnXml.Wrap($"""
            <startEvent id="s"/>
            <intermediateCatchEvent id="x"><timerEventDefinition>{value}</timerEventDefinition></intermediateCatchEvent>
            """));

        AssertError(errors, ParseErrorCodes.InvalidTimer, "x");
    }

    [Theory]
    [InlineData("""<startEvent id="s"/><endEvent id=" e"/>""", "id", " e", new[] { "s" })]
    [InlineData("""<startEvent id="s"/><endEvent id="e "/>""", "id", "e ", new[] { "s" })]
    [InlineData("""<startEvent id="s"/><endEvent id="a b"/>""", "id", "a b", new[] { "s" })]
    [InlineData("""<startEvent id="s"/><endEvent id="a&#10;b"/>""", "id", "a\nb", new[] { "s" })]
    [InlineData("""<startEvent id="s"/><endEvent id=" "/>""", "id", " ", new[] { "s" })]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="f" sourceRef=" s" targetRef="end"/>""", "sourceRef", "f", new string[0])]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="s "/>""", "targetRef", "f", new[] { "s" })]
    [InlineData("""<startEvent id="s"/><sequenceFlow id="f" sourceRef="  " targetRef="end"/>""", "sourceRef", "f", new string[0])]
    // The flow is also the default of the gateway it should leave.
    [InlineData("""<startEvent id="s"/><exclusiveGateway id="g" default="f"/><sequenceFlow id="in" sourceRef="s" targetRef="g"/><sequenceFlow id="f" sourceRef=" g" targetRef="end"/>""", "sourceRef", "f", new string[0])]
    [InlineData("""<startEvent id="s"/><exclusiveGateway id="g" default="f"/><sequenceFlow id="in" sourceRef="s" targetRef="g"/><sequenceFlow id="f" sourceRef="  " targetRef="end"/>""", "sourceRef", "f", new string[0])]
    // Ids that differ only in whitespace stay different ids.
    [InlineData("""<startEvent id="s"/><exclusiveGateway id="g" default="f"/><sequenceFlow id="in" sourceRef="s" targetRef="g"/><sequenceFlow id="f" sourceRef="g" targetRef="end"/><sequenceFlow id="f " sourceRef="g" targetRef="end"/>""", "id", "f ", new string[0])]
    [InlineData("""<startEvent id="s"/><userTask id="t"/><boundaryEvent id="b" attachedToRef=" t"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></boundaryEvent>""", "attachedToRef", "b", new[] { "s", "t", "b" })]
    [InlineData("""<startEvent id="s"/><exclusiveGateway id="g" default="f "/>""", "default", "g", new[] { "s", "g" })]
    [InlineData("""<startEvent id="s"/><userTask id="t" default=" "/>""", "default", "t", new[] { "s", "t" })]
    public void Whitespace_in_an_id_or_a_reference_is_reported(
        string body, string attribute, string elementId, string[] connected)
    {
        var errors = Errors(BpmnXml.WithIncomingFlows(BpmnXml.Wrap(body + BpmnXml.ToEnd(connected))));

        // The value is used as written, so this stays the only complaint about it.
        var error = Assert.Single(errors);
        Assert.Equal(ParseErrorCodes.InvalidAttribute, error.Code);
        Assert.Equal(elementId, error.ElementId);
        Assert.Contains($"'{attribute}'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_in_a_process_id_is_reported()
    {
        var errors = Errors(BpmnXml.Definitions("""<process id=" p"><startEvent id="s"/></process>"""));

        AssertError(errors, ParseErrorCodes.InvalidAttribute, " p");
    }

    [Theory]
    [InlineData("""<startEvent id="s"/><sequenceFlow sourceRef="s" targetRef="s"/>""", "p", "sequenceFlow without id")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><startEvent id="i"/><sequenceFlow sourceRef="i" targetRef="i"/></subProcess>""", "sp", "sequenceFlow without id")]
    [InlineData("""<startEvent id="s"/><subProcess id="sp"><startEvent/></subProcess>""", "sp", "startEvent without id")]
    public void A_missing_id_names_the_element_kind_and_the_container_only_as_the_element_id(string body, string containerId, string message)
    {
        var error = AssertError(Errors(BpmnXml.Wrap(body)), ParseErrorCodes.MissingId, containerId);

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void A_missing_id_in_a_container_without_one_has_no_element_id()
    {
        var errors = Errors(BpmnXml.Definitions("<process><startEvent/></process>"));

        Assert.Equal<IEnumerable<string>>(
            ["process without id", "startEvent without id"],
            errors.Where(e => e.Code == ParseErrorCodes.MissingId && e.ElementId is null).Select(e => e.Message));
    }

    [Fact]
    public void Elements_nested_to_the_depth_limit_are_accepted()
    {
        Assert.Equal(256, BpmnParser.MaxElementDepth);

        var result = Parser.Parse(NestedInExtensionElements(BpmnParser.MaxElementDepth));

        Assert.True(result.Success, string.Join("\n", result.Errors));
    }

    [Fact]
    public void An_element_below_the_depth_limit_is_rejected()
    {
        var error = Assert.Single(Errors(NestedInExtensionElements(BpmnParser.MaxElementDepth + 1)));

        Assert.Equal(ParseErrorCodes.InvalidXml, error.Code);
        Assert.Contains("256", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_very_deep_document_is_rejected_quickly_and_without_a_stack_overflow()
    {
        var xml = NestedInExtensionElements(200_000);
        ParseResult? result = null;

        // Building the whole tree takes minutes: the time to parse grows with the square of the depth.
        var thread = new Thread(() => result = Parser.Parse(xml), maxStackSize: 256 * 1024) { IsBackground = true };
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(1)), "The document was not rejected within a second.");
        Assert.Equal(ParseErrorCodes.InvalidXml, Assert.Single(result!.Errors).Code);
    }

    [Fact]
    public void Sub_processes_nested_to_the_depth_limit_are_all_read()
    {
        // definitions and process come first, and the innermost start event is below its sub-process.
        const int count = BpmnParser.MaxElementDepth - 3;
        var body = new StringBuilder("""<startEvent id="s"/>""").Append(Flow("s", "sp0"));
        for (var level = 0; level < count; level++)
        {
            // The sub-process leads to itself; its start event leads to what comes next inside it.
            var next = level < count - 1
                ? string.Create(CultureInfo.InvariantCulture, $"sp{level + 1}")
                : "innermost-end";
            body.Append(Flow($"sp{level}", $"sp{level}"))
                .Append(CultureInfo.InvariantCulture, $"""<subProcess id="sp{level}"><startEvent id="s{level}"/>""")
                .Append(Flow($"s{level}", next));
        }

        body.Append("""<endEvent id="innermost-end"/>""");

        body.Insert(body.Length, "</subProcess>", count);

        var result = Parser.Parse(BpmnXml.Wrap(body.ToString()));

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal((2 * count) + 2, result.Definition!.Nodes.Count);
        Assert.Equal("sp251", result.Definition.Nodes["sp252"].ScopeId);
    }

    /// <summary>The outgoing flow of a node, named after it.</summary>
    private static string Flow(string source, string target) =>
        $"""<sequenceFlow id="from-{source}" sourceRef="{source}" targetRef="{target}"/>""";

    /// <summary>A valid process with ignored content; <c>definitions</c> is at depth 1.</summary>
    private static string NestedInExtensionElements(int deepest)
    {
        // definitions, process and extensionElements are the first three levels.
        var nested = deepest - 3;
        var content = string.Concat(Enumerable.Repeat("<x>", nested))
            + string.Concat(Enumerable.Repeat("</x>", nested));
        return BpmnXml.Wrap(
            $"""<startEvent id="s"/><extensionElements>{content}</extensionElements>{BpmnXml.ToEnd("s")}""");
    }

    [Fact]
    public void A_process_id_of_the_longest_length_is_accepted()
    {
        var id = new string('k', BpmnParser.MaxIdLength);

        var result = Parser.Parse(BpmnXml.Wrap(Body, id));

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal(id, result.Definition!.Key);
    }

    [Fact]
    public void A_process_id_over_the_limit_is_refused_once_without_its_value()
    {
        var id = new string('k', BpmnParser.MaxIdLength + 1);

        var error = Assert.Single(Errors(BpmnXml.Wrap(Body, id)));

        Assert.Equal(ParseErrorCodes.InvalidAttribute, error.Code);
        Assert.Null(error.ElementId);
        Assert.DoesNotContain(id, error.Message, StringComparison.Ordinal);
        Assert.Contains(BpmnParser.MaxIdLength.ToString(CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_element_id_of_the_longest_length_is_accepted()
    {
        var id = new string('k', BpmnParser.MaxIdLength);

        var result = Parser.Parse(BpmnXml.Wrap($"""<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="{id}"/><endEvent id="{id}"/>"""));

        Assert.True(result.Success, string.Join("\n", result.Errors));
    }

    [Fact]
    public void An_element_id_over_the_limit_is_refused_once_and_the_element_is_not_read()
    {
        var id = new string('k', BpmnParser.MaxIdLength + 1);

        // The sub-process has a child without an id and a start event that is missing: none of it is read.
        var errors = Errors(BpmnXml.Wrap($"""<startEvent id="s"/><subProcess id="{id}"><userTask/></subProcess>{BpmnXml.ToEnd("s")}"""));

        var error = Assert.Single(errors, e => e.Code == ParseErrorCodes.InvalidAttribute);
        Assert.Equal("p", error.ElementId);
        Assert.DoesNotContain(id, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(errors, e => e.Code == ParseErrorCodes.MissingId);
        Assert.DoesNotContain(errors, e => e.ElementId == id);
    }

    [Fact]
    public void A_start_event_id_over_the_limit_is_not_named_by_a_later_error()
    {
        var id = new string('k', BpmnParser.MaxIdLength + 1);

        var errors = Errors(BpmnXml.Wrap(
            $"""<startEvent id="s"/><subProcess id="sp"><startEvent id="{id}"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></startEvent></subProcess>{BpmnXml.ToEnd("s")}"""));

        Assert.DoesNotContain(errors, e => e.ElementId == id || e.Message.Contains(id, StringComparison.Ordinal));
    }

    [Fact]
    public void Errors_are_limited_in_number_and_the_last_one_says_so()
    {
        var errors = Errors(BpmnXml.Wrap($"""<startEvent id="s"/>{string.Concat(Enumerable.Repeat("<userTask/>", BpmnParser.MaxReportedErrors * 3))}"""));

        Assert.Equal(BpmnParser.MaxReportedErrors + 1, errors.Count);
        Assert.All(errors.Take(BpmnParser.MaxReportedErrors), e => Assert.NotEqual(ParseErrorCodes.TooManyErrors, e.Code));
        var last = errors[^1];
        Assert.Equal(ParseErrorCodes.TooManyErrors, last.Code);
        Assert.Null(last.ElementId);
    }

    [Fact]
    public void Exactly_the_most_errors_are_all_listed_without_a_closing_entry()
    {
        // The start event has no outgoing flow, which is one more error.
        var errors = Errors(BpmnXml.Wrap($"""<startEvent id="s"/>{string.Concat(Enumerable.Repeat("<userTask/>", BpmnParser.MaxReportedErrors - 1))}"""));

        Assert.Equal(BpmnParser.MaxReportedErrors, errors.Count);
        Assert.DoesNotContain(errors, e => e.Code == ParseErrorCodes.TooManyErrors);
    }

    // The probe of the final review: a long container id and many children without ids used to repeat the
    // id in every error (133 KB in, 780 MB of errors).
    [Fact]
    public void One_small_document_cannot_make_the_errors_big()
    {
        var id = new string('k', 100_000);
        var xml = BpmnXml.Wrap($"""<startEvent id="s"/><subProcess id="{id}">{string.Concat(Enumerable.Repeat("<userTask/>", 3000))}</subProcess>""");
        var longChild = $"<userTask id=\"{id}\"/>";
        var xmlWithChildren = BpmnXml.Wrap($"""<startEvent id="s"/><subProcess id="sp">{string.Concat(Enumerable.Repeat(longChild, 3000))}</subProcess>""");

        foreach (var document in new[] { xml, xmlWithChildren })
        {
            var errors = Errors(document);

            Assert.True(errors.Count <= BpmnParser.MaxReportedErrors + 1, $"{errors.Count} errors");
            var size = errors.Sum(e => (e.ElementId?.Length ?? 0) + e.Code.Length + e.Message.Length);
            Assert.True(size < 50_000, $"The errors hold {size} characters.");
        }
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("1a")]
    [InlineData("a:b")]
    [InlineData("a?b")]
    [InlineData("a%2Fb")]
    public void A_process_id_that_a_path_cannot_carry_is_refused(string id)
    {
        var errors = Errors(BpmnXml.Wrap(Body, id));

        var error = AssertError(errors, ParseErrorCodes.InvalidAttribute, id);
        Assert.Contains("process id", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Process_1")]
    [InlineData("order-process.v2")]
    [InlineData("süreç_onay")]
    public void A_process_id_that_is_an_xml_name_is_accepted(string id)
    {
        var result = Parser.Parse(BpmnXml.Wrap(Body, id));

        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.Equal(id, result.Definition!.Key);
    }

    private const string Body = """<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""";
}
