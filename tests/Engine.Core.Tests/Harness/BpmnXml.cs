using System.Xml.Linq;

namespace Engine.Core.Tests.Harness;

/// <summary>Builds small BPMN documents for tests.</summary>
public static class BpmnXml
{
    /// <summary>Wraps the content of one process; BPMN is the default namespace.</summary>
    public static string Wrap(string processBody, string processId = "p") =>
        Definitions($"""<process id="{processId}">{processBody}</process>""");

    /// <summary>
    /// An end event <c>end</c> and a flow <c>{id}-end</c> to it from each node, for documents in which
    /// only the nodes matter: every other node needs an outgoing flow.
    /// </summary>
    public static string ToEnd(params string[] sourceIds) => """<endEvent id="end"/>""" + string.Concat(
        sourceIds.Select(id => $"""<sequenceFlow id="{id}-end" sourceRef="{id}" targetRef="end"/>"""));

    /// <summary>
    /// A fork into two chains of exclusive gateways, <c>a1 … a{length}</c> to end <c>ea</c> and
    /// <c>b1 … b{length}</c> to end <c>eb</c>. Their tokens take turns, so entry <c>2k+1</c> is <c>ak</c> and entry
    /// <c>2k+2</c> is <c>bk</c>; with 600 per chain the loop guard stops both at <c>a500</c> / <c>b500</c> while only
    /// two tokens exist.
    /// </summary>
    public static string TwoLongChains(int length = 600)
    {
        string Chain(string name) => $"""<sequenceFlow id="fork_{name}" sourceRef="fork" targetRef="{name}1"/>"""
            + string.Concat(Enumerable.Range(1, length).Select(i =>
                $"""<exclusiveGateway id="{name}{i}"/><sequenceFlow id="{name}{i}_next" sourceRef="{name}{i}" targetRef="{(i == length ? "e" + name : name + (i + 1))}"/>"""))
            + $"""<endEvent id="e{name}"/>""";

        return """<startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/><parallelGateway id="fork"/>"""
            + Chain("a") + Chain("b");
    }

    /// <summary>
    /// Gives every flow node of a document that no sequence flow enters an incoming flow from a start event of
    /// its own scope, for documents in which the incoming flows do not matter. Nodes in a scope without a start
    /// event, and nodes whose id has whitespace in it, are left as they are.
    /// </summary>
    public static string WithIncomingFlows(string xml)
    {
        XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
        string[] needIncoming =
            ["endEvent", "userTask", "serviceTask", "exclusiveGateway", "parallelGateway", "intermediateCatchEvent", "subProcess"];
        var document = XDocument.Parse(xml);
        var containers = document.Descendants().Where(e => e.Name == bpmn + "process" || e.Name == bpmn + "subProcess").ToList();
        foreach (var container in containers)
        {
            var start = container.Elements(bpmn + "startEvent").Select(e => (string?)e.Attribute("id"))
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsWhiteSpace));
            if (start is null)
            {
                continue;
            }

            var targets = container.Elements(bpmn + "sequenceFlow")
                .Select(e => ((string?)e.Attribute("targetRef"))?.Trim()).ToHashSet(StringComparer.Ordinal);
            foreach (var node in container.Elements().Where(e => needIncoming.Contains(e.Name.LocalName)).ToList())
            {
                var id = (string?)node.Attribute("id");
                if (!string.IsNullOrEmpty(id) && !id.Any(char.IsWhiteSpace) && !targets.Contains(id))
                {
                    container.Add(new XElement(
                        bpmn + "sequenceFlow",
                        new XAttribute("id", $"auto-in-{id}"),
                        new XAttribute("sourceRef", start),
                        new XAttribute("targetRef", id)));
                    targets.Add(id);
                }
            }
        }

        return document.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Wraps the content of the <c>definitions</c> element.</summary>
    public static string Definitions(string body) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"
                     xmlns:ext="urn:bpmn-engine:ext:1.0"
                     xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                     id="Definitions_1" targetNamespace="http://bpmn.io/schema/bpmn">
        {body}
        </definitions>
        """;
}
