using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Engine.Core.Expressions;
using Engine.Core.Model;
using Engine.Core.Timers;

namespace Engine.Core.Parsing;

/// <summary>
/// Reads one <c>process</c> element and has <see cref="DefinitionValidator"/> check the result. It does
/// not stop at a problem: it records it and goes on, leaving out what it cannot build. An instance reads
/// one process.
/// </summary>
internal sealed class ProcessReader
{
    private const string TimerDefinition = "timerEventDefinition";

    private readonly ParseErrorList _errors = new();
    private readonly List<FlowNode> _nodes = [];
    private readonly List<SequenceFlow> _flows = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly DeclaredProcess _declared = new();

    // The ids inside containers that are not read. They are as taken as any other.
    private readonly HashSet<string> _skippedIds = new(StringComparer.Ordinal);

    // Sub-processes wait here instead of being read recursively: the document decides how deep they
    // nest, and the reader's stack should not depend on it (the parser's depth limit also bounds it).
    private readonly Queue<(XElement Element, string Id)> _subProcesses = new();

    private readonly ValueReader _values;

    public ProcessReader(IExpressionCompiler compiler) => _values = new ValueReader(compiler, _errors);

    public ParseResult Read(XElement process)
    {
        // Nothing in a process whose key is too long is read: the document would only be deployed to be refused.
        if (HasOverlongId(process))
        {
            ReportOverlongId(process, containerId: null);
            return new ParseResult(null, _errors.ToResult());
        }

        var key = ClaimId(process);
        if (key is not null && !IsXmlName(key))
        {
            Report(
                key,
                ParseErrorCodes.InvalidAttribute,
                "The process id must be an XML name (letters, digits, '_', '-' and '.', not starting with a digit, '-' or '.'): it is part of a path.");
        }

        ReadScope(process, containerId: key, scopeId: null);
        while (_subProcesses.TryDequeue(out var subProcess))
        {
            ReadScope(subProcess.Element, containerId: subProcess.Id, scopeId: subProcess.Id);
        }

        ReportReusedSkippedIds();
        DefinitionValidator.Validate(_declared, _nodes, _errors);

        return key is not null && _errors.Count == 0
            ? new ParseResult(new ProcessDefinition(key, NameOf(process), ConnectNodes(), _flows), [])
            : new ParseResult(null, _errors.ToResult());
    }

    private static bool IsModelElement(XElement element) => element.Name.Namespace == BpmnNamespaces.Model;

    private static bool IsNoneStartEvent(XElement startEvent) => !startEvent.Elements().Any(
        child => IsModelElement(child) && child.Name.LocalName.EndsWith("EventDefinition", StringComparison.Ordinal));

    private static string? NameOf(XElement element) => element.Attribute("name")?.Value;

    private static string? ValueOf(XElement element, string attribute)
    {
        var value = element.Attribute(attribute)?.Value;
        return string.IsNullOrEmpty(value) ? null : value;
    }

    // XmlReader.IsName takes a colon, which an NCName (the type of an id) does not.
    private static bool IsXmlName(string value) => XmlReader.IsName(value) && !value.Contains(':');

    private static bool HasOverlongId(XElement element) => ValueOf(element, "id") is { Length: > BpmnParser.MaxIdLength };

    // For an id that is read before its element passes the length check: one that is too long is never named.
    private static string? NamedId(XElement element) => HasOverlongId(element) ? null : ValueOf(element, "id");

    private void ReadScope(XElement container, string? containerId, string? scopeId)
    {
        foreach (var element in container.Elements().Where(IsModelElement))
        {
            ReadScopeElement(element, containerId, scopeId);
        }

        CheckStartEvents(container, containerId, isSubProcess: scopeId is not null);
    }

