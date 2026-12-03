using System.Text.Json;
using System.Xml.Linq;
using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Expressions;

namespace Engine.Core.Tests.Modeler;

/// <summary>
/// The files the modeler's own test suite writes (<c>modeler/test/roundtrip/</c>, drawn with the real modeler) go
/// through the real parser. The modeler suite proves the files are what the modeler writes; these tests prove the
/// engine accepts them, and says what it says about the invalid ones: one expectation file, read by both suites.
/// </summary>
public sealed class ModelerRoundTripTests
{
    private const string Valid = "valid";
    private const string Resaved = "resaved";
    private const string Invalid = "invalid";
    private const string Bpmn = ".bpmn";
    private const string ExpectationExtension = ".errors.json";

    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    public static TheoryData<string> ValidFiles() => Files(Valid, Bpmn);

    public static TheoryData<string> ResavedFiles() => Files(Resaved, Bpmn);

    public static TheoryData<string> InvalidFiles() => Files(Invalid, Bpmn);

    private static TheoryData<string> Files(string subfolder, string extension)
    {
        var data = new TheoryData<string>();
        foreach (var path in ModelerFiles.RoundTripFilesIn(subfolder, extension))
        {
            data.Add(path);
        }

        return data;
    }

    private static string Describe(IEnumerable<ParseError> errors) =>
        string.Join("; ", errors.Select(e => $"{e.ElementId} {e.Code} {e.Message}"));

    private static IEnumerable<XElement> ElementsOf(IEnumerable<string> paths) =>
        paths.SelectMany(path => XDocument.Parse(ModelerFiles.RoundTrip(path)).Descendants());

    [Fact]
    public void The_build_listed_the_golden_files()
    {
        Assert.NotEmpty(ModelerFiles.RoundTripFilesIn(Valid, Bpmn));
        Assert.NotEmpty(ModelerFiles.RoundTripFilesIn(Resaved, Bpmn));
        Assert.NotEmpty(ModelerFiles.RoundTripFilesIn(Invalid, Bpmn));
    }

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Valid_modeler_file_parses(string file)
    {
        var result = Parser.Parse(ModelerFiles.RoundTrip(file));
        Assert.True(result.Success, Describe(result.Errors));
    }

    // Element support is checked by behavior: the files are the modeler's own drawings, so a kind the contract names
    // that no file holds was never drawn, and nobody has seen the engine accept the modeler's version of it.
    [Fact]
    public void Every_contract_kind_is_in_a_valid_file()
    {
        using var contract = ModelerFiles.Contract();
        var saved = ElementsOf(ModelerFiles.RoundTripFilesIn(Valid, Bpmn)).Select(ElementSignature.Of).ToHashSet();
        var kinds = contract.RootElement.GetProperty("flowElements").EnumerateArray().ToList();

        Assert.NotEmpty(kinds);
        foreach (var kind in kinds)
        {
            Assert.True(saved.Contains(ElementSignature.Of(kind)), $"No valid file holds '{kind.GetProperty("key").GetString()}'.");
        }
    }

    [Fact]
    public void Every_contract_connection_and_artifact_is_in_a_valid_file()
    {
        using var contract = ModelerFiles.Contract();
        var saved = ElementsOf(ModelerFiles.RoundTripFilesIn(Valid, Bpmn)).Select(e => e.Name.LocalName).ToHashSet();
        var listed = ModelerFiles.Strings(contract.RootElement.GetProperty("connections"))
            .Concat(ModelerFiles.Strings(contract.RootElement.GetProperty("artifacts")));

        foreach (var type in listed)
        {
            Assert.True(saved.Contains(ElementSignature.NameOf(type)), $"No valid file holds '{type}'.");
        }
    }

    [Theory]
    [MemberData(nameof(ResavedFiles))]
    public void Resaved_fixture_is_the_same_process(string file)
    {
        var original = ModelerFiles.OriginalOf(file);
        var resaved = ModelerFiles.RoundTrip(file);
        var before = Parser.Parse(original);
        var after = Parser.Parse(resaved);
        Assert.True(before.Success, Describe(before.Errors));
        Assert.True(after.Success, Describe(after.Errors));

        var extensionBefore = ExtensionValues(original).ToList();
        var extensionAfter = ExtensionValues(resaved).ToList();
        var differences = Differences(before.Definition!, after.Definition!)
            .Concat(extensionBefore.Except(extensionAfter).Select(v => $"ext before only: {v}"))
            .Concat(extensionAfter.Except(extensionBefore).Select(v => $"ext after only: {v}"))
            .ToList();

        Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences));
    }

    // What a process is for the engine: the nodes (kind, name, scope, flows in and out) and the flows between them.
    private static IEnumerable<string> Differences(ProcessDefinition before, ProcessDefinition after)
    {
        static string Node(FlowNode node) =>
            $"{node.GetType().Name} '{node.Name}' in '{node.ScopeId}' in [{string.Join(',', node.Incoming)}] out [{string.Join(',', node.Outgoing)}]";
        static string Flow(SequenceFlow flow) => $"{flow.SourceId} -> {flow.TargetId}";

        if (before.Key != after.Key || before.Name != after.Name)
        {
            yield return $"process '{before.Key}' '{before.Name}' became '{after.Key}' '{after.Name}'";
        }

        foreach (var id in before.Nodes.Keys.Union(after.Nodes.Keys))
        {
            var was = before.Nodes.TryGetValue(id, out var b) ? Node(b) : "(none)";
            var now = after.Nodes.TryGetValue(id, out var a) ? Node(a) : "(none)";
            if (was != now)
            {
                yield return $"node {id}: {was} became {now}";
            }
        }

        foreach (var id in before.Flows.Keys.Union(after.Flows.Keys))
        {
            var was = before.Flows.TryGetValue(id, out var b) ? Flow(b) : "(none)";
            var now = after.Flows.TryGetValue(id, out var a) ? Flow(a) : "(none)";
            if (was != now)
            {
                yield return $"flow {id}: {was} became {now}";
            }
        }
    }

    // The values of the engine's own attributes, by element id, read as text.
    private static IEnumerable<string> ExtensionValues(string xml) =>
        XDocument.Parse(xml).Descendants()
            .SelectMany(element => element.Attributes()
                .Where(attribute => attribute.Name.Namespace == BpmnNamespaces.Extension)
                .Select(attribute => $"{(string?)element.Attribute("id")} {attribute.Name.LocalName}={attribute.Value}"));

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Invalid_modeler_file_has_exactly_the_expected_errors(string file)
    {
        using var expected = JsonDocument.Parse(ModelerFiles.RoundTrip(ExpectationOf(file)));
        var wanted = expected.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("elementId").GetString(), e.GetProperty("code").GetString()!))
            .ToList();

        var result = Parser.Parse(ModelerFiles.RoundTrip(file));

        Assert.Equal(wanted, result.Errors.Select(e => (e.ElementId, e.Code)).ToList());
    }

    [Fact]
    public void Every_invalid_file_has_its_expectation_and_back()
    {
        var files = ModelerFiles.RoundTripFilesIn(Invalid, Bpmn).Select(path => path[..^Bpmn.Length]).Order().ToList();
        var expectations = ModelerFiles.RoundTripFilesIn(Invalid, ExpectationExtension).Select(path => path[..^ExpectationExtension.Length]).Order().ToList();

        Assert.NotEmpty(files);
        Assert.Equal(files, expectations);
    }

    private static string ExpectationOf(string invalidFile) => invalidFile[..^Bpmn.Length] + ExpectationExtension;
}
