using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Running;
using Npgsql;

namespace Engine.Integration.Tests.Load;

/// <summary>A run checks its nodes before the first request: the database they are on, and the handler the scenario needs.</summary>
public sealed class NodeCheckTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string RunDatabase = "engine_load_run_ci1";

    private static readonly string[] ProfileArguments = ["--Load:ActiveInstances=40", "--Load:WarmUp=00:00:01", "--Load:Duration=00:00:02"];

    private static MetricsSnapshot Node(
        string database = RunDatabase, string roles = "api,worker", LoadHandlerMode mode = LoadHandlerMode.Noop, double? traces = null) =>
        new([], [], [], new NodeInfo(database, roles, mode, TimeSpan.Zero, [], traces));

    private static ScenarioInfo Scenario(string name) => ScenarioCatalog.Get(name);

    [Fact]
    public void Nodes_on_the_runs_database_with_the_default_handler_are_what_a_baseline_needs()
    {
        Assert.Empty(NodeCheck.Problems([Node(), Node(roles: "worker")], RunDatabase, Scenario(ScenarioCatalog.Baseline)));
    }

    [Fact]
    public void A_node_on_another_database_or_one_that_does_not_say_is_refused()
    {
        Assert.Contains("engine_load_run_ci2", Assert.Single(NodeCheck.Problems([Node(), Node("engine_load_run_ci2")], RunDatabase, Scenario(ScenarioCatalog.Baseline))), StringComparison.Ordinal);
        Assert.Single(NodeCheck.Problems([new MetricsSnapshot([], [], [])], RunDatabase, Scenario(ScenarioCatalog.Baseline)));
    }

    [Fact]
    public void The_handler_of_a_worker_must_be_the_scenarios_and_an_api_node_runs_none()
    {
        var slow = Scenario(ScenarioCatalog.SlowHandler);
        var handler = NodeCheck.HandlerOf(slow);
        var started = new MetricsSnapshot([], [], [], new NodeInfo(RunDatabase, "worker", handler.Mode, handler.Delay, handler.Tenants, null));

        Assert.Equal(LoadHandlerMode.Ignore, handler.Mode);
        Assert.Empty(NodeCheck.Problems([Node(roles: "api"), started], RunDatabase, slow));
        Assert.Contains("slow-handler", Assert.Single(NodeCheck.Problems([Node(roles: "worker")], RunDatabase, slow)), StringComparison.Ordinal);
        Assert.Single(NodeCheck.Problems([started], RunDatabase, Scenario(ScenarioCatalog.Baseline)));
        Assert.Equal([Population.TenantName(1)], NodeCheck.HandlerOf(Scenario(ScenarioCatalog.Fairness)).Tenants);
    }

    [Fact]
    public void Sampled_traces_belong_to_the_telemetry_scenario_only()
    {
        Assert.Single(NodeCheck.Problems([Node(traces: 0.1)], RunDatabase, Scenario(ScenarioCatalog.Baseline)));
        Assert.Empty(NodeCheck.Problems([Node(traces: 0.1)], RunDatabase, Scenario(ScenarioCatalog.Telemetry)));
    }

    [Fact]
    public async Task A_load_node_says_its_database_its_roles_and_its_handler()
    {
        await using var bench = await LoadBench.StartAsync(Database, ProfileArguments, Ct, "--Load:Handler:Mode=Slow", "--Load:Handler:Delay=00:00:01");

        var node = await bench.NodeInfoAsync(Ct);

        Assert.Equal(new NpgsqlConnectionStringBuilder(Database.ConnectionString).Database, node.Database);
        Assert.Equal("api,worker", node.Roles);
        Assert.Equal(LoadHandlerMode.Slow, node.HandlerMode);
        Assert.Equal(TimeSpan.FromSeconds(1), node.HandlerDelay);
        Assert.Null(node.TraceSampleRatio);
    }

    [Fact]
    public async Task A_run_is_refused_before_its_first_request_when_a_node_is_on_another_database_or_lacks_the_scenarios_handler()
    {
        await using var bench = await LoadBench.StartAsync(Database, ProfileArguments, Ct);
        var info = await bench.NodeInfoAsync(Ct);
        await using var elsewhere = await StubNode.StartAsync(diesAtReset: false, new([], [], [], info with { Database = "engine_load_run_other" }), Ct);
        var instancesBefore = await ScalarAsync<long>("SELECT count(*) FROM process_instance");

        var console = new StringWriter();
        var outcome = await RunOrchestrator.RunAsync(bench.Inputs(Database, ProfileArguments, "elsewhere", bench.Node, elsewhere.Url), console, Ct);

        Assert.Equal(LoadProgram.Refused, outcome.ExitCode);
        Assert.Equal(string.Empty, outcome.Directory);
        Assert.Contains("engine_load_run_other", console.ToString(), StringComparison.Ordinal);

        // The node runs the default handler; slow-handler needs one that ignores its token.
        console = new StringWriter();
        outcome = await RunOrchestrator.RunAsync(bench.Inputs(Database, ProfileArguments, "no-handler") with { Scenario = ScenarioCatalog.SlowHandler }, console, Ct);

        Assert.Equal(LoadProgram.Refused, outcome.ExitCode);
        Assert.Contains(ScenarioCatalog.SlowHandler, console.ToString(), StringComparison.Ordinal);
        Assert.Equal(instancesBefore, await ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        Assert.False((await Engine.LoadTests.Seeding.DatasetFile.ReadAsync(bench.Artifacts, LoadBench.DatasetName, Ct))!.Used, "A refused run spent the dataset.");
    }
}
