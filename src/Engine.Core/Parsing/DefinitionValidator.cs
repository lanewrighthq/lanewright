using Engine.Core.Model;
using Engine.Core.Timers;

namespace Engine.Core.Parsing;

/// <summary>
/// The deploy rules that need the whole process: how its elements refer to each other, and what an
/// element may be given where it stands. What one element's text can tell is checked while it is read.
/// </summary>
internal static class DefinitionValidator
{
    /// <param name="declared">What the document declares.</param>
    /// <param name="nodes">The nodes that could be built from it.</param>
    /// <param name="errors">Receives every broken rule.</param>
    public static void Validate(
        DeclaredProcess declared, IReadOnlyCollection<FlowNode> nodes, ICollection<ParseError> errors)
    {
        CheckFlowEnds(declared, errors);
        CheckOutgoingFlows(declared, errors);
        CheckIncomingFlows(declared, errors);
        CheckParallelGatewayConditions(declared, errors);
        CheckDefaultFlows(declared, nodes, errors);
        CheckCycleTimers(nodes, errors);
        CheckAttachments(declared, errors);
    }

    // A reference with whitespace is reported as such when it is read; that it also finds nothing is
    // the same mistake.
    private static bool IsAlreadyReported(string reference) => reference.Any(char.IsWhiteSpace);

    // Only for keeping quiet about what follows from such a reference: it counts as naming what it would
    // name without the whitespace. The document is rejected all the same.
    private static string WithoutWhitespace(string value) =>
        IsAlreadyReported(value) ? string.Concat(value.Where(character => !char.IsWhiteSpace(character))) : value;

    // Nothing but whitespace: the flow has a source, but there is no telling which.
    private static bool HasUnknownSource(DeclaredFlow flow) =>
        flow.SourceId is { } sourceId && string.IsNullOrWhiteSpace(sourceId);

    // A sequence flow cannot cross the border of a sub-process. An end that finds its element can still
    // be one the flow may not have; an end that does not is only dangling.
    private static void CheckFlowEnds(DeclaredProcess declared, ICollection<ParseError> errors)
    {
        foreach (var flow in declared.Flows)
        {
            if (IsDrawnOutsideItsEnds(declared, flow))
            {
                errors.Add(new ParseError(
                    flow.Id,
                    ParseErrorCodes.DanglingFlow,
                    $"'{flow.SourceId}' and '{flow.TargetId}' are not in the process or sub-process "
                    + "the flow is drawn in."));
                continue;
            }

            if (ResolveFlowEnd(declared, flow, "sourceRef", flow.SourceId, errors) is
                { Category: ElementCategory.EndEvent } source)
            {
                ReportForbiddenEnd(flow, "leaves", source, errors);
            }

            if (ResolveFlowEnd(declared, flow, "targetRef", flow.TargetId, errors) is
                { Category: ElementCategory.StartEvent or ElementCategory.BoundaryEvent } target)
            {
                ReportForbiddenEnd(flow, "targets", target, errors);
            }
        }
    }

    // The two ends belong together, so it is the flow that is in the wrong place: one mistake, not two.
    private static bool IsDrawnOutsideItsEnds(DeclaredProcess declared, DeclaredFlow flow) =>
        flow is { SourceId: { } sourceId, TargetId: { } targetId }
        && declared.Elements.TryGetValue(sourceId, out var source)
        && declared.Elements.TryGetValue(targetId, out var target)
        && source.ScopeId == target.ScopeId
        && source.ScopeId != flow.ScopeId;

    // Returns the element at one end of a flow; <c>null</c> if there is none it can connect.
    private static DeclaredElement? ResolveFlowEnd(
        DeclaredProcess declared,
        DeclaredFlow flow,
        string attribute,
        string? reference,
        ICollection<ParseError> errors)
    {
        string message;
        if (reference is null)
        {
            message = $"A sequence flow needs '{attribute}'.";
        }
        else if (IsAlreadyReported(reference))
        {
            return null;
        }
        else if (!declared.Elements.TryGetValue(reference, out var element))
        {
            message = $"'{attribute}' names '{reference}', which is not an element a flow can connect.";
        }
        else if (element.ScopeId != flow.ScopeId)
        {
            message = $"'{attribute}' names '{reference}', which is not in the same process or sub-process.";
        }
        else
        {
            return element;
        }

        errors.Add(new ParseError(flow.Id, ParseErrorCodes.DanglingFlow, message));
        return null;
    }

    // A start or boundary event is only entered by what triggers it, and a token stops at an end event:
    // such a flow would never be followed.
    private static void ReportForbiddenEnd(
        DeclaredFlow flow, string verb, DeclaredElement element, ICollection<ParseError> errors)
    {
        var kind = element.Category switch
        {
            ElementCategory.StartEvent => "start event",
            ElementCategory.BoundaryEvent => "boundary event",
            _ => "end event",
        };
        errors.Add(new ParseError(
            flow.Id,
            ParseErrorCodes.InvalidFlowConnection,
            $"sequenceFlow '{flow.Id}' {verb} {kind} '{element.Id}'"));
    }

