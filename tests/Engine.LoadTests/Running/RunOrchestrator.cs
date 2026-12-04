using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Engine.LoadTests.Client;
using Engine.LoadTests.Database;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Seeding;
using Engine.LoadTests.Workloads;
using Npgsql;

namespace Engine.LoadTests.Running;

/// <summary>What a run is asked to do and against what.</summary>
/// <param name="ProfileName">Empty: the profile the dataset was seeded for.</param>
/// <param name="ApiNodes">Where the requests go; <paramref name="HostNodes"/> are all the nodes, whose metrics are read.</param>
/// <param name="Server">Where PostgreSQL runs, as the operator says: <see cref="Validity.PreparedServer"/> from <c>load.ps1</c>, or <c>native</c>.</param>
internal sealed record RunInputs(
    string ConnectionString,
    string ArtifactsDirectory,
    string Commit,
    string Scenario,
    string? ProfileName,
    string[] ProfileArguments,
    IReadOnlyList<Uri> ApiNodes,
    IReadOnlyList<Uri> HostNodes,
    LoadTokens Tokens,
    string Server,
    string Topology,
    string? RunId)
{
    /// <summary>False only in tests, whose databases have the names of the test fixture.</summary>
    public bool RequireLoadDatabase { get; init; } = true;

    /// <summary>The name the dataset file is kept under; the database's own when empty.</summary>
    public string? DatasetName { get; init; }

    /// <summary>The send lag p99 that makes a run invalid; <see cref="OpenLoopDriver.SelfCheckLimit"/> when empty. Only a test that hosts the nodes in the generator's own process sets it.</summary>
    public TimeSpan? SendLagLimit { get; init; }

    /// <summary>The send lag limit of the run: the one it was told, or the self-check limit.</summary>
    public TimeSpan EffectiveSendLagLimit => SendLagLimit ?? OpenLoopDriver.SelfCheckLimit;
}

/// <param name="Directory">Where the files were written; empty when the run was refused before it began.</param>
internal sealed record RunOutcome(int ExitCode, IReadOnlyList<RunResult> Results, string Directory);

/// <summary>
/// One run, from the checks to the files (Task 2, Step 3): guard, dataset check, self-check, tokens, warm-up, window, snapshots,
/// validity, verdicts, the result and the report. A run that is refused sends no request. A run that is cancelled still writes what it has,
/// as an invalid result.
/// </summary>
internal static partial class RunOrchestrator
{
    // A folder name: letters, digits, '-' and '_', no separator, no dot (so no "..").
    private const string RunIdText = "^[A-Za-z0-9][A-Za-z0-9_-]{0,79}\\z";

    /// <summary>
    /// How long to wait after the window before the second read of the statistics views: a backend flushes its counters to the shared
    /// statistics about once a second, and the last second of the window must be in them.
    /// </summary>
    public static readonly TimeSpan StatsSettle = TimeSpan.FromSeconds(3);

    /// <summary>The later steps of a ramp settle for this fraction of the warm-up.</summary>
    public const int StepSettleDivisor = 4;

    private const string RunIdFormat = "yyyyMMdd-HHmmss";
    private const string StepSuffix = "-step-";

    /// <summary>
    /// The most the end of a window may take: the settle, the statistics snapshot and the exact count (each up to the tool's command
    /// timeout, which a long run on the 2 M dataset needs), and two reads of every node's metrics.
    /// </summary>
    public static readonly TimeSpan CollectTimeout = StatsSettle + (2 * StatsDataSource.CommandTimeout) + (2 * HostMetricsClient.Timeout);