    private void ReadScopeElement(XElement element, string? containerId, string? scopeId)
    {
        // The first check, for every element: an id that is too long is not echoed (not even by the errors of the
        // checks below), and what is inside the element is not read.
        if (HasOverlongId(element))
        {
            ReportOverlongId(element, containerId);
            return;
        }

        // The element chooses how it is read; every element that is read gets the same checks first, in one place.
        Action? read = element.Name.LocalName switch
        {
            // Drawing and documentation aids with no effect on execution.
            "documentation" or "extensionElements" or "laneSet" or "textAnnotation" or "association" or "group" =>
                static () => { },

            // These belong to the sub-process itself; the flows are the source of truth.
            "incoming" or "outgoing" when scopeId is not null => static () => { },

            "sequenceFlow" => () => ReadSequenceFlow(element, scopeId),
            "startEvent" => () => ReadNode(element, scopeId, ElementCategory.StartEvent, ReadStartEvent, TimerDefinition),
            "endEvent" => () => ReadNode(element, scopeId, ElementCategory.EndEvent, ReadEndEvent, "terminateEventDefinition"),
            "intermediateCatchEvent" => () =>
                ReadNode(element, scopeId, ElementCategory.OtherNode, ReadIntermediateCatchEvent, TimerDefinition),
            "boundaryEvent" => () =>
                ReadNode(element, scopeId, ElementCategory.BoundaryEvent, ReadBoundaryEvent, TimerDefinition),
            "userTask" => () => ReadNode(element, scopeId, ElementCategory.Activity, ReadUserTask),
            "serviceTask" => () => ReadNode(element, scopeId, ElementCategory.Activity, ReadServiceTask),
            "exclusiveGateway" => () => ReadNode(element, scopeId, ElementCategory.OtherNode, ReadExclusiveGateway),
            "parallelGateway" => () => ReadNode(
                element,
                scopeId,
                ElementCategory.ParallelGateway,
                source => new ParallelGateway(source.Id, source.Name, source.ScopeId)),
            "subProcess" => () => ReadSubProcess(element, scopeId),
            _ => null,
        };

        if (read is null)
        {
            // Reported for being unsupported, and for nothing else: its attributes mean nothing here.
            DeclareUnsupported(element, scopeId);
            SkipContent(element);
            Report(
                ValueOf(element, "id") ?? containerId,
                ParseErrorCodes.UnsupportedElement,
                $"The element '{element.Name.LocalName}' is not supported.");
            return;
        }

        CheckDefaultFlow(element, containerId);
        CheckExtensionAttributes(element, containerId);
        read();
    }

    // Attributes in the engine's own namespace, by the element that has them; no other element has any.
    internal static readonly IReadOnlyDictionary<string, string[]> ExtensionAttributes = new Dictionary<string, string[]>
    {
        ["userTask"] = ["assignee", "candidateGroups", "formKey"],
        ["serviceTask"] = ["type", "retries"],
    };

    // A misspelt or misplaced attribute would otherwise be ignored without a word.
    private void CheckExtensionAttributes(XElement element, string? containerId)
    {
        var allowed = ExtensionAttributes.GetValueOrDefault(element.Name.LocalName, []);
        foreach (var attribute in element.Attributes())
        {
            if (attribute.Name.Namespace == BpmnNamespaces.Extension && !allowed.Contains(attribute.Name.LocalName))
            {
                Report(
                    ValueOf(element, "id") ?? containerId,
                    ParseErrorCodes.InvalidAttribute,
                    $"'ext:{attribute.Name.LocalName}' is not an attribute of '{element.Name.LocalName}'.");
            }
        }
    }

    private void ReadNode(
        XElement element,
        string? scopeId,
        ElementCategory category,
        Func<NodeSource, FlowNode?> create,
        string? supportedChild = null)
    {
        if (ClaimId(element) is not { } id)
        {
            return;
        }

        Declare(element, id, scopeId, category);
        var childrenAreSupported = CheckChildren(element, id, supportedChild);
        if (create(new NodeSource(element, id, NameOf(element), scopeId, childrenAreSupported)) is { } node)
        {
            _nodes.Add(node);
        }
    }

