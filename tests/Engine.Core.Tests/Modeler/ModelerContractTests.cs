using System.Text.Json;
using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;

namespace Engine.Core.Tests.Modeler;

/// <summary>The modeler's two contract files and the parser must agree on what the engine accepts.</summary>
public sealed class ModelerContractTests : IDisposable
{
    private const string ModdleFile = "ext-moddle.json";
    private const string ExtPrefix = "ext:";
    private const string SampleValue = "1";
    private const string TimerType = "bpmn:TimerEventDefinition";

    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    // The valid body of a sub-process and of a timer event, written once for every document below.
    private const string SubProcessBody = """<startEvent id="xs"/><endEvent id="xe"/><sequenceFlow id="xf" sourceRef="xs" targetRef="xe"/>""";
    private const string TimerBody = "<timeDuration>PT5M</timeDuration>";
    private const string TimerDefinition = "<timerEventDefinition>" + TimerBody + "</timerEventDefinition>";

    // BPMN 2.0 element kinds the test can draw with a flow out of them, by type: a function from the attributes of the
    // source element and the content of its outgoing flow `f2` to a whole document. The contract's flow rules may name
    // only these, so a type added to a rule that no test here can parse fails instead of passing unchecked.
    private static readonly Dictionary<string, Func<string, string, string>> Sources = new()
    {
        ["bpmn:UserTask"] = Inside("""<userTask id="x" {0}/>"""),
        ["bpmn:ServiceTask"] = Inside("""<serviceTask id="x" ext:type="a" {0}/>"""),
        ["bpmn:ExclusiveGateway"] = Inside("""<exclusiveGateway id="x" {0}/>"""),
        ["bpmn:ParallelGateway"] = Inside("""<parallelGateway id="x" {0}/>"""),
        ["bpmn:IntermediateCatchEvent"] = Inside("""<intermediateCatchEvent id="x" {0}>""" + TimerDefinition + "</intermediateCatchEvent>"),
        ["bpmn:SubProcess"] = Inside("""<subProcess id="x" {0}>""" + SubProcessBody + "</subProcess>"),
        // A start event has no flow into it, and a boundary event hangs on an activity: each needs a frame of its own.
        ["bpmn:StartEvent"] = (attributes, flowBody) => BpmnXml.Wrap($"""
            <startEvent id="x" {attributes}/><endEvent id="e"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="e">{flowBody}</sequenceFlow>
            """),
        ["bpmn:BoundaryEvent"] = (attributes, flowBody) => BpmnXml.Wrap($"""
            <startEvent id="s"/><userTask id="h"/><endEvent id="e"/><endEvent id="e2"/>
            <boundaryEvent id="x" attachedToRef="h" {attributes}>{TimerDefinition}</boundaryEvent>
            <sequenceFlow id="f1" sourceRef="s" targetRef="h"/><sequenceFlow id="f3" sourceRef="h" targetRef="e2"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="e">{flowBody}</sequenceFlow>
            """),
    };

    // A document in which the element `x` has a flow in from a start event and a flow `f2` out to an end event.
    private static Func<string, string, string> Inside(string template) =>
        (attributes, flowBody) => ProcessXml(template.Replace("{0}", attributes, StringComparison.Ordinal), flowBody);

    private readonly JsonDocument _moddle = ModelerFiles.Json(ModdleFile);
    private readonly JsonDocument _contract = ModelerFiles.Contract();

    public void Dispose()
    {
        _moddle.Dispose();
        _contract.Dispose();
    }

    private static string Extended(JsonElement type)
    {
        var extended = type.GetProperty("extends").EnumerateArray().Single().GetString()!;
        Assert.StartsWith(ElementSignature.BpmnPrefix, extended);
        return extended;
    }

    private static string KindOf(JsonElement type) => ElementSignature.NameOf(Extended(type));

    private static string ProcessXml(string element, string flowBody = "") =>
        BpmnXml.Wrap($"""
            <startEvent id="s"/>
            {element}
            <endEvent id="e"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="e">{flowBody}</sequenceFlow>
            """);

    private static ParseResult ParseProcessWith(string element, string flowBody = "") => Parser.Parse(ProcessXml(element, flowBody));

