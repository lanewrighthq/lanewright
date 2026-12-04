using System.Globalization;
using System.Text;
using Engine.LoadTests.Database;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Results;

/// <summary>The report of one result as Markdown. It holds numbers of the result file only, and starts with the label.</summary>
internal static class MarkdownReport
{
    private const int StatementsShown = 15;
    private const int QueryWidth = 160;

    /// <param name="compareWith">An earlier result of the same scenario; the report then has a table of differences.</param>
    public static string Write(RunResult result, RunResult? compareWith = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var text = new StringBuilder();
        text.AppendLine(LabelLine(result.Label)).AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"# Load run: {result.Scenario} on profile {result.Profile}").AppendLine();
        AppendRun(text, result);
        AppendVerdicts(text, result);
        AppendClient(text, result);
        AppendEngine(text, result);
        AppendDatabase(text, result);
        if (compareWith is not null)
        {
            AppendComparison(text, result, compareWith);
        }

        AppendTimeline(text, result);
        return text.ToString();
    }

    /// <summary>The first line of every report (D5): only a reference run may say the target is met.</summary>
    public static string LabelLine(string label) => label switch
    {
        Labels.Reference => "REFERENCE: PostgreSQL alone on hardware like the spec's, the nodes and the generator elsewhere.",
        _ => "INDICATIVE: one laptop, not a production number. The spec's target is met or not met on a reference environment only.",
    };

    private static void AppendRun(StringBuilder text, RunResult result)
    {
        var environment = result.Environment;
        text.AppendLine("## Run").AppendLine();
        text.AppendLine("| | |").AppendLine("|---|---|");
        Row(text, "commit", environment.Commit);
        Row(text, "started", result.StartedAt.ToString("u", CultureInfo.InvariantCulture));
        Row(text, "window", $"{result.Window.TotalSeconds:N0} s at {result.IntendedRate:N0} commands/s intended (factor {result.RateFactor:N2}), warm-up {result.Settings.WarmUp.TotalSeconds:N0} s");
        Row(text, "active instances", $"{result.ActiveBefore:N0} before, {result.ActiveAfter:N0} after");
        Row(text, "generator self-check p99", $"{result.SelfCheckP99.TotalMilliseconds:N3} ms");
        Row(text, "generator send lag p99 (all calls)", $"{result.GeneratorSendLagP99.TotalMilliseconds:N3} ms (limit {result.SendLagLimit.TotalMilliseconds:N2} ms)");
        Row(text, "cpu", $"{environment.Cpu}, {environment.LogicalCores} logical cores");
        Row(text, "memory", $"{(double)environment.RamBytes / Disk.DiskBudget.BytesPerGb:N1} GiB");
        Row(text, "os", environment.Os);
        Row(
            text,
            "server",
            $"PostgreSQL {environment.PostgresVersion} ({environment.Server}){(environment.Server == Validity.ThrowAwayServer ? "; durability (K108) not checked: a test server" : string.Empty)}");
        Row(text, "nodes", $"{environment.Nodes}: {environment.Topology}");
        Row(text, "build", environment.Build);
        text.AppendLine();
        text.AppendLine("PostgreSQL settings: " + string.Join(", ", environment.PostgresSettings.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"))).AppendLine();
    }

    private static void AppendVerdicts(StringBuilder text, RunResult result)
    {
        if (!result.IsValid)
        {
            text.AppendLine("## INVALID: no verdicts").AppendLine();
            foreach (var problem in result.Problems)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"- {problem}");
            }

            text.AppendLine();
            return;
        }

        text.AppendLine("## Verdicts").AppendLine();
        text.AppendLine("| verdict | value | limit | result |").AppendLine("|---|---|---|---|");
        foreach (var verdict in result.Verdicts)
        {
            var value = verdict.Value is { } measured ? $"{measured:N2} {verdict.Unit}" : verdict.Insufficient ? "insufficient samples" : "not measured";
            text.AppendLine(CultureInfo.InvariantCulture, $"| {verdict.Name} | {value} | {verdict.Limit:N2} {verdict.Unit} | {(verdict.Pass ? "pass" : "FAIL")} |");
        }

        text.AppendLine().AppendLine(Verdicts.ScopeNote).AppendLine();
    }

    private static void AppendClient(StringBuilder text, RunResult result)
    {
        text.AppendLine("## Client (latency from the due time)").AppendLine();
        text.AppendLine("| action | class | intended/s | sent | ok | refused | failed | starved | skipped | dropped | p50 ms | p95 ms | p99 ms | max ms | send lag p99 ms |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var action in result.Client)
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"| {action.Name} | {action.Class} | {action.IntendedRate:N1} | {action.Sent:N0} | {action.Ok:N0} | {action.Refused:N0} | {action.Failed:N0} | {action.Starved:N0} | {action.Skipped:N0} | {action.Dropped:N0} "
                + $"| {Ms(action.P50)} | {Ms(action.P95)} | {Ms(action.P99)} | {Ms(action.Max)} | {Ms(action.SendLagP99)} |");
        }

        text.AppendLine();
        if (result.ClientFailures.Count > 0)
        {
            text.AppendLine("Failures by action and status: " + string.Join(", ", result.ClientFailures.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} x {pair.Value:N0}"))).AppendLine();
        }
    }

    private static void AppendEngine(StringBuilder text, RunResult result)
    {
        var applied = HostNumbers.AppliedByCommand(result.Hosts);
        var total = applied.Values.Sum();
        text.AppendLine("## Engine (the nodes' own meters)").AppendLine();
        text.AppendLine("| command | applied | share | duration p99 ms |").AppendLine("|---|---|---|---|");
        foreach (var (command, count) in applied.OrderByDescending(pair => pair.Value))
        {
            var p99 = HostNumbers.CommandP99(result.Hosts, command);
            text.AppendLine(CultureInfo.InvariantCulture, $"| {command} | {count:N0} | {(total == 0 ? 0 : (double)count / total):P1} | {(p99 is { } seconds ? (seconds * 1000).ToString("N2", CultureInfo.InvariantCulture) : "n/a")} |");
        }

        text.AppendLine();
        var mix = result.MeasuredMix;
        text.AppendLine(
            CultureInfo.InvariantCulture,
            $"Measured mix: start {mix.Start:P1}, complete {mix.Complete:P1}, timer/job {mix.TimerJob:P1}, other {mix.Other:P1} "
            + $"(spec {SpecTargets.Mix.Start:P0}, {SpecTargets.Mix.Complete:P0}, {SpecTargets.Mix.TimerJob:P0}, {SpecTargets.Mix.Other:P0}).");
        text.AppendLine(CultureInfo.InvariantCulture, $"Reads of ended instances: {result.Feed.EndedReadsAsked:N0} asked for, {result.Feed.EndedReadsAsked - result.Feed.EndedReadsFallback:N0} really of an ended instance, {result.Feed.EndedReadsFallback:N0} read a recent instance because none had ended yet.");
        text.AppendLine(CultureInfo.InvariantCulture, $"Conflicts: {HostNumbers.Conflicts(result.Hosts):N0}. Jobs acquired: {HostNumbers.Sum(result.Hosts, InstrumentNames.JobsAcquired):N0}. History events dispatched: {HostNumbers.Sum(result.Hosts, InstrumentNames.OutboxDispatched):N0}.");
        foreach (var delay in result.Hosts.SelectMany(host => host.Histograms).Where(histogram => histogram.Instrument == InstrumentNames.JobDelay && histogram.Count > 0))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Job delay, kind {delay.Tags.GetValueOrDefault(InstrumentNames.Tags.Kind)}: p50 {delay.P50 * 1000:N1} ms, p99 {delay.P99 * 1000:N1} ms, max {delay.Max * 1000:N1} ms ({delay.Count:N0} jobs).");
        }

        foreach (var lag in result.Hosts.SelectMany(host => host.Histograms).Where(histogram => histogram.Instrument == InstrumentNames.HandlerLag))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Handler lane delay, tenant {lag.Tags.GetValueOrDefault(InstrumentNames.Tags.Tenant)}: p50 {lag.P50 * 1000:N1} ms, p99 {lag.P99 * 1000:N1} ms ({lag.Count:N0} jobs).");
        }

        text.AppendLine("All operations of the node per applied command (the Npgsql operation count) are in the result file.").AppendLine();
    }

    private static void AppendDatabase(StringBuilder text, RunResult result)
    {
        var database = result.Database;
        text.AppendLine("## Database (statistics views, diffed, never reset)").AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"- applied commands: {database.Commands:N0}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- rows written per command (mean, {string.Join(", ", StatSql.CommandTables)}): {Number(database.RowsWrittenPerCommand)}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- engine statements per command: {Number(database.StatementsPerCommand)}; the driver's reset statements per command: {Number(database.ResetStatementsPerCommand)}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- WAL (server-wide: every database of the server writes into it): {Mib(database.WalBytes)} MiB, {Number(database.WalBytesPerCommand)} bytes per command, {database.WalFullPageImages:N0} full-page images, write {database.WalWriteMs:N0} ms, sync {database.WalSyncMs:N0} ms");
        text.AppendLine(CultureInfo.InvariantCulture, $"- commits {database.Commits:N0}, rollbacks {database.Rollbacks:N0}, deadlocks {database.Deadlocks:N0}; checkpoints (server-wide) timed {database.CheckpointsTimed:N0}, requested {database.CheckpointsRequested:N0}");
        text.AppendLine().AppendLine("| table | inserts | updates | HOT % | deletes | live rows | dead rows | size before MiB | size after MiB | index after MiB |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var table in database.Tables)
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"| {table.Name} | {table.Inserts:N0} | {table.Updates:N0} | {table.HotRatio:P0} | {table.Deletes:N0} | {table.LiveRows:N0} | {table.DeadRows:N0} "
                + $"| {Mib(table.TotalBytesBefore)} | {Mib(table.TotalBytesAfter)} | {Mib(table.IndexBytesAfter)} |");
        }

        text.AppendLine();
        if (database.Statements is null)
        {
            text.AppendLine("pg_stat_statements is not available in this database: the statement list is empty, and the verdicts that need it are not measured.").AppendLine();
            return;
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"Top {StatementsShown} statements by total time (the normalized text, no value):").AppendLine();
        text.AppendLine("| calls | total ms | mean ms | rows | statement |").AppendLine("|---|---|---|---|---|");
        foreach (var statement in database.Statements.Take(StatementsShown))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"| {statement.Calls:N0} | {statement.TotalMs:N0} | {statement.MeanMs:N3} | {statement.Rows:N0} | {Cell(statement.Query)} |");
        }

        text.AppendLine();
    }

    private static void AppendComparison(StringBuilder text, RunResult result, RunResult before)
    {
        text.AppendLine("## Compared with the earlier result").AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"Earlier: {before.Scenario} on {before.Profile}, commit {before.Environment.Commit}, started {before.StartedAt:u}. A difference below {RunRules.MinEffect:P0} is not called a change.").AppendLine();
        text.AppendLine("| number | earlier | this run | difference | |").AppendLine("|---|---|---|---|---|");
        foreach (var (name, earlier, now) in Comparable(result, before))
        {
            var difference = earlier is { } was && now is { } current && was != 0 ? (current - was) / Math.Abs(was) : (double?)null;
            var verdict = difference is { } change ? (Math.Abs(change) < RunRules.MinEffect ? "no change" : change > 0 ? "higher" : "lower") : "n/a";
            text.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {Number(earlier)} | {Number(now)} | {(difference is { } shown ? shown.ToString("P1", CultureInfo.InvariantCulture) : "n/a")} | {verdict} |");
        }

        text.AppendLine();
    }

    private static IEnumerable<(string Name, double? Earlier, double? Now)> Comparable(RunResult now, RunResult before)
    {
        foreach (var name in new[] { Verdicts.ClientCommandP99, Verdicts.EngineCommandP99, Verdicts.TimerDriftP99, Verdicts.RowsPerCommand, Verdicts.Rate })
        {
            yield return (name, ValueOf(before, name), ValueOf(now, name));
        }

        yield return ("statements per command", before.Database.StatementsPerCommand, now.Database.StatementsPerCommand);
        yield return ("WAL bytes per command", before.Database.WalBytesPerCommand, now.Database.WalBytesPerCommand);
    }

    private static double? ValueOf(RunResult result, string verdict) => result.Verdicts.FirstOrDefault(other => other.Name == verdict)?.Value;

    private static void AppendTimeline(StringBuilder text, RunResult result)
    {
        if (result.Timeline.Count == 0)
        {
            return;
        }

        text.AppendLine("## Timeline of the window").AppendLine();
        text.AppendLine("| at s | applied commands | conflicts | outbox backlog (statistics) | job delay p99 ms | WAL MiB (server-wide) | dead rows | sessions waiting |")
            .AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var point in result.Timeline)
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"| {point.At.TotalSeconds:N0} | {point.AppliedCommands:N0} | {point.Conflicts:N0} | {point.OutboxBacklog:N0} | {point.JobDelayP99Seconds * 1000:N1} | {Mib(point.WalBytes)} | {point.DeadRows:N0} | {point.SessionsWaiting} |");
        }

        text.AppendLine();
        text.AppendLine("The outbox backlog is the table statistics (inserts minus deletes since the first sample plus the live rows then): the engine's own gauge stops at 10 000 and freezes while dispatching fails (M7).");
    }

    private static void Row(StringBuilder text, string name, string value) => text.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {value} |");

    private static string Ms(TimeSpan value) => value.TotalMilliseconds.ToString("N2", CultureInfo.InvariantCulture);

    private const double BytesPerMib = 1 << 20;

    private static string Mib(double bytes) => (bytes / BytesPerMib).ToString("N1", CultureInfo.InvariantCulture);

    private static string Number(double? value) => value is { } number ? number.ToString("N2", CultureInfo.InvariantCulture) : "n/a";

    // A statement in a table cell: one line, no pipe, not longer than a screen.
    private static string Cell(string query)
    {
        var line = QueryText.OneLine(query).Replace("|", "\\|", StringComparison.Ordinal);
        return line.Length <= QueryWidth ? line : line[..QueryWidth] + "...";
    }
}
