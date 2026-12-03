using System.Xml.Linq;

namespace Engine.Core.Parsing;

internal static class BpmnNamespaces
{
    public static readonly XNamespace Model = "http://www.omg.org/spec/BPMN/20100524/MODEL";

    /// <summary>The engine's own attributes, declared for the modeler in <c>modeler/ext-moddle.json</c>.</summary>
    public static readonly XNamespace Extension = "urn:bpmn-engine:ext:1.0";
}
