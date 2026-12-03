using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Expressions;
using Engine.LoadTests;
using Engine.LoadTests.Processes;

namespace Engine.Integration.Tests.Load;

public sealed class LoadProcessTests
{
    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    private static ProcessDefinition Parse(string xml)
    {
        var result = Parser.Parse(xml);
        Assert.True(result.Success, string.Join("; ", result.Errors.Select(e => $"{e.ElementId} {e.Code} {e.Message}")));
        return result.Definition!;
    }

    [Theory]
    [InlineData(LoadProcesses.MainKey)]
    [InlineData(LoadProcesses.ParallelKey)]
    public void Load_processes_parse_without_errors(string key)
    {
        var xml = key == LoadProcesses.MainKey ? LoadProcesses.MainXml : LoadProcesses.ParallelXml;

        Assert.Equal(key, Parse(xml).Key);
    }

    [Fact]
    public void Main_process_has_the_ids_the_constants_name()
    {
        var definition = Parse(LoadProcesses.MainXml);

        Assert.IsType<UserTask>(definition.Nodes[LoadProcesses.Review]);
        Assert.IsType<UserTask>(definition.Nodes[LoadProcesses.Approve]);
        Assert.IsType<IntermediateTimerCatchEvent>(definition.Nodes[LoadProcesses.Wait]);
        Assert.IsType<BoundaryTimerEvent>(definition.Nodes[LoadProcesses.Sla]);
        Assert.Equal(LoadProcesses.HandlerType, Assert.IsType<ServiceTask>(definition.Nodes[LoadProcesses.Notify]).HandlerType);
    }

    [Fact]
    public void Parallel_process_forks_into_the_spec_branch_count()
    {
        var definition = Parse(LoadProcesses.ParallelXml);

        var services = definition.Nodes.Values.OfType<ServiceTask>().ToList();
        Assert.Equal(SpecTargets.MaxParallelBranches, services.Count);
        Assert.All(services, service => Assert.Equal(LoadProcesses.HandlerType, service.HandlerType));
        Assert.Equal(2, definition.Nodes.Values.OfType<ParallelGateway>().Count());
    }
}
