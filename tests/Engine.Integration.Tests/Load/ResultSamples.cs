using Engine.Core.Execution;
using Engine.LoadTests;
using Engine.LoadTests.Database;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;

namespace Engine.Integration.Tests.Load;

/// <summary>A made-up result that is valid and passes every verdict, which a test then spoils in one place.</summary>
internal static class ResultSamples
{
    public const string Commit = "abc1234";

    public static RunResult Valid(string scenario = "baseline", string label = Labels.Indicative)
    {
        var profile = LoadProfile.Read(LoadProfile.Ci);
        profile.Label = label;
        var applied = new Dictionary<string, long>
        {
            [nameof(StartInstance)] = 250,
            [nameof(CompleteUserTask)] = 500,
            [nameof(FireTimer)] = 100,
            [nameof(CompleteJob)] = 100,
            [nameof(SetVariables)] = 40,
            [nameof(CancelInstance)] = 10,
        };
        var windowSeconds = applied.Values.Sum() / (double)profile.CommandsPerSecond;
        var host = new MetricsSnapshot(
            [.. applied.Select(pair => new CounterValue(InstrumentNames.Commands, Tags(pair.Key, InstrumentNames.AppliedOutcome), pair.Value))],
            [
                .. applied.Keys.Select(command => new HistogramValue(InstrumentNames.CommandDuration, new Dictionary<string, string> { [InstrumentNames.Tags.Command] = command }, applied[command], 0.004, 0.01, 0.02, 0.03)),
                new HistogramValue(InstrumentNames.JobDelay, new Dictionary<string, string> { [InstrumentNames.Tags.Kind] = InstrumentNames.TimerKind }, 100, 0.2, 0.4, 0.5, 0.6),
            ],
            []);
        var empty = new DbSnapshot(
            DateTimeOffset.UnixEpoch, [], new WalRow(0, 0, 0), new WalIoRow(0, 0, 0, 0), new CheckpointRow(0, 0, 0, 0), new DatabaseRow(0, 0, 0, 0, 0, 0), []);
        var after = empty with
        {
            Wal = new WalRow(5000, 10, 600_000),
            Tables = [new TableRow(StatSql.ProcessInstanceTable, 250, 900, 800, 0, 20_000, 10, 50_000_000, 2_000_000), new TableRow(StatSql.InstanceSummaryTable, 20, 0, 0, 0, 20, 0, 1_000, 1_000)],
        };
        var action = new ActionStats(
            Workload.Start, ActionClass.Command, 100, 1000, 1000, 0, 0, 0, 0,
            TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(8), TimeSpan.FromMilliseconds(20), [])
        {
            SendLagP99 = TimeSpan.FromMicroseconds(100),
        };
        var result = new RunResult(
            RunResult.CurrentSchemaVersion,
            label,
            scenario,
            profile.Name,
            Commit,
            DateTimeOffset.UnixEpoch.AddYears(56),
            new EnvironmentInfo("Test CPU", 8, 16L << 30, "Test OS", "18.7", Validity.DurabilitySettings.ToDictionary(setting => setting, _ => "on"), Validity.PreparedServer, 1, "api,worker", "Release", Commit),
            profile,
            TimeSpan.FromMicroseconds(300),
            [action],
            [host],
            HostNumbers.MixOf(applied),
            DatabaseStats.Diff(empty, after, applied.Values.Sum()),
            20_000,
            20_100,
            [],
            [])
        {
            Window = TimeSpan.FromSeconds(windowSeconds),
            GeneratorSendLagP99 = TimeSpan.FromMicroseconds(100),
        };
        return result with { Verdicts = Verdicts.Spec(result) };
    }

    private static Dictionary<string, string> Tags(string command, string outcome) =>
        new() { [InstrumentNames.Tags.Command] = command, [InstrumentNames.Tags.Outcome] = outcome };

    private static class Workload
    {
        public const string Start = "start";
    }
}
