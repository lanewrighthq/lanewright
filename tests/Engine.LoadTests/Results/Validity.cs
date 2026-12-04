using System.Globalization;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Results;

/// <summary>
/// The rules that make a run <c>invalid</c>: a run with a problem gets no verdicts (exit code 2). Each problem is one sentence.
/// A number from a run that was not what it claims to be must never read as a result.
/// </summary>
internal static class Validity
{
    /// <summary>
    /// The value of <see cref="EnvironmentInfo.Server"/> that <c>env/load.ps1</c> passes for the server it prepares: the local PostgreSQL
    /// service with the settings of D3 checked and the extension in every load database. There a missing extension is a setup error (J3).
    /// </summary>
    public const string PreparedServer = "local-service";

    /// <summary>
    /// The value of <see cref="EnvironmentInfo.Server"/> of a test that runs the tool in its own process against a test server, which
    /// may run with durability off: the K108 rule is skipped and the report says so. The command line refuses it (<c>RunCommand</c>), so
    /// a real run never carries it.
    /// </summary>
    public const string ThrowAwayServer = "throw-away-test-server";

    /// <summary>The settings that must be <c>on</c> in every load run (K108); <c>env/load.ps1</c> checks them before it starts one as well.</summary>
    public static readonly string[] DurabilitySettings = ["fsync", "synchronous_commit", "full_page_writes"];

    private const string On = "on";

    /// <returns>The problems the run had while it ran (<see cref="RunResult.Problems"/>) and those the rules find in its numbers; empty when it is valid.</returns>
    public static IReadOnlyList<string> Check(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var problems = new List<string>(result.Problems);
        problems.AddRange(CheckDriver(result.Client, result.SendLagLimit, result.GeneratorSendLagP99));
        if (result.Hosts.Count < result.Environment.Nodes)
        {
            problems.Add($"A node's metrics are missing: {result.Hosts.Count} of {result.Environment.Nodes} nodes answered.");
        }

        var applied = HostNumbers.Applied(result.Hosts);
        if (result.Hosts.Count > 0 && applied == 0)
        {
            problems.Add("The nodes applied no command in the window.");
        }

        // The second line behind the node check before the run: commands the database did not see were applied somewhere else.
        if (result.Database.Commands > 0 && result.Database.RowsWrittenPerCommand == 0)
        {
            problems.Add(
                $"The nodes applied {result.Database.Commands:N0} commands and the database saw no row written: the nodes are on another database.");
        }

        if (ScenarioCatalog.Get(result.Scenario).MixCheck && applied > 0)
        {
            problems.AddRange(CheckMix(result.MeasuredMix));
        }

        var drift = result.ActiveBefore == 0 ? 0 : Math.Abs(result.ActiveAfter - result.ActiveBefore) / (double)result.ActiveBefore;
        if (drift > RunRules.PopulationDrift)
        {
            problems.Add(
                $"The active instances moved from {result.ActiveBefore:N0} to {result.ActiveAfter:N0} ({drift:P0}; the limit is {RunRules.PopulationDrift:P0}): the workload is not stationary.");
        }

        // K108: a number measured with one of these off is a false number, however the run was started.
        var durabilityChecked = result.Environment.Server != ThrowAwayServer;
        foreach (var setting in DurabilitySettings.Where(setting => durabilityChecked && result.Environment.PostgresSettings.GetValueOrDefault(setting) != On))
        {
            problems.Add($"The server ran with {setting} = '{result.Environment.PostgresSettings.GetValueOrDefault(setting) ?? "unknown"}'; a load run needs it on (K108).");
        }

        if (result.Environment.Server == PreparedServer && result.Database.Statements is null)
        {
            problems.Add("pg_stat_statements is not installed in this database.");
        }

        // A stored result already holds the problems the rules found the first time: each is listed once.
        return [.. problems.Distinct()];
    }

    /// <returns>The problems of the generator itself: calls that were dropped, actions that found no work, a generator that lagged.</returns>
    /// <param name="sendLagLimit">The send lag p99 above which the generator lagged; <see cref="OpenLoopDriver.SelfCheckLimit"/> unless the result says otherwise.</param>
    /// <param name="generatorSendLagP99">The send lag p99 over every call of the window (J14).</param>
    public static IReadOnlyList<string> CheckDriver(IReadOnlyList<ActionStats> stats, TimeSpan? sendLagLimit = null, TimeSpan generatorSendLagP99 = default)
    {
        ArgumentNullException.ThrowIfNull(stats);

        var limit = sendLagLimit ?? OpenLoopDriver.SelfCheckLimit;
        var problems = new List<string>();
        foreach (var action in stats)
        {
            if (action.Dropped > 0)
            {
                problems.Add($"{action.Name}: {action.Dropped:N0} calls were dropped (too many in flight): the generator could not keep the schedule.");
            }

            if (action.Abandoned > 0)
            {
                problems.Add($"{action.Name}: {action.Abandoned:N0} calls were still running when the run stopped waiting for them (abandoned).");
            }

            if (action.Sent > 0 && (double)action.Refused / action.Sent > RunRules.RefusedShareLimit)
            {
                problems.Add(
                    $"{action.Name}: {action.Refused:N0} of {action.Sent:N0} calls were refused because the task was claimed or gone "
                    + $"(more than {RunRules.RefusedShareLimit:P1}): a task was handed out twice, or the workload races with itself.");
            }

            if (action.Starved > 0)
            {
                problems.Add($"{action.Name}: {action.Starved:N0} calls found no task to work on (starved): the mix of the window is not the mix asked for.");
            }

            if (action.FirstFault is not null)
            {
                problems.Add($"{action.Name}: an action threw an exception, which is a fault of the tool ({action.FirstFault}).");
            }
        }

        if (generatorSendLagP99 > limit)
        {
            problems.Add(
                $"The generator lagged: its send lag p99 was {generatorSendLagP99.TotalMilliseconds.ToString("N2", CultureInfo.InvariantCulture)} ms over all calls; the limit is {limit.TotalMilliseconds.ToString("N2", CultureInfo.InvariantCulture)} ms.");
        }

        return problems;
    }

    /// <returns>One problem for each class of commands whose measured share is further from the spec's than <see cref="RunRules.MixTolerance"/>.</returns>
    public static IEnumerable<string> CheckMix(MixShares measured)
    {
        ArgumentNullException.ThrowIfNull(measured);

        var spec = SpecTargets.Mix;
        foreach (var (name, actual, wanted) in new[]
        {
            ("start", measured.Start, spec.Start),
            ("complete", measured.Complete, spec.Complete),
            ("timer/job", measured.TimerJob, spec.TimerJob),
            ("other", measured.Other, spec.Other),
        })
        {
            if (Math.Abs(actual - wanted) > RunRules.MixTolerance)
            {
                yield return $"The share of {name} commands was {actual:P1}; the spec's mix asks for {wanted:P0} within {RunRules.MixTolerance * 100:0} points.";
            }
        }
    }
}