    public static async Task<RunOutcome> RunAsync(RunInputs inputs, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(output);
        RequireRunId(inputs.RunId);

        if (inputs.RequireLoadDatabase)
        {
            DatabaseGuard.RequireRunnable(inputs.ConnectionString);
        }

        var scenario = ScenarioCatalog.Get(inputs.Scenario);
        if (!scenario.Runner)
        {
            throw new InvalidOperationException($"The scenario '{scenario.Name}' is in the catalog and has no runner in this version of the tool.");
        }

        var datasetName = inputs.DatasetName ?? new NpgsqlConnectionStringBuilder(inputs.ConnectionString).Database!;
        var info = await DatasetFile.ReadAsync(inputs.ArtifactsDirectory, datasetName, ct);
        var profileName = inputs.ProfileName ?? info?.Profile
            ?? throw new InvalidOperationException("The database has no dataset file and no profile was named (--Load:Name).");
        var profile = ScenarioCatalog.Apply(scenario.Name, LoadProfile.Read(profileName, inputs.ProfileArguments));

        await using var statsSource = StatsDataSource.Create(inputs.ConnectionString, inputs.RequireLoadDatabase);
        var reader = new DatasetReader(statsSource);
        var stats = new DatabaseStats(statsSource);

        // Before the first request: the dataset is what the profile says, and the nodes answer.
        var datasetProblems = DatasetInfo.Check(info, profile, await reader.CountsAsync(profile.ExactDatasetCounts, ct), DateTimeOffset.UtcNow);
        if (datasetProblems.Count > 0)
        {
            output.WriteLine($"Refused: the database is not the dataset of the profile '{profile.Name}'.");
            datasetProblems.ToList().ForEach(output.WriteLine);
            return new RunOutcome(LoadProgram.Refused, [], string.Empty);
        }

        using var hostMetrics = new HostMetricsClient(inputs.HostNodes);
        var (nodes, unreachable) = await ReadNodesAsync(hostMetrics, ct);
        if (unreachable is not null)
        {
            output.WriteLine($"Refused: {unreachable}");
            return new RunOutcome(LoadProgram.Refused, [], string.Empty);
        }

        var nodeProblems = NodeCheck.Problems(nodes, new NpgsqlConnectionStringBuilder(inputs.ConnectionString).Database!, scenario);
        if (nodeProblems.Count > 0)
        {
            output.WriteLine("Refused: the nodes are not what the run measures.");
            nodeProblems.ToList().ForEach(output.WriteLine);
            return new RunOutcome(LoadProgram.Refused, [], string.Empty);
        }

        if (scenario.Name == ScenarioCatalog.Deploy)
        {
            return await DeployAsync(inputs, profile, datasetName, info!, output, ct);
        }

        var steps = profile.RateSteps.Count == 0 ? [1.0] : profile.RateSteps;
        var lagLimit = inputs.EffectiveSendLagLimit;
        var selfCheck = await OpenLoopDriver.SelfCheckAsync(Workload.TotalRate(profile) * steps.Max(), ct);
        if (selfCheck > lagLimit)
        {
            output.WriteLine(
                $"Refused: the generator cannot hold this rate on this machine (a no-op action had p99 {selfCheck.TotalMilliseconds:N2} ms; the limit is {lagLimit.TotalMilliseconds:N2} ms).");
            return new RunOutcome(LoadProgram.Refused, [], string.Empty);
        }

        // The dataset is spent from the first request on, whatever happens after.
        await DatasetFile.WriteAsync(inputs.ArtifactsDirectory, datasetName, info! with { Used = true }, ct);

        var directory = RunDirectory(inputs, scenario.Name);
        var environment = await EnvironmentProbe.CollectAsync(stats, inputs.Commit, inputs.Server, inputs.Topology, inputs.HostNodes.Count, ct);
        var population = new Population(profile);
        var settle = profile.WarmUp / StepSettleDivisor;
        var runLength = profile.WarmUp + profile.Duration + (settle * (steps.Count - 1));
        var tokens = new TokenBook(population, inputs.Tokens, runLength);
        using var client = new EngineClient(inputs.ApiNodes, tokens, profile.HttpConnections, profile.IdempotencyKeys);
        var feed = new TaskFeed(client, population, TaskFeed.CapacityFor(Workload.RatesFor(profile).ClientCommands * steps.Max()));
        var results = new List<RunResult>();
        var worst = LoadProgram.Done;
        for (var step = 0; step < steps.Count && !ct.IsCancellationRequested; step++)
        {
            var window = new Window(
                steps[step],
                steps.Count == 1 ? profile.Duration : profile.Duration / steps.Count,
                step == 0 ? profile.WarmUp : settle);
            var failuresBefore = client.Failures;
            var result = await MeasureAsync(inputs, profile, environment, selfCheck, window, population, client, feed, hostMetrics, stats, reader, ct);
            result = result with { ClientFailures = Since(failuresBefore, client.Failures) };
            results.Add(result);
            var suffix = steps.Count == 1 ? string.Empty : StepSuffix + (step + 1).ToString(CultureInfo.InvariantCulture);
            await ResultFile.WriteAsync(directory, result, MarkdownReport.Write(result), suffix, CancellationToken.None);
            Summarize(output, result);
            worst = Math.Max(worst, ExitCodeOf(result));
        }

        // A ramp cancelled between two steps has only valid steps, and is still not the ramp it was asked to be.
        if (results.Count < steps.Count)
        {
            output.WriteLine($"The run was cancelled after {results.Count} of {steps.Count} steps.");
            worst = LoadProgram.Refused;
        }

        output.WriteLine($"Result files are in {directory}");
        return new RunOutcome(worst, results, directory);
    }