    [Fact]
    public void Moddle_namespace_and_prefix_are_the_parsers()
    {
        Assert.Equal(BpmnNamespaces.Extension.NamespaceName, _moddle.RootElement.GetProperty("uri").GetString());
        Assert.Equal("ext", _moddle.RootElement.GetProperty("prefix").GetString());
    }

    [Fact]
    public void Moddle_attributes_are_the_parsers()
    {
        var types = _moddle.RootElement.GetProperty("types").EnumerateArray().ToList();
        Assert.NotEmpty(types);

        foreach (var type in types)
        {
            var kind = KindOf(type);
            Assert.True(ProcessReader.ExtensionAttributes.ContainsKey(kind), $"The parser has no ext attributes for '{kind}'.");
            var properties = type.GetProperty("properties").EnumerateArray().ToList();
            Assert.All(properties, p => Assert.True(p.GetProperty("isAttr").GetBoolean()));
            Assert.Equal(
                ProcessReader.ExtensionAttributes[kind],
                properties.Select(p => p.GetProperty("name").GetString()!).ToArray());
        }

        var described = types.Select(KindOf).Order().ToArray();
        Assert.Equal(ProcessReader.ExtensionAttributes.Keys.Order().ToArray(), described);
    }

    // A typed property makes bpmn-js rewrite an imported value (2.5 becomes 2); the engine's own checks read the text.
    [Fact]
    public void Moddle_properties_are_strings()
    {
        var types = _moddle.RootElement.GetProperty("types").EnumerateArray();
        var notStrings = types
            .SelectMany(t => t.GetProperty("properties").EnumerateArray())
            .Where(p => p.GetProperty("type").GetString() != "String")
            .Select(p => p.GetProperty("name").GetString());
        Assert.Empty(notStrings);
    }

    [Fact]
    public void Integer_ranges_are_the_engines()
    {
        var ranges = _contract.RootElement.GetProperty("integerRanges");

        // One attribute has a range today; a second one needs its own check here.
        Assert.Equal([ExtPrefix + "retries"], ranges.EnumerateObject().Select(r => r.Name).ToArray());
        var retries = ranges.GetProperty(ExtPrefix + "retries");
        Assert.Equal(ServiceTask.MinRetries, retries.GetProperty("min").GetInt32());
        Assert.Equal(ServiceTask.MaxRetries, retries.GetProperty("max").GetInt32());
        Assert.Equal(ServiceTask.DefaultRetries, retries.GetProperty("default").GetInt32());
    }

    // Leaving one attribute out of an otherwise complete element: the parser refuses it, naming the attribute,
    // exactly when the contract lists the attribute as required for that element type.
    [Fact]
    public void Required_attributes_are_the_parsers()
    {
        var required = _contract.RootElement.GetProperty("requiredAttributes");
        var types = _moddle.RootElement.GetProperty("types").EnumerateArray().ToList();
        Assert.All(required.EnumerateObject(), r => Assert.Contains(types, t => Extended(t) == r.Name));

        foreach (var type in types)
        {
            var listed = required.TryGetProperty(Extended(type), out var names) ? ModelerFiles.Strings(names) : [];
            var attributes = type.GetProperty("properties").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray();

            Assert.Equal(listed.Length == 0, ElementParses(KindOf(type), []));
            foreach (var attribute in attributes)
            {
                var others = attributes.Where(a => a != attribute);
                var refused = ErrorsNaming(KindOf(type), others, attribute).Any();
                Assert.True(listed.Contains(ExtPrefix + attribute) == refused, $"{Extended(type)} {ExtPrefix}{attribute}: required in the contract = {!refused}, in the parser = {refused}.");
            }
        }

        static string Element(string kind, IEnumerable<string> attributes) =>
            $"""<{kind} id="x" {string.Join(' ', attributes.Select(a => $"{ExtPrefix}{a}=\"{SampleValue}\""))}/>""";

        static bool ElementParses(string kind, IEnumerable<string> attributes) => ParseProcessWith(Element(kind, attributes)).Success;

        static IEnumerable<ParseError> ErrorsNaming(string kind, IEnumerable<string> attributes, string missing) =>
            ParseProcessWith(Element(kind, attributes)).Errors
                .Where(e => e.ElementId == "x" && e.Message.Contains($"'{ExtPrefix}{missing}'", StringComparison.Ordinal));
    }

