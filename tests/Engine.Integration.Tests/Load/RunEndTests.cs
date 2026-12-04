using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests;
using Engine.LoadTests.Results;
using Engine.LoadTests.Running;

namespace Engine.Integration.Tests.Load;

/// <summary>A run whose nodes fail it: the run still ends with a result file, and the result says what went wrong.</summary>
public sealed class RunEndTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    // A short run: the window only has to begin and end.
    private static readonly string[] ProfileArguments =
    [
        "--Load:ActiveInstances=40",
        "--Load:CommandsPerSecond=20",
        "--Load:WarmUp=00:00:01",
        "--Load:Duration=00:00:03",
        "--Load:TimelineInterval=00:00:01",
    ];

    [Fact]
    public async Task A_node_that_stops_answering_in_the_window_gives_an_invalid_result_file_and_no_crash()
    {
        await using var bench = await LoadBench.StartAsync(Database, ProfileArguments, Ct);
        await using var dying = await StubNode.StartAsync(diesAtReset: true, new([], [], [], await bench.NodeInfoAsync(Ct)), Ct);
        var console = new StringWriter();

        var outcome = await RunOrchestrator.RunAsync(bench.Inputs(Database, ProfileArguments, "dying-node", bench.Node, dying.Url), console, Ct);

        Assert.Equal(LoadProgram.Refused, outcome.ExitCode);
        var result = Assert.Single(outcome.Results);
        Assert.False(result.IsValid);
        Assert.Contains(result.Problems, problem => problem.Contains("could not be", StringComparison.Ordinal));
        Assert.Empty(result.Verdicts);
        var file = ResultFile.Deserialize(await File.ReadAllTextAsync(Path.Combine(outcome.Directory, ResultFile.ResultName + ".json"), Ct));
        Assert.Equal(result.Problems, file.Problems);
        Assert.NotEmpty(file.Client);
    }

    [Theory]
    [InlineData(@"..\..\x")]
    [InlineData("../x")]
    [InlineData(@"C:\x")]
    [InlineData("..")]
    [InlineData("")]
    public void A_run_id_that_is_not_a_plain_folder_name_is_refused(string runId)
    {
        Assert.Throws<ArgumentException>(() => RunOrchestrator.RequireRunId(runId));
    }

    [Fact]
    public void A_run_id_of_the_tools_own_form_is_a_folder_name()
    {
        RunOrchestrator.RequireRunId("20261203-101010-baseline");
        RunOrchestrator.RequireRunId("mini");
        RunOrchestrator.RequireRunId(null);
    }

    [Fact]
    public void The_end_of_a_window_waits_as_long_as_one_statement_of_the_tool_may_take()
    {
        Assert.True(RunOrchestrator.CollectTimeout > RunOrchestrator.StatsSettle + Engine.LoadTests.Database.StatsDataSource.CommandTimeout);
    }
}