    /// <returns>0 when every verdict passed, 1 when a verdict failed, 2 when the run is not valid.</returns>
    public static int ExitCodeOf(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return !result.IsValid ? LoadProgram.Refused : result.Verdicts.All(verdict => verdict.Pass) ? LoadProgram.Done : LoadProgram.Failed;
    }

    /// <returns>The commands the nodes applied between two reads of their counters (both read since the same reset).</returns>
    public static long CommandsBetween(IReadOnlyList<MetricsSnapshot> before, IReadOnlyList<MetricsSnapshot> after) =>
        Math.Max(0, HostNumbers.Applied(after) - HostNumbers.Applied(before));

    private static FeedCounters Since(FeedCounters before, FeedCounters after) =>
        new(after.EndedReadsAsked - before.EndedReadsAsked, after.EndedReadsFallback - before.EndedReadsFallback);

    private static Dictionary<string, long> Since(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after) =>
        after.ToDictionary(pair => pair.Key, pair => pair.Value - before.GetValueOrDefault(pair.Key)).Where(pair => pair.Value > 0).ToDictionary();

    private static void Summarize(TextWriter output, RunResult result)
    {
        output.WriteLine(
            $"{result.Scenario} (factor {result.RateFactor:N2}): {(result.IsValid ? "valid" : "INVALID")}, {HostNumbers.Applied(result.Hosts):N0} commands applied in {result.Window.TotalSeconds:N0} s.");
        foreach (var problem in result.Problems)
        {
            output.WriteLine($"  problem: {problem}");
        }

        foreach (var verdict in result.Verdicts)
        {
            output.WriteLine($"  {verdict.Name}: {(verdict.Value is { } value ? value.ToString("N2", CultureInfo.InvariantCulture) : "not measured")} {verdict.Unit} (limit {verdict.Limit:N2}) {(verdict.Pass ? "pass" : "FAIL")}");
        }
    }

    // The nodes' first read: what they run with, or why they could not be read.
    private static async Task<(IReadOnlyList<MetricsSnapshot> Nodes, string? Unreachable)> ReadNodesAsync(HostMetricsClient hosts, CancellationToken ct)
    {
        try
        {
            return (await hosts.SnapshotsAsync(ct), null);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return ([], $"a node did not answer its metrics route ({failure.GetType().Name}); start the nodes first (load.ps1 host).");
        }
    }

    private sealed record Window(double Factor, TimeSpan Duration, TimeSpan WarmUp);

