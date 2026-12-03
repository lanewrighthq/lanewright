using Engine.LoadTests.Hosting;

namespace Engine.LoadTests.Results;

/// <summary>
/// What the nodes' meters say, read from the snapshots of a result: the one place that knows which instrument and tag holds what.
/// Several nodes are combined by the worst value for a percentile and by the sum for a count.
/// </summary>
internal static class HostNumbers
{
    /// <returns>The commands the nodes applied, by command name (<c>nameof</c> of the Core command type).</returns>
    public static IReadOnlyDictionary<string, long> AppliedByCommand(IEnumerable<MetricsSnapshot> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);

        return hosts
            .SelectMany(host => host.Counters)
            .Where(counter => counter.Instrument == InstrumentNames.Commands
                && counter.Tags.GetValueOrDefault(InstrumentNames.Tags.Outcome) == InstrumentNames.AppliedOutcome)
            .GroupBy(counter => counter.Tags.GetValueOrDefault(InstrumentNames.Tags.Command) ?? string.Empty)
            .ToDictionary(group => group.Key, group => (long)group.Sum(counter => counter.Sum));
    }

    public static long Applied(IEnumerable<MetricsSnapshot> hosts) => AppliedByCommand(hosts).Values.Sum();

    /// <summary>The shares of the classes of the mix among the applied commands; all zero when none was applied.</summary>
    public static MixShares MixOf(IReadOnlyDictionary<string, long> applied)
    {
        ArgumentNullException.ThrowIfNull(applied);

        var total = applied.Values.Sum();
        if (total == 0)
        {
            return new MixShares(0, 0, 0, 0);
        }

        double Share(string[] commands) => (double)applied.Where(pair => commands.Contains(pair.Key)).Sum(pair => pair.Value) / total;
        var start = Share(InstrumentNames.StartCommands);
        var complete = Share(InstrumentNames.CompleteCommands);
        var timerJob = Share(InstrumentNames.TimerJobCommands);
        return new MixShares(start, complete, timerJob, 1 - start - complete - timerJob);
    }

    public static long Conflicts(IEnumerable<MetricsSnapshot> hosts) =>
        (long)Sum(hosts, InstrumentNames.CommandConflicts);

    public static double Sum(IEnumerable<MetricsSnapshot> hosts, string instrument) =>
        hosts.SelectMany(host => host.Counters).Where(counter => counter.Instrument == instrument).Sum(counter => counter.Sum);

    /// <summary>A p99 over histograms; <see cref="Insufficient"/> when there were values but every histogram had fewer than the minimum.</summary>
    public readonly record struct Measured(double? Value, bool Insufficient);

    /// <returns>The worst p99, in seconds, of the command durations over every command type; <c>null</c> when no command was timed.</returns>
    public static double? CommandP99(IEnumerable<MetricsSnapshot> hosts) => CommandP99Measured(hosts, 1).Value;

    /// <returns>The worst p99, in seconds, of one command type's duration; <c>null</c> when none was timed.</returns>
    public static double? CommandP99(IEnumerable<MetricsSnapshot> hosts, string command) => CommandP99Measured(hosts, 1, command).Value;

    /// <returns>The worst p99, in seconds, of how long after they were due the jobs of a kind were taken; <c>null</c> when none was.</returns>
    public static double? JobDelayP99(IEnumerable<MetricsSnapshot> hosts, string kind) => JobDelayP99Measured(hosts, 1, kind).Value;

    /// <param name="hosts">The nodes' snapshots.</param>
    /// <param name="minCount">A histogram with fewer values than this has no p99 worth judging: it is left out.</param>
    /// <param name="command">One command type; every type when <c>null</c>.</param>
    public static Measured CommandP99Measured(IEnumerable<MetricsSnapshot> hosts, int minCount, string? command = null) =>
        WorstP99(hosts, InstrumentNames.CommandDuration, minCount, tags => command is null || tags.GetValueOrDefault(InstrumentNames.Tags.Command) == command);

    public static Measured JobDelayP99Measured(IEnumerable<MetricsSnapshot> hosts, int minCount, string kind) =>
        WorstP99(hosts, InstrumentNames.JobDelay, minCount, tags => tags.GetValueOrDefault(InstrumentNames.Tags.Kind) == kind);

    private static Measured WorstP99(IEnumerable<MetricsSnapshot> hosts, string instrument, int minCount, Func<IReadOnlyDictionary<string, string>, bool> match)
    {
        var timed = hosts
            .SelectMany(host => host.Histograms)
            .Where(histogram => histogram.Instrument == instrument && histogram.Count > 0 && match(histogram.Tags))
            .ToList();
        var enough = timed.Where(histogram => histogram.Count >= minCount).Select(histogram => histogram.P99).ToList();
        return enough.Count > 0 ? new Measured(enough.Max(), Insufficient: false) : new Measured(null, Insufficient: timed.Count > 0);
    }
}
