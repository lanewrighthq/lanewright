using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Engine.Core.Expressions;

namespace Engine.Core.Parsing;

/// <summary>Reads BPMN 2.0 XML, as bpmn.io writes it, into a process definition. It is thread-safe.</summary>
public sealed class BpmnParser(IExpressionCompiler compiler)
{
    /// <summary>
    /// The deepest an element may be nested, the root element being at depth 1. Building the XML tree
    /// takes time that grows with the square of the depth, so a small upload could keep a core busy.
    /// bpmn.io nests only a few levels, plus one for each level of sub-processes.
    /// </summary>
    public const int MaxElementDepth = 256;

    /// <summary>
    /// The longest id any element may have, in characters; the process id is the process key. An id is part of a path
    /// and of unique indexes, and a stored row can name it, so an unbounded one could be deployed and never be read, or
    /// could not be stored at all. A longer id is reported without its value and the element is not read.
    /// </summary>
    public const int MaxIdLength = 255;

    /// <summary>
    /// The most errors a result lists. Every error costs memory and, once sent, bandwidth, and the number of
    /// them grows with the size of the document; past the limit one last error says that more were found.
    /// </summary>
    public const int MaxReportedErrors = 100;

    /// <summary>
    /// A document with one process yields that process, executable or not (bpmn.io marks new processes
    /// as not executable). A document with several needs exactly one that is marked executable.
    /// Bad content does not throw: what is wrong with it is listed in the result.
    /// </summary>
    public ParseResult Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);

        XDocument document;
        try
        {
            if (IsTooDeep(xml))
            {
                return Failure(
                    ParseErrorCodes.InvalidXml,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The document nests elements more than {MaxElementDepth} levels deep."));
            }

            document = Load(xml);
        }
        catch (XmlException exception)
        {
            return Failure(ParseErrorCodes.InvalidXml, exception.Message);
        }

        var processes = ProcessesOf(document);
        if (processes.Count == 0)
        {
            return Failure(ParseErrorCodes.NoProcess, "The document has no BPMN process.");
        }

        if (processes.Count > 1)
        {
            processes = processes.FindAll(IsMarkedExecutable);
            if (processes.Count != 1)
            {
                return Failure(
                    ParseErrorCodes.AmbiguousProcess,
                    "The document has several processes, so exactly one must be marked executable.");
            }
        }

        return new ProcessReader(compiler).Read(processes[0]);
    }

    // The document comes from outside: a DTD, and with it every kind of entity, is refused.
    private static XmlReader CreateReader(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            CloseInput = true,
        };
        return XmlReader.Create(new StringReader(xml), settings);
    }

    // A pass of its own, which stops at the first element that is too deep, before any tree is built.
    private static bool IsTooDeep(string xml)
    {
        using var reader = CreateReader(xml);
        while (reader.Read())
        {
            // The reader gives the root element depth 0.
            if (reader.NodeType == XmlNodeType.Element && reader.Depth >= MaxElementDepth)
            {
                return true;
            }
        }

        return false;
    }

    private static XDocument Load(string xml)
    {
        using var reader = CreateReader(xml);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static List<XElement> ProcessesOf(XDocument document) =>
        document.Root is { } root && root.Name == BpmnNamespaces.Model + "definitions"
            ? [.. root.Elements(BpmnNamespaces.Model + "process")]
            : [];

    private static bool IsMarkedExecutable(XElement process) =>
        process.Attribute("isExecutable")?.Value.Trim() is "true" or "1";

    private static ParseResult Failure(string code, string message) =>
        new(null, [new ParseError(null, code, message)]);
}