    [Fact]
    public void Sequence_flow_rules_are_the_parsers()
    {
        var rules = _contract.RootElement.GetProperty("sequenceFlows");
        var defaultFrom = ModelerFiles.Strings(rules.GetProperty("defaultFrom"));
        var noConditionFrom = ModelerFiles.Strings(rules.GetProperty("noConditionFrom"));
        Assert.All(defaultFrom.Concat(noConditionFrom), type => Assert.Contains(type, Sources.Keys));

        foreach (var (type, document) in Sources)
        {
            var withDefault = Parser.Parse(document("""default="f2" """, ""));
            Assert.Equal(!defaultFrom.Contains(type), withDefault.Errors.Any(e => e.Code == ParseErrorCodes.InvalidDefaultFlow));
            Assert.Equal(defaultFrom.Contains(type), withDefault.Success);

            var withCondition = Parser.Parse(document("", "<conditionExpression>${true}</conditionExpression>"));
            Assert.Equal(noConditionFrom.Contains(type), withCondition.Errors.Any(e => e.Code == ParseErrorCodes.ConditionOnParallelGateway));
            Assert.Equal(!noConditionFrom.Contains(type), withCondition.Success);
        }
    }

    // Every contract kind, written the way the modeler writes it (its own element, event definition and
    // interrupting flag), in a process that is otherwise valid. The coverage of the real modeler's files is Task 5's.
    private string KindProcess(JsonElement kind)
    {
        var type = kind.GetProperty("type").GetString()!;
        var name = ElementSignature.NameOf(type);
        var definition = kind.TryGetProperty("eventDefinitionType", out var definitionType) ? Definition(definitionType.GetString()!) : "";
        var attributes = RequiredAttributes(type);
        const string Start = """<startEvent id="s"/>""";
        const string End = """<endEvent id="e"/>""";
        string Flow(string id, string from, string to) => $"""<sequenceFlow id="{id}" sourceRef="{from}" targetRef="{to}"/>""";

        return name switch
        {
            "startEvent" => $"""<startEvent id="x">{definition}</startEvent>{End}{Flow("f", "x", "e")}""",
            "endEvent" => $"""{Start}<endEvent id="x">{definition}</endEvent>{Flow("f", "s", "x")}""",
            "boundaryEvent" => $"""
                {Start}<userTask id="h"/>{End}<endEvent id="e2"/>
                <boundaryEvent id="x" attachedToRef="h" cancelActivity="{(kind.TryGetProperty("cancelActivity", out var cancel) ? cancel.GetBoolean() : true).ToString().ToLowerInvariant()}">{definition}</boundaryEvent>
                {Flow("f1", "s", "h")}{Flow("f2", "h", "e")}{Flow("f3", "x", "e2")}
                """,
            "subProcess" => $"""
                {Start}<subProcess id="x">{SubProcessBody}</subProcess>{End}
                {Flow("f1", "s", "x")}{Flow("f2", "x", "e")}
                """,
            _ => $"""{Start}<{name} id="x" {attributes}>{definition}</{name}>{End}{Flow("f1", "s", "x")}{Flow("f2", "x", "e")}""",
        };
    }

    private static string Definition(string definitionType) =>
        $"<{ElementSignature.NameOf(definitionType)}>{(definitionType == TimerType ? TimerBody : "")}</{ElementSignature.NameOf(definitionType)}>";

    private string RequiredAttributes(string type) =>
        _contract.RootElement.GetProperty("requiredAttributes").TryGetProperty(type, out var names)
            ? string.Join(' ', ModelerFiles.Strings(names).Select(n => $"""{n}="{SampleValue}" """))
            : "";