    // What the window task learns while the driver runs.
    private sealed class WindowState
    {
        public DbSnapshot? Before { get; set; }

        /// <summary>The nodes' counters read right after <see cref="Before"/>: the commands the database statistics must not be divided by.</summary>
        public IReadOnlyList<MetricsSnapshot> HostsAtDbBefore { get; set; } = [];

        public long ActiveBefore { get; set; }

        public Stopwatch? Clock { get; set; }

        /// <summary>The window as the clock saw it when the schedule's window ended; <c>null</c> when the observer did not get there.</summary>
        public TimeSpan? WindowLength { get; set; }

        /// <summary>The nodes' counters at that moment: rate and mix are over the span from the reset to here.</summary>
        public IReadOnlyList<MetricsSnapshot>? HostsAtEnd { get; set; }

        public bool Cancelled { get; set; }

        public string? Problem { get; set; }

        public List<TimelineSample> Samples { get; } = [];
    }

    private static async Task<RunResult> MeasureAsync(
        RunInputs inputs,
        LoadProfile profile,
        EnvironmentInfo environment,
        TimeSpan selfCheck,
        Window window,
        Population population,
        EngineClient client,
        TaskFeed feed,
        HostMetricsClient hostMetrics,
        DatabaseStats stats,
        DatasetReader reader,
        CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var feedBefore = feed.Counters;
        var plans = Workload.PlansFor(profile, client, feed, population, window.Factor);
        var settings = new DriverSettings(window.WarmUp, window.Duration, profile.TimelineInterval, profile.MaxInFlight);
        var state = new WindowState();
        using var driverDone = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var driver = OpenLoopDriver.RunWithLagAsync(plans, settings, ct);
        var observer = ObserveWindowAsync(
            window.WarmUp, window.Duration, profile.TimelineInterval, profile.ExactDatasetCounts, state, hostMetrics, stats, reader, driverDone.Token, ct);
        var driven = await driver;
        await driverDone.CancelAsync();
        await observer;

        // The end of the window is read whatever the run's token says: a cancelled run still reports what it measured.
        using var collect = new CancellationTokenSource(CollectTimeout);
        var problems = new List<string>();
        if (state.Cancelled || ct.IsCancellationRequested)
        {
            problems.Add("The run was cancelled before its window ended.");
        }

        if (state.Problem is not null)
        {
            problems.Add(state.Problem);
        }

        // The clock stops where the nodes' counters are read: rate and mix are over exactly this span. The observer read them when the
        // schedule's window ended; only when it did not get there (a cancelled run) are they read now, after the drain.
        // Every read from here on may fail (a node that died, a statistics read past its time): the failure is a problem of the result,
        // which is still written, as invalid, with the client's numbers.
        var windowLength = state.WindowLength ?? state.Clock?.Elapsed ?? TimeSpan.Zero;
        var hosts = state.HostsAtEnd ?? await ReadAtEndAsync(hostMetrics.SnapshotsAsync, NodesRead, problems, collect.Token) ?? [];

        // The statistics views lag by up to a second: the second database snapshot waits for them, and the nodes' counters read next to it
        // say how many commands the database saw between its two snapshots (the workers go on for the settle time).
        await Task.Delay(StatsSettle, collect.Token);
        var after = await ReadAtEndAsync(stats.SnapshotAsync, DatabaseRead, problems, collect.Token);
        var hostsAtDbAfter = await ReadAtEndAsync(hostMetrics.SnapshotsAsync, NodesRead, problems, collect.Token) ?? [];
        var before = state.Before ?? after ?? DbSnapshot.Empty(DateTimeOffset.UtcNow);
        var delta = DatabaseStats.Diff(before, after ?? before, CommandsBetween(state.HostsAtDbBefore, hostsAtDbAfter));

        // Without an exact count, the estimate at the start plus the instances the database saw start and end since then.
        var activeAfter = profile.ExactDatasetCounts
            ? await ReadAtEndAsync<long?>(async token => await reader.ActiveInstancesAsync(exact: true, token), CountRead, problems, collect.Token) ?? state.ActiveBefore
            : state.ActiveBefore + delta.Tables.Where(table => table.Name == StatSql.ProcessInstanceTable).Sum(table => table.Inserts - table.Deletes);
        var applied = HostNumbers.AppliedByCommand(hosts);
        var result = new RunResult(
            RunResult.CurrentSchemaVersion,
            profile.Label,
            inputs.Scenario,
            profile.Name,
            inputs.Commit,
            startedAt,
            environment,
            profile,
            selfCheck,
            driven.Actions,
            hosts,
            HostNumbers.MixOf(applied),
            delta,
            state.ActiveBefore,
            activeAfter,
            problems,
            [])
        {
            Window = windowLength,
            RateFactor = window.Factor,
            Timeline = state.Samples,
            SendLagLimit = inputs.EffectiveSendLagLimit,
            GeneratorSendLagP99 = driven.SendLagP99,
            Feed = Since(feedBefore, feed.Counters),
        };

        // Verdicts only for a valid run: a number from a run that was not what it claims to be must not read as a result.
        var all = Validity.Check(result);
        return result with { Problems = all, Verdicts = all.Count == 0 ? Verdicts.Spec(result) : [] };
    }