    // Unlike the other nodes, a sub-process has content: it is read later as a scope of its own.
    private void ReadSubProcess(XElement element, string? scopeId)
    {
        if (ClaimId(element) is not { } id)
        {
            return;
        }

        if (_values.ReadBoolean(element, "triggeredByEvent", defaultValue: false, id))
        {
            Declare(element, id, scopeId, ElementCategory.Unsupported);
            SkipContent(element);
            Report(
                id,
                ParseErrorCodes.UnsupportedElement,
                "An event sub-process ('subProcess' with 'triggeredByEvent') is not supported.");
            return;
        }

        Declare(element, id, scopeId, ElementCategory.Activity);
        _subProcesses.Enqueue((element, id));

        // A missing or doubled start event is reported when the content is read.
        var start = element.Elements(BpmnNamespaces.Model + "startEvent").FirstOrDefault(IsNoneStartEvent);
        if (start is not null && NamedId(start) is { } startId)
        {
            _nodes.Add(new SubProcess(id, NameOf(element), scopeId) { StartEventId = startId });
        }
    }

    private void Declare(XElement element, string id, string? scopeId, ElementCategory category) =>
        _declared.Elements[id] = new DeclaredElement(id, element.Name.LocalName, scopeId, category);

    // It is still there for what refers to it, but never in place of a supported element with its id.
    private void DeclareUnsupported(XElement element, string? scopeId)
    {
        if (ValueOf(element, "id") is { } id)
        {
            _declared.Elements.TryAdd(
                id, new DeclaredElement(id, element.Name.LocalName, scopeId, ElementCategory.Unsupported));
        }
    }

    // An unsupported container is one mistake: what is in it follows rules that are not known here, so
    // only its ids are noted.
    private void SkipContent(XElement container)
    {
        foreach (var element in container.Descendants().Where(IsModelElement))
        {
            if (ValueOf(element, "id") is { } id)
            {
                _skippedIds.Add(id);
            }
        }
    }