    // A token on such a node could never move on.
    private static void CheckOutgoingFlows(DeclaredProcess declared, ICollection<ParseError> errors)
    {
        var sources = declared.Flows
            .Where(flow => flow.SourceId is not null)
            .Select(flow => WithoutWhitespace(flow.SourceId!))
            .ToHashSet(StringComparer.Ordinal);

        // Any node of such a scope may be the one the flow leaves.
        var scopesWithUnknownSource = declared.Flows.Where(HasUnknownSource)
            .Select(flow => flow.ScopeId)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var element in declared.Elements.Values)
        {
            if (element.Category is not (ElementCategory.Unsupported or ElementCategory.EndEvent)
                && !sources.Contains(WithoutWhitespace(element.Id))
                && !scopesWithUnknownSource.Contains(element.ScopeId))
            {
                errors.Add(new ParseError(
                    element.Id,
                    ParseErrorCodes.NoOutgoingFlow,
                    $"'{element.Kind}' needs an outgoing sequence flow; only an end event can be without one."));
            }
        }
    }

    // No token could ever reach such a node; a join waiting on it would wait forever without an incident.
    private static void CheckIncomingFlows(DeclaredProcess declared, ICollection<ParseError> errors)
    {
        var targets = declared.Flows
            .Where(flow => flow.TargetId is not null)
            .Select(flow => WithoutWhitespace(flow.TargetId!))
            .ToHashSet(StringComparer.Ordinal);

        // Any node of such a scope may be the one the flow leads to.
        var scopesWithUnknownTarget = declared.Flows
            .Where(flow => flow.TargetId is { } targetId && string.IsNullOrWhiteSpace(targetId))
            .Select(flow => flow.ScopeId)
            .ToHashSet(StringComparer.Ordinal);

        // An id with whitespace is reported as such, and no valid flow can name it: that it has no incoming
        // flow follows from that one mistake.
        foreach (var element in declared.Elements.Values)
        {
            if (element.Category is not (ElementCategory.Unsupported or ElementCategory.StartEvent or ElementCategory.BoundaryEvent)
                && !IsAlreadyReported(element.Id)
                && !targets.Contains(element.Id)
                && !scopesWithUnknownTarget.Contains(element.ScopeId))
            {
                errors.Add(new ParseError(
                    element.Id,
                    ParseErrorCodes.NoIncomingFlow,
                    $"'{element.Kind}' needs an incoming sequence flow; only start and boundary events can be without one."));
            }
        }
    }

    // A parallel gateway takes all of its flows, so a condition on one would be silently ignored.
    private static void CheckParallelGatewayConditions(DeclaredProcess declared, ICollection<ParseError> errors)
    {
        foreach (var flow in declared.Flows)
        {
            if (flow.HasCondition
                && flow.SourceId is { } sourceId
                && declared.Elements.TryGetValue(sourceId, out var source)
                && source.Category == ElementCategory.ParallelGateway)
            {
                errors.Add(new ParseError(
                    flow.Id,
                    ParseErrorCodes.ConditionOnParallelGateway,
                    "A flow that leaves a parallel gateway cannot have a condition."));
            }
        }
    }

    // Only exclusive gateways are looked at: a default flow on anything else is rejected while reading.
    private static void CheckDefaultFlows(
        DeclaredProcess declared, IReadOnlyCollection<FlowNode> nodes, ICollection<ParseError> errors)
    {
        // Ids that differ only in whitespace share an entry here.
        var flowsById = declared.Flows.ToLookup(flow => WithoutWhitespace(flow.Id), StringComparer.Ordinal);
        foreach (var gateway in nodes.OfType<ExclusiveGateway>())
        {
            if (gateway.DefaultFlowId is { } flowId
                && !IsAlreadyReported(flowId)
                && !flowsById[flowId].Any(flow => MayLeave(flow, gateway.Id)))
            {
                errors.Add(new ParseError(
                    gateway.Id,
                    ParseErrorCodes.InvalidDefaultFlow,
                    $"The default flow '{flowId}' is not an outgoing flow of the gateway."));
            }
        }
    }

    private static bool MayLeave(DeclaredFlow flow, string nodeId) =>
        flow.SourceId is { } sourceId
        && (HasUnknownSource(flow) || WithoutWhitespace(sourceId) == WithoutWhitespace(nodeId));

    // What waits for one firing cannot repeat: only a start event and a boundary event that leaves its
    // activity running can use a cycle.
    private static void CheckCycleTimers(IReadOnlyCollection<FlowNode> nodes, ICollection<ParseError> errors)
    {
        foreach (var node in nodes)
        {
            var isCycleOnOneOffEvent = node
                is IntermediateTimerCatchEvent { Timer.Kind: TimerKind.Cycle }
                or BoundaryTimerEvent { CancelActivity: true, Timer.Kind: TimerKind.Cycle };

            if (isCycleOnOneOffEvent)
            {
                errors.Add(new ParseError(
                    node.Id,
                    ParseErrorCodes.InvalidTimer,
                    "'timeCycle' is not allowed on an intermediate catch event or an interrupting boundary event."));
            }
        }
    }

    private static void CheckAttachments(DeclaredProcess declared, ICollection<ParseError> errors)
    {
        foreach (var attachment in declared.Attachments)
        {
            if (IsAlreadyReported(attachment.AttachedToId))
            {
                continue;
            }

            var isValid = declared.Elements.TryGetValue(attachment.AttachedToId, out var target)
                && (target.Category == ElementCategory.Unsupported
                    || (target.Category == ElementCategory.Activity && target.ScopeId == attachment.ScopeId));

            if (!isValid)
            {
                errors.Add(new ParseError(
                    attachment.BoundaryId,
                    ParseErrorCodes.InvalidBoundaryAttachment,
                    $"'attachedToRef' must name a task or sub-process beside the event, "
                    + $"which '{attachment.AttachedToId}' is not."));
            }
        }
    }
}