    private const string NodesRead = "A node's metrics";
    private const string DatabaseRead = "The database statistics";
    private const string CountRead = "The count of the active instances";

    // One read at the end of a window: a node or the database that does not answer in time becomes a problem, not the end of the run.
    // The token is the end's own (not the run's), so a cancellation here is a timeout.
    private static async Task<T?> ReadAtEndAsync<T>(Func<CancellationToken, Task<T>> read, string what, List<string> problems, CancellationToken collect)
    {
        try
        {
            return await read(collect);
        }
        catch (Exception failure) when (IsReadFailure(failure))
        {
            problems.Add($"{what} could not be read at the end of the window ({failure.GetType().Name}).");
            return default;
        }
    }

    // A node or the database did not answer, refused, or took longer than its timeout (HttpClient's timeout is a TaskCanceledException).
    private static bool IsReadFailure(Exception failure) => failure is HttpRequestException or NpgsqlException or OperationCanceledException;

    /// <exception cref="ArgumentException">The run id is not a plain folder name: it becomes a folder under the artifacts directory.</exception>
    public static void RequireRunId(string? runId)
    {
        if (runId is not null && !RunIdPattern().IsMatch(runId))
        {
            throw new ArgumentException($"A run id matches {RunIdText}: it names a folder under the artifacts directory, and nothing outside it.");
        }
    }

    [GeneratedRegex(RunIdText, RegexOptions.CultureInvariant)]
    private static partial Regex RunIdPattern();

    private static string RunDirectory(RunInputs inputs, string scenario) =>
        Path.Combine(inputs.ArtifactsDirectory, inputs.RunId ?? $"{DateTime.UtcNow.ToString(RunIdFormat, CultureInfo.InvariantCulture)}-{scenario}");

    // The deploy scenario has no open-loop window: it deploys and starts one call at a time (DeployRunner) and writes its own file.
    private static async Task<RunOutcome> DeployAsync(
        RunInputs inputs, LoadProfile profile, string datasetName, DatasetInfo info, TextWriter output, CancellationToken ct)
    {
        await DatasetFile.WriteAsync(inputs.ArtifactsDirectory, datasetName, info with { Used = true }, ct);
        var population = new Population(profile);
        var tokens = new TokenBook(population, inputs.Tokens, profile.Duration);
        using var client = new EngineClient(inputs.ApiNodes, tokens, profile.HttpConnections, idempotencyKeys: false);
        var directory = RunDirectory(inputs, ScenarioCatalog.Deploy);
        var result = await DeployRunner.RunAsync(client, population, directory, output, ct);
        return new RunOutcome(result.Failures == 0 ? LoadProgram.Done : LoadProgram.Failed, [], directory);
    }