    // Checked last, so the element outside is read as usual wherever it stands. Repeats among the skipped
    // ids do not count.
    private void ReportReusedSkippedIds()
    {
        var reported = _errors.Where(error => error.Code == ParseErrorCodes.DuplicateId)
            .Select(error => error.ElementId)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var id in _skippedIds.Where(id => _ids.Contains(id) && !reported.Contains(id)))
        {
            ReportDuplicateId(id);
        }
    }

    /// <summary>Rejects what would otherwise change a node's meaning unnoticed, such as a message definition.</summary>
    private bool CheckChildren(XElement element, string id, string? supportedChild)
    {
        var allSupported = true;
        foreach (var child in element.Elements().Where(IsModelElement))
        {
            var name = child.Name.LocalName;
            if (name is "documentation" or "extensionElements" or "incoming" or "outgoing" || name == supportedChild)
            {
                continue;
            }

            allSupported = false;
            Report(
                id,
                ParseErrorCodes.UnsupportedElement,
                $"The element '{name}' in '{element.Name.LocalName}' is not supported.");
        }

        return allSupported;
    }

    private void CheckStartEvents(XElement container, string? containerId, bool isSubProcess)
    {
        var starts = container.Elements(BpmnNamespaces.Model + "startEvent").ToList();
        var noneStarts = starts.Count(IsNoneStartEvent);

        if (noneStarts > 1)
        {
            Report(
                containerId,
                ParseErrorCodes.MultipleNoneStartEvents,
                "A process or sub-process can have only one start event without a trigger.");
        }

        if (!isSubProcess)
        {
            if (starts.Count == 0)
            {
                Report(containerId, ParseErrorCodes.MissingStartEvent, "The process has no start event.");
            }

            return;
        }

        if (noneStarts == 0)
        {
            Report(
                containerId,
                ParseErrorCodes.MissingStartEvent,
                "A sub-process needs a start event without a trigger.");
        }

        foreach (var start in starts.Where(start => start.Element(BpmnNamespaces.Model + TimerDefinition) is not null))
        {
            Report(
                NamedId(start) ?? containerId,
                ParseErrorCodes.UnsupportedElement,
                "A 'startEvent' with a timer is not supported in a sub-process.");
        }
    }

    private FlowNode? ReadStartEvent(NodeSource source)
    {
        var startEvent = new StartEvent(source.Id, source.Name, source.ScopeId);
        if (source.Element.Element(BpmnNamespaces.Model + TimerDefinition) is null)
        {
            return startEvent;
        }

        if (ReadRequiredTimer(source) is not { } timer)
        {
            return null;
        }

        if (timer.Value.IsExpression)
        {
            Report(
                source.Id,
                ParseErrorCodes.InvalidTimer,
                "A timer start event cannot use an expression: no instance, and so no variable, exists when it is scheduled.");
            return null;
        }

        return startEvent with { Timer = timer };
    }

    private EndEvent ReadEndEvent(NodeSource source) => new(source.Id, source.Name, source.ScopeId)
    {
        IsTerminate = source.Element.Element(BpmnNamespaces.Model + "terminateEventDefinition") is not null,
    };

    private UserTask ReadUserTask(NodeSource source) => new(source.Id, source.Name, source.ScopeId)
    {
        Assignee = _values.ReadTemplate(source.Element, "assignee", source.Id),
        CandidateGroups = _values.ReadTemplate(source.Element, "candidateGroups", source.Id),
        FormKey = ValueReader.ExtensionText(source.Element, "formKey"),
    };

    private ServiceTask? ReadServiceTask(NodeSource source)
    {
        var retries = _values.ReadRetries(source.Element, source.Id);
        if (ValueReader.ExtensionText(source.Element, "type") is not { } handlerType)
        {
            Report(source.Id, ParseErrorCodes.MissingHandlerType, "A service task needs 'ext:type'.");
            return null;
        }

        return new ServiceTask(source.Id, source.Name, source.ScopeId)
        {
            HandlerType = handlerType,
            Retries = retries,
        };
    }

    private ExclusiveGateway ReadExclusiveGateway(NodeSource source) =>
        new(source.Id, source.Name, source.ScopeId) { DefaultFlowId = ValueOf(source.Element, "default") };

    private IntermediateTimerCatchEvent? ReadIntermediateCatchEvent(NodeSource source) =>
        ReadRequiredTimer(source) is { } timer
            ? new IntermediateTimerCatchEvent(source.Id, source.Name, source.ScopeId) { Timer = timer }
            : null;

    private BoundaryTimerEvent? ReadBoundaryEvent(NodeSource source)
    {
        var cancelActivity = _values.ReadBoolean(source.Element, "cancelActivity", defaultValue: true, source.Id);
        var timer = ReadRequiredTimer(source);
        var attachedToId = ReadReference(source.Element, "attachedToRef", source.Id);
        if (attachedToId is null)
        {
            Report(source.Id, ParseErrorCodes.InvalidBoundaryAttachment, "A boundary event needs 'attachedToRef'.");
        }
        else
        {
            _declared.Attachments.Add(new DeclaredAttachment(source.Id, attachedToId, source.ScopeId));
        }

        return timer is not null && attachedToId is not null
            ? new BoundaryTimerEvent(source.Id, source.Name, source.ScopeId)
            {
                AttachedToId = attachedToId,
                CancelActivity = cancelActivity,
                Timer = timer,
            }
            : null;
    }

    private TimerSpec? ReadRequiredTimer(NodeSource source)
    {
        var definitions = source.Element.Elements(BpmnNamespaces.Model + TimerDefinition).ToList();
        if (definitions.Count == 1)
        {
            return _values.ReadTimer(definitions[0], source.Id);
        }

        var kind = source.Element.Name.LocalName;
        if (definitions.Count > 1)
        {
            Report(
                source.Id,
                ParseErrorCodes.UnsupportedElement,
                $"More than one '{TimerDefinition}' in '{kind}' is not supported.");
        }
        else if (source.ChildrenAreSupported)
        {
            // Otherwise the unsupported definition is already reported.
            Report(
                source.Id,
                ParseErrorCodes.UnsupportedElement,
                $"The element '{kind}' is only supported with a '{TimerDefinition}'.");
        }

        return null;
    }

    private void ReadSequenceFlow(XElement element, string? scopeId)
    {
        if (ClaimId(element) is not { } id)
        {
            return;
        }

        CheckChildren(element, id, "conditionExpression");
        var expression = element.Element(BpmnNamespaces.Model + "conditionExpression");
        var condition = expression is null ? null : _values.ReadCondition(expression, id);

        var sourceId = ReadReference(element, "sourceRef", id);
        var targetId = ReadReference(element, "targetRef", id);
        _declared.Flows.Add(new DeclaredFlow(id, sourceId, targetId, scopeId, HasCondition: expression is not null));

        // A flow without both ends is reported by the validator.
        if (sourceId is not null && targetId is not null)
        {
            _flows.Add(new SequenceFlow(id, sourceId, targetId, condition));
        }
    }

    // Only an exclusive gateway can have a default flow here. The model has no place for any other, and
    // without the mark the flow it names would be taken like every unconditional one.
    private void CheckDefaultFlow(XElement element, string? containerId)
    {
        if (ValueOf(element, "default") is not { } flowId)
        {
            return;
        }

        var elementId = ValueOf(element, "id") ?? containerId;
        RejectWhitespace(flowId, "default", elementId);

        if (element.Name.LocalName != "exclusiveGateway" && !string.IsNullOrWhiteSpace(flowId))
        {
            Report(
                elementId,
                ParseErrorCodes.InvalidDefaultFlow,
                $"A default flow is not supported on '{element.Name.LocalName}', only on 'exclusiveGateway'.");
        }
    }

    /// <summary>
    /// Returns the id of an element, or <c>null</c> after reporting that it has none or shares it.
    /// </summary>
    private string? ClaimId(XElement element)
    {
        if (ValueOf(element, "id") is not { } id)
        {
            ReportMissingId(element);
            return null;
        }

        RejectWhitespace(id, "id", id);
        if (!_ids.Add(id))
        {
            ReportDuplicateId(id);
            return null;
        }

        return id;
    }

    private void ReportDuplicateId(string id) =>
        Report(id, ParseErrorCodes.DuplicateId, $"The id '{id}' is used more than once.");

    /// <summary>Returns a reference to an id as it is written; <c>null</c> if it is absent or empty.</summary>
    private string? ReadReference(XElement element, string attribute, string elementId)
    {
        var reference = ValueOf(element, attribute);
        if (reference is not null)
        {
            RejectWhitespace(reference, attribute, elementId);
        }

        return reference;
    }

    // An xsd:ID has no whitespace. Trimming would deploy something other than what was written, so the
    // value is reported and otherwise used as it is.
    private void RejectWhitespace(string value, string attribute, string? elementId)
    {
        if (value.Any(char.IsWhiteSpace))
        {
            Report(elementId, ParseErrorCodes.InvalidAttribute, $"'{attribute}' must not contain whitespace.");
        }
    }

    // Without an id, the element can only be located through what contains it, so that is the element id of the
    // error; the message does not repeat it.
    private void ReportMissingId(XElement element)
    {
        var containerId = element.Parent is { Name.LocalName: "process" or "subProcess" } container
            ? ValueOf(container, "id")
            : null;

        Report(containerId, ParseErrorCodes.MissingId, $"{element.Name.LocalName} without id");
    }

    // The value is not repeated: it can be as long as the document.
    private void ReportOverlongId(XElement element, string? containerId) =>
        Report(
            containerId,
            ParseErrorCodes.InvalidAttribute,
            string.Create(
                CultureInfo.InvariantCulture,
                $"The id of '{element.Name.LocalName}' must not be longer than {BpmnParser.MaxIdLength} characters."));

    // The <incoming> and <outgoing> children are optional in BPMN, so the flows alone define the graph.
    private List<FlowNode> ConnectNodes()
    {
        var incoming = _flows.ToLookup(flow => flow.TargetId, flow => flow.Id, StringComparer.Ordinal);
        var outgoing = _flows.ToLookup(flow => flow.SourceId, flow => flow.Id, StringComparer.Ordinal);

        return _nodes.ConvertAll(
            node => node with { Incoming = [.. incoming[node.Id]], Outgoing = [.. outgoing[node.Id]] });
    }

    private void Report(string? elementId, string code, string message) =>
        _errors.Add(new ParseError(elementId, code, message));

    /// <summary>What every flow node is built from.</summary>
    private readonly record struct NodeSource(
        XElement Element, string Id, string? Name, string? ScopeId, bool ChildrenAreSupported);
}
