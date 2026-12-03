namespace Engine.Core.Parsing;

/// <summary>
/// What a document declares, including what is too faulty to become part of the model. The rules about
/// how elements refer to each other are checked against this, so an element that could not be built is
/// not also reported as missing by whatever refers to it. Lists are in reading order.
/// </summary>
internal sealed class DeclaredProcess
{
    /// <summary>Everything with an id that a reference can mean, sequence flows excepted.</summary>
    public Dictionary<string, DeclaredElement> Elements { get; } = new(StringComparer.Ordinal);

    public List<DeclaredFlow> Flows { get; } = [];

    /// <summary>The boundary events that name an activity.</summary>
    public List<DeclaredAttachment> Attachments { get; } = [];
}

/// <summary>
/// What the rules need to know about a kind of element. The reader names it where it reads the kind, so
/// there is no other list of kinds to keep in step. All but <see cref="Unsupported"/> are flow nodes.
/// </summary>
internal enum ElementCategory
{
    /// <summary>Already reported, so no other rule applies to it.</summary>
    Unsupported,
    StartEvent,
    EndEvent,
    BoundaryEvent,

    /// <summary>A task or sub-process: what a boundary event can be attached to.</summary>
    Activity,
    ParallelGateway,

    /// <summary>A flow node that no rule singles out.</summary>
    OtherNode,
}

/// <param name="Id">The id of the element.</param>
/// <param name="Kind">The local name of the XML element, for messages.</param>
/// <param name="ScopeId">The id of the enclosing sub-process; <c>null</c> in the process itself.</param>
/// <param name="Category">Decides which rules apply.</param>
internal sealed record DeclaredElement(string Id, string Kind, string? ScopeId, ElementCategory Category);

/// <param name="Id">The id of the sequence flow.</param>
/// <param name="SourceId"><c>sourceRef</c> as written; <c>null</c> if it is absent or empty.</param>
/// <param name="TargetId"><c>targetRef</c> as written; <c>null</c> if it is absent or empty.</param>
/// <param name="ScopeId">The id of the enclosing sub-process; <c>null</c> in the process itself.</param>
/// <param name="HasCondition">Whether a condition is written, valid or not.</param>
internal sealed record DeclaredFlow(string Id, string? SourceId, string? TargetId, string? ScopeId, bool HasCondition);

internal sealed record DeclaredAttachment(string BoundaryId, string AttachedToId, string? ScopeId);