    [Fact]
    public void Flow_element_kinds_are_the_parsers()
    {
        var kinds = _contract.RootElement.GetProperty("flowElements").EnumerateArray().ToList();
        Assert.NotEmpty(kinds);
        Assert.Equal(kinds.Count, kinds.Select(k => k.GetProperty("key").GetString()).Distinct().Count());

        foreach (var kind in kinds)
        {
            var result = Parser.Parse(BpmnXml.Wrap(KindProcess(kind)));
            Assert.True(result.Success, $"{kind.GetProperty("key").GetString()}: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        }
    }

    // `notInSubProcess` is the parser's refusal of a timer start event inside a sub-process, and only of that.
    [Fact]
    public void Kinds_not_allowed_in_a_sub_process_are_the_parsers()
    {
        var kinds = _contract.RootElement.GetProperty("flowElements").EnumerateArray().ToList();
        var flagged = kinds.Where(k => k.TryGetProperty("notInSubProcess", out var flag) && flag.GetBoolean()).ToList();
        Assert.NotEmpty(flagged);

        foreach (var kind in kinds.Where(k => ElementSignature.NameOf(k.GetProperty("type").GetString()!) == "startEvent"))
        {
            var definition = kind.TryGetProperty("eventDefinitionType", out var type) ? Definition(type.GetString()!) : "";
            var result = Parser.Parse(BpmnXml.Wrap($"""
                <startEvent id="s"/>
                <subProcess id="x"><startEvent id="xs"/><startEvent id="y">{definition}</startEvent><endEvent id="xe"/>
                  <sequenceFlow id="xf1" sourceRef="xs" targetRef="xe"/><sequenceFlow id="xf2" sourceRef="y" targetRef="xe"/></subProcess>
                <endEvent id="e"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/><sequenceFlow id="f2" sourceRef="x" targetRef="e"/>
                """));
            var refused = result.Errors.Any(e => e.ElementId == "y" && e.Code == ParseErrorCodes.UnsupportedElement);
            Assert.Equal(flagged.Contains(kind), refused);
        }

        Assert.All(flagged, k => Assert.Equal("startEvent", ElementSignature.NameOf(k.GetProperty("type").GetString()!)));
    }

    // The BPMN 2.0 standard's flow nodes and event definitions, not the engine's: the test tries every pair the
    // standard allows and the contract does not list. An element the engine learns to run is then a red test until
    // the contract lists it, so the modeler cannot hide a feature the engine has (the other direction of drift).
    // The lists are a deliberate bound, not the whole standard: an event with more than one event definition and a
    // non-interrupting start event of an event sub-process are not tried.
    private static readonly string[] PlainFlowNodes =
    [
        "task", "userTask", "serviceTask", "sendTask", "receiveTask", "manualTask", "businessRuleTask", "scriptTask",
        "callActivity", "subProcess", "adHocSubProcess", "transaction",
        "exclusiveGateway", "inclusiveGateway", "parallelGateway", "eventBasedGateway", "complexGateway",
    ];

    private static readonly string[] EventNodes = ["startEvent", "endEvent", "intermediateCatchEvent", "intermediateThrowEvent", "boundaryEvent"];

    private static readonly string[] EventDefinitions =
    [
        "messageEventDefinition", "timerEventDefinition", "errorEventDefinition", "escalationEventDefinition",
        "cancelEventDefinition", "compensateEventDefinition", "conditionalEventDefinition", "linkEventDefinition",
        "signalEventDefinition", "terminateEventDefinition",
    ];

    private const string BoundaryEvent = "boundaryEvent";
    private const string SubProcess = "subProcess";
    private const string ElementId = "x";

    private static IEnumerable<ElementSignature> StandardSignatures()
    {
        foreach (var name in PlainFlowNodes)
        {
            yield return new ElementSignature(name, "", CancelActivity: true, TriggeredByEvent: false);
        }

        yield return new ElementSignature(SubProcess, "", CancelActivity: true, TriggeredByEvent: true);

        foreach (var name in EventNodes)
        {
            foreach (var definition in EventDefinitions.Prepend(""))
            {
                yield return new ElementSignature(name, definition, CancelActivity: true, TriggeredByEvent: false);
                if (name == BoundaryEvent)
                {
                    yield return new ElementSignature(name, definition, CancelActivity: false, TriggeredByEvent: false);
                }
            }
        }
    }

    // A document with this one element in it (a host for a boundary event), which is valid in every other respect
    // that does not depend on the element: so the parser's verdict on `x` is about its kind.
    private static string DocumentWith(ElementSignature kind)
    {
        var definition = kind.Definition == "" ? "" : $"<{kind.Definition}/>";
        var cancel = kind.CancelActivity ? "" : """ cancelActivity="false" """;
        var triggered = kind.TriggeredByEvent ? """ triggeredByEvent="true" """ : "";
        var attachment = kind.Name == BoundaryEvent ? """ attachedToRef="h" """ : "";
        return BpmnXml.Wrap($"""
            <startEvent id="s"/><userTask id="h"/><endEvent id="e"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="h"/><sequenceFlow id="f2" sourceRef="h" targetRef="e"/>
            <{kind.Name} id="{ElementId}"{attachment}{cancel}{triggered}>{definition}</{kind.Name}>
            """);
    }

    [Fact]
    public void Unsupported_kinds_are_refused()
    {
        var universe = StandardSignatures().ToList();
        var listed = _contract.RootElement.GetProperty("flowElements").EnumerateArray().Select(ElementSignature.Of).ToList();
        // A kind of the contract that the standard list lacks could not be tried at all.
        Assert.All(listed, kind => Assert.Contains(kind, universe));

        var unlisted = universe.Where(kind => !listed.Contains(kind)).ToList();
        Assert.NotEmpty(unlisted);
        foreach (var kind in unlisted)
        {
            var result = Parser.Parse(DocumentWith(kind));
            Assert.True(
                result.Errors.Any(e => e.ElementId == ElementId && e.Code == ParseErrorCodes.UnsupportedElement),
                $"The engine no longer refuses '{kind}': list it in engine-contract.json (errors: {string.Join("; ", result.Errors.Select(e => $"{e.ElementId} {e.Code}"))}).");
        }
    }

    // Connections and artifacts have no element of their own in the engine; each type the contract lists must be
    // one the parser reads past without an error. Pools and lanes need a collaboration and a lane set.
    [Fact]
    public void Connections_and_artifacts_are_the_parsers()
    {
        var snippets = new Dictionary<string, string>
        {
            ["bpmn:SequenceFlow"] = "",
            ["bpmn:Association"] = """<textAnnotation id="t"/><association id="a" sourceRef="x" targetRef="t"/>""",
            ["bpmn:TextAnnotation"] = """<textAnnotation id="t"/>""",
            ["bpmn:Group"] = """<group id="g"/>""",
            ["bpmn:Lane"] = """<laneSet id="ls"><lane id="l"><flowNodeRef>x</flowNodeRef></lane></laneSet>""",
        };
        var listed = ModelerFiles.Strings(_contract.RootElement.GetProperty("connections")).Concat(ModelerFiles.Strings(_contract.RootElement.GetProperty("artifacts")))
            .Where(type => type != "bpmn:Participant").Order().ToArray();
        Assert.Equal(snippets.Keys.Order().ToArray(), listed);

        foreach (var (type, snippet) in snippets)
        {
            var result = Parser.Parse(BpmnXml.Wrap($"""
                <startEvent id="s"/><userTask id="x"/><endEvent id="e"/>
                <sequenceFlow id="f1" sourceRef="s" targetRef="x"/><sequenceFlow id="f2" sourceRef="x" targetRef="e"/>
                {snippet}
                """));
            Assert.True(result.Success, $"{type}: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        }

        // A pool is a participant of a collaboration; the engine runs the process it points at.
        var pool = Parser.Parse(BpmnXml.Definitions("""
            <collaboration id="c"><participant id="pool" processRef="p"/></collaboration>
            <process id="p"><startEvent id="s"/><endEvent id="e"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/></process>
            """));
        Assert.True(pool.Success, string.Join("; ", pool.Errors.Select(e => $"{e.Code} {e.Message}")));
        Assert.Contains("bpmn:Participant", ModelerFiles.Strings(_contract.RootElement.GetProperty("artifacts")));
    }
}
