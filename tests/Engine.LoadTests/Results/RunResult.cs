using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.LoadTests.Database;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Workloads;

namespace Engine.LoadTests.Results;

/// <summary>
/// Where a result was made. It holds no host name, user name, address or connection string; the PostgreSQL settings are the ones
/// the tool asks for by name, as the server reports them.
/// </summary>
/// <param name="Server">Where the server runs, as the operator told the tool: <c>docker</c> or <c>native</c>.</param>
/// <param name="Topology">What the operator said the nodes are (for example "1 api, 1 worker"), free text.</param>
/// <param name="Build">The build configuration of the tool.</param>
internal sealed record EnvironmentInfo(
    string Cpu,
    int LogicalCores,
    long RamBytes,
    string Os,
    string PostgresVersion,
    IReadOnlyDictionary<string, string> PostgresSettings,
    string Server,
    int Nodes,
    string Topology,
    string Build,
    string Commit);

/// <summary>
/// One verdict. <see cref="Value"/> <c>null</c> means it was not measured, and a number that was not measured has not passed.
/// <see cref="Insufficient"/> says the number exists but rests on too few samples to be judged: it is reported as such, and it has not passed either.
/// </summary>
internal sealed record Verdict(string Name, double? Value, double Limit, string Unit, bool Pass)
{
    public bool Insufficient { get; init; }

    /// <summary>A verdict whose number rests on too few samples.</summary>
    public static Verdict NotEnoughSamples(string name, double limit, string unit) => new(name, null, limit, unit, Pass: false) { Insufficient = true };

    /// <summary>A verdict that passes when the measured value is at most the limit.</summary>
    public static Verdict AtMost(string name, double? value, double limit, string unit) => new(name, value, limit, unit, value is { } measured && measured <= limit);

    /// <summary>A verdict that passes when the measured value is at least the limit.</summary>
    public static Verdict AtLeast(string name, double? value, double limit, string unit) => new(name, value, limit, unit, value is { } measured && measured >= limit);
}

/// <summary>One point of the timeline of the window: what the nodes and the database looked like at that time.</summary>
internal sealed record TimelineSample(
    TimeSpan At,
    long AppliedCommands,
    long Conflicts,
    long OutboxBacklog,
    double JobDelayP99Seconds,
    long WalBytes,
    long DeadRows,
    int SessionsWaiting);

/// <summary>Everything a run measured, and what was made of it. The file is the only source of every number in a report.</summary>
/// <param name="Window">The measured window of this result (a step of a ramp is shorter than the profile's duration).</param>
/// <param name="RateFactor">The share of the profile's rate this window was driven at (1, except in a ramp).</param>
internal sealed record RunResult(
    int SchemaVersion,
    string Label,
    string Scenario,
    string Profile,
    string Commit,
    DateTimeOffset StartedAt,
    EnvironmentInfo Environment,
    LoadProfile Settings,
    TimeSpan SelfCheckP99,
    IReadOnlyList<ActionStats> Client,
    IReadOnlyList<MetricsSnapshot> Hosts,
    MixShares MeasuredMix,
    DbDelta Database,
    long ActiveBefore,
    long ActiveAfter,
    IReadOnlyList<string> Problems,
    IReadOnlyList<Verdict> Verdicts)
{
    public const int CurrentSchemaVersion = 1;

    public TimeSpan Window { get; init; }

    public double RateFactor { get; init; } = 1;

    /// <summary>How late the calls left the generator, p99 over every call of the window (J14).</summary>
    public TimeSpan GeneratorSendLagP99 { get; init; }

    /// <summary>The send lag p99 above which the generator counts as lagging: the self-check limit, unless the run was told another (a test that hosts the nodes in its own process).</summary>
    public TimeSpan SendLagLimit { get; init; } = OpenLoopDriver.SelfCheckLimit;

    /// <summary>The failures the client counted, by action and status ("CompleteAsync 500").</summary>
    public IReadOnlyDictionary<string, long> ClientFailures { get; init; } = new Dictionary<string, long>();

    public IReadOnlyList<TimelineSample> Timeline { get; init; } = [];

    /// <summary>What the feed counted: the reads of ended instances asked for, and how many of them had to read a recent instance instead.</summary>
    public FeedCounters Feed { get; init; } = new(0, 0);

    /// <summary>The intended rate of this window: the profile's, scaled.</summary>
    public double IntendedRate => Settings.CommandsPerSecond * RateFactor;

    /// <summary>The run is valid when it has no problem.</summary>
    public bool IsValid => Problems.Count == 0;
}

/// <summary>The file form of a result: the one JSON setting of the tool.</summary>
internal static class ResultFile
{
    public const string ResultName = "result";
    public const string ReportName = "report";

    private const string ResultExtension = ".json";
    private const string ReportExtension = ".md";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(RunResult result) => JsonSerializer.Serialize(result, Options);

    /// <exception cref="InvalidOperationException">The file is not a result of this version of the tool.</exception>
    public static RunResult Deserialize(string json)
    {
        var result = JsonSerializer.Deserialize<RunResult>(json, Options)
            ?? throw new InvalidOperationException("The result file is empty.");
        return result.SchemaVersion == RunResult.CurrentSchemaVersion
            ? result
            : throw new InvalidOperationException($"The result file has schema version {result.SchemaVersion}; this tool reads version {RunResult.CurrentSchemaVersion}.");
    }

    /// <param name="suffix">Empty for a run, "-step-2" for the second step of a ramp.</param>
    public static async Task WriteAsync(string directory, RunResult result, string report, string suffix, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, ResultName + suffix + ResultExtension), Serialize(result), ct);
        await File.WriteAllTextAsync(Path.Combine(directory, ReportName + suffix + ReportExtension), report, ct);
    }
}
