using System.Globalization;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Profiles;
using Microsoft.Extensions.Configuration;

namespace Engine.LoadTests.Running;

/// <summary>
/// Before the first request: every node is on the run's database and was started with what the scenario needs. The nodes are
/// started by hand; nodes on another database, or without the scenario's handler, would give a valid result of something else.
/// </summary>
internal static class NodeCheck
{
    /// <returns>One sentence per node that is not what the run needs; empty when all are.</returns>
    public static IReadOnlyList<string> Problems(IReadOnlyList<MetricsSnapshot> nodes, string database, ScenarioInfo scenario)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(scenario);

        var handler = HandlerOf(scenario);
        var problems = new List<string>();
        foreach (var (node, number) in nodes.Select((snapshot, index) => (snapshot.Node, index + 1)))
        {
            if (node is null)
            {
                problems.Add($"Node {number} does not say what it runs with: start it with this version of the tool.");
                continue;
            }

            if (node.Database != database)
            {
                problems.Add($"Node {number} is on the database {node.Database}, the run on {database}.");
            }

            if (node.RunsJobs && !SameHandler(node, handler))
            {
                problems.Add(
                    $"Node {number} runs the handler {Describe(node.HandlerMode, node.HandlerDelay, node.HandlerTenants)}; the scenario '{scenario.Name}' needs "
                    + $"{Describe(handler.Mode, handler.Delay, handler.Tenants)} ({ArgumentsOf(scenario)}).");
            }

            // Telemetry is run once for each variant, sampled traces among them; every other scenario measures the host as deployed.
            if (scenario.Name != ScenarioCatalog.Telemetry && node.TraceSampleRatio is { } ratio)
            {
                problems.Add(
                    $"Node {number} samples traces at {ratio.ToString(CultureInfo.InvariantCulture)}; only the scenario '{ScenarioCatalog.Telemetry}' changes the sampling.");
            }
        }

        return problems;
    }

    /// <summary>The handler the scenario's host arguments make, over the handler's defaults.</summary>
    public static LoadHandlerOptions HandlerOf(ScenarioInfo scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        return new ConfigurationBuilder().AddCommandLine([.. scenario.HostArguments]).Build()
            .GetSection(LoadHandlerOptions.Section).Get<LoadHandlerOptions>() ?? new LoadHandlerOptions();
    }

    private static bool SameHandler(NodeInfo node, LoadHandlerOptions handler) =>
        node.HandlerMode == handler.Mode
        && (node.HandlerMode == LoadHandlerMode.Noop || node.HandlerDelay == handler.Delay)
        && node.HandlerTenants.SequenceEqual(handler.Tenants);

    private static string Describe(LoadHandlerMode mode, TimeSpan delay, IReadOnlyList<string> tenants) =>
        $"{mode} (delay {delay}, tenants {(tenants.Count == 0 ? "all" : string.Join(",", tenants))})";

    private static string ArgumentsOf(ScenarioInfo scenario) =>
        scenario.HostArguments.Count == 0 ? "no host arguments" : string.Join(" ", scenario.HostArguments);
}