    // Waits out the warm-up, then resets the nodes, takes the first snapshot and samples the timeline until the schedule's window ends,
    // where it reads the nodes' counters once more. Both reads sit at the same distance from the schedule's edges: the calls in flight at
    // the reset (due in the warm-up) and those in flight at the end (due in the window, ending in the drain) balance out.
    private static async Task ObserveWindowAsync(
        TimeSpan warmUp,
        TimeSpan duration,
        TimeSpan interval,
        bool exactCounts,
        WindowState state,
        HostMetricsClient hostMetrics,
        DatabaseStats stats,
        DatasetReader reader,
        CancellationToken driverDone,
        CancellationToken ct)
    {
        try
        {
            await Task.Delay(warmUp, ct);
            await hostMetrics.ResetAsync(ct);

            // The nodes' counters start at the reset: so does the clock. The database snapshot and the nodes' counters next to it are
            // the other edge of the same span, and the active count is not part of any of them.
            state.Clock = Stopwatch.StartNew();
            using var windowEnd = CancellationTokenSource.CreateLinkedTokenSource(driverDone);
            windowEnd.CancelAfter(duration);

            // The database first and the nodes after it, at both edges: the commands the database is divided by then cover a span that
            // starts and ends a node read after the database's, and neither edge biases the numbers per command.
            state.Before = await stats.SnapshotAsync(ct);
            state.HostsAtDbBefore = await hostMetrics.SnapshotsAsync(ct);
            state.ActiveBefore = await reader.ActiveInstancesAsync(exactCounts, ct);

            using var timer = new PeriodicTimer(interval);
            DbSample? first = null;
            while (await NextTickAsync(timer, windowEnd.Token))
            {
                var hosts = await hostMetrics.SnapshotsAsync(ct);
                var sample = await stats.SampleAsync(ct);
                first ??= sample;
                state.Samples.Add(new TimelineSample(
                    state.Clock.Elapsed,
                    HostNumbers.Applied(hosts),
                    HostNumbers.Conflicts(hosts),
                    first.OutboxLive + (sample.OutboxInserts - first.OutboxInserts) - (sample.OutboxDeletes - first.OutboxDeletes),
                    HostNumbers.JobDelayP99(hosts, Hosting.InstrumentNames.TimerKind) ?? 0,
                    sample.WalBytes,
                    sample.DeadRows,
                    sample.SessionsWaiting));
            }

            state.WindowLength = state.Clock.Elapsed;
            try
            {
                state.HostsAtEnd = await hostMetrics.SnapshotsAsync(ct);
            }
            catch (Exception failure) when (IsReadFailure(failure) && !ct.IsCancellationRequested)
            {
                // After the driver is done a timeout would otherwise read as the window's end: the counters would then be read after the
                // drain, against the earlier window length.
                state.Problem = $"{NodesRead} could not be read at the end of the window ({failure.GetType().Name}).";
            }
        }
        catch (OperationCanceledException) when (driverDone.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The driver is done: the window ended, and the samples up to now are all there is.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            state.Cancelled = true;
        }
        catch (Exception failure) when (IsReadFailure(failure))
        {
            // Not the run's cancellation nor the window's end (both are caught above): a node or the database did not answer in time.
            state.Problem = $"The window could not be observed ({failure.GetType().Name}): a node or the database stopped answering.";
        }
    }

    // False when the window ended (its own end or the driver's), instead of an exception.
    private static async Task<bool> NextTickAsync(PeriodicTimer timer, CancellationToken windowEnd)
    {
        try
        {
            return await timer.WaitForNextTickAsync(windowEnd);
        }
        catch (OperationCanceledException) when (windowEnd.IsCancellationRequested)
        {
            return false;
        }
    }
}
