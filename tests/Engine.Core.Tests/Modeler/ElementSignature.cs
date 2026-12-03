using System.Text.Json;
using System.Xml.Linq;

namespace Engine.Core.Tests.Modeler;

/// <summary>
/// What tells one kind of flow element from its siblings, in the BPMN document and in the modeler's contract: the local
/// name, the event definition (<c>""</c> for none), whether a boundary event interrupts, and whether a sub-process is
/// an event sub-process. A contract kind and an element of a saved file are the same kind when their signatures are equal.
/// </summary>
internal sealed record ElementSignature(string Name, string Definition, bool CancelActivity, bool TriggeredByEvent)
{
    /// <summary>The prefix of every type the contract names.</summary>
    internal const string BpmnPrefix = "bpmn:";
    private const string DefinitionSuffix = "EventDefinition";

    /// <summary>The local name of a qualified type of the contract: <c>bpmn:UserTask</c> is <c>userTask</c>.</summary>
    public static string NameOf(string bpmnType)
    {
        Assert.StartsWith(BpmnPrefix, bpmnType);
        var local = bpmnType[BpmnPrefix.Length..];
        return char.ToLowerInvariant(local[0]) + local[1..];
    }

    /// <summary>The signature of an entry of the contract's <c>flowElements</c>.</summary>
    public static ElementSignature Of(JsonElement kind) => new(
        NameOf(kind.GetProperty("type").GetString()!),
        kind.TryGetProperty("eventDefinitionType", out var definition) ? NameOf(definition.GetString()!) : "",
        !kind.TryGetProperty("cancelActivity", out var cancel) || cancel.GetBoolean(),
        TriggeredByEvent: false);

    /// <summary>The signature of an element of a BPMN document.</summary>
    public static ElementSignature Of(XElement element) => new(
        element.Name.LocalName,
        element.Elements().FirstOrDefault(child => child.Name.LocalName.EndsWith(DefinitionSuffix, StringComparison.Ordinal))?.Name.LocalName ?? "",
        (string?)element.Attribute("cancelActivity") != "false",
        (string?)element.Attribute("triggeredByEvent") == "true");

    public override string ToString() =>
        $"{Name}{(Definition == "" ? "" : " + " + Definition)}{(CancelActivity ? "" : ", non-interrupting")}{(TriggeredByEvent ? ", triggered by an event" : "")}";
}
