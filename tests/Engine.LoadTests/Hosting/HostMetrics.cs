using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Engine.LoadTests.Driving;

namespace Engine.LoadTests.Hosting;

internal sealed record CounterValue(string Instrument, IReadOnlyDictionary<string, string> Tags, double Sum);

/// <summary>A histogram of durations: the values are seconds.</summary>
internal sealed record HistogramValue(string Instrument, IReadOnlyDictionary<string, string> Tags, long Count, double P50, double P95, double P99, double Max);

/// <param name="Counters">Counters and cumulative observable counters, since the last reset.</param>
/// <param name="Gauges">The last value of every observable gauge and up-down counter.</param>
/// <param name="Node">What the node runs with; <c>null</c> in a result of a node that did not say.</param>
internal sealed record MetricsSnapshot(
    IReadOnlyList<CounterValue> Counters, IReadOnlyList<HistogramValue> Histograms, IReadOnlyList<CounterValue> Gauges, NodeInfo? Node = null);

/// <summary>
/// A <see cref="MeterListener"/> on the meters the node exports (<c>EngineHostBuilder.Meters</c>) and the load handler's: the
/// numbers of a run come from the production instruments, not from a second set. Histograms are the tool's own
/// <see cref="LatencyHistogram"/> so that the node and the client report percentiles the same way.
/// </summary>
internal sealed class HostMetrics : IDisposable
{
    /// <summary>A bound on the series, so that a tag with many values cannot grow the host's memory without end.</summary>
    public const int MaxSeries = 2000;

    private const string SecondsUnit = "s";
    private const string ObservableCounterTypeName = "ObservableCounter";
    private const string HistogramTypeName = "Histogram";
    private const string SeriesDroppedInstrument = "load.series.dropped";

    private readonly MeterListener _listener = new();
    private readonly IMeterFactory _factory;
    private readonly HashSet<string> _meters = [.. Engine.Host.EngineHostBuilder.Meters, LoadInstruments.MeterName];
    private readonly ConcurrentDictionary<string, Series> _sums = new();
    private readonly ConcurrentDictionary<string, HistogramSeries> _histograms = new();
    private readonly ConcurrentDictionary<string, Series> _observed = new();
    private readonly ConcurrentDictionary<string, double> _baseline = new();
    private long _droppedSeries;

    /// <param name="factory">The node's meter factory: its meters are the node's own. A process of one node never sees another's, but a test process with several does.</param>
    public HostMetrics(IMeterFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        _factory = factory;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            // A meter made by a factory is scoped to it; a static meter (the driver's, the runtime's) has no scope and is the process's.
            if (_meters.Contains(instrument.Meter.Name) && (instrument.Meter.Scope is null || ReferenceEquals(instrument.Meter.Scope, _factory)))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((i, m, t, _) => Measured(i, m, t));
        _listener.SetMeasurementEventCallback<int>((i, m, t, _) => Measured(i, m, t));
        _listener.SetMeasurementEventCallback<double>((i, m, t, _) => Measured(i, m, t));
        _listener.SetMeasurementEventCallback<float>((i, m, t, _) => Measured(i, m, t));
        _listener.SetMeasurementEventCallback<short>((i, m, t, _) => Measured(i, m, t));
        _listener.SetMeasurementEventCallback<byte>((i, m, t, _) => Measured(i, m, t));
        _listener.Start();
    }

    /// <summary>Forgets what was measured so far; the cumulative observable counters count from here.</summary>
    public void Reset()
    {
        _sums.Clear();
        _histograms.Clear();
        _listener.RecordObservableInstruments();
        _baseline.Clear();
        foreach (var (key, series) in _observed.Where(pair => pair.Value.Cumulative))
        {
            _baseline[key] = series.Value;
        }

        Interlocked.Exchange(ref _droppedSeries, 0);
    }

    /// <summary>The numbers since the last reset. The observable instruments are read first, so a gauge is as of now.</summary>
    public MetricsSnapshot Snapshot()
    {
        _listener.RecordObservableInstruments();
        var counters = _sums.Values.Select(series => series.ToValue(0)).ToList();
        counters.AddRange(_observed.Where(pair => pair.Value.Cumulative).Select(pair => pair.Value.ToValue(_baseline.GetValueOrDefault(pair.Key))));
        if (Interlocked.Read(ref _droppedSeries) is > 0 and var dropped)
        {
            counters.Add(new CounterValue(SeriesDroppedInstrument, new Dictionary<string, string>(), dropped));
        }

        return new MetricsSnapshot(
            counters,
            [.. _histograms.Values.Select(series => series.ToValue())],
            [.. _observed.Values.Where(series => !series.Cumulative).Select(series => series.ToValue(0))]);
    }

    public void Dispose() => _listener.Dispose();

    private void Measured<T>(Instrument instrument, T measurement, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        where T : struct
    {
        if (!Wanted(tags))
        {
            return;
        }

        var value = Convert.ToDouble(measurement, System.Globalization.CultureInfo.InvariantCulture);
        var key = KeyOf(instrument.Name, tags);
        if (instrument.IsObservable)
        {
            var cumulative = instrument.GetType().Name.StartsWith(ObservableCounterTypeName, StringComparison.Ordinal);
            Find(_observed, key, tags, map => new Series(instrument.Name, map, cumulative))?.Set(value);
        }
        else if (instrument.GetType().Name.StartsWith(HistogramTypeName, StringComparison.Ordinal))
        {
            // Only durations: the one unit a latency histogram can hold.
            if (instrument.Unit == SecondsUnit)
            {
                Find(_histograms, key, tags, map => new HistogramSeries(instrument.Name, map))?.Histogram.RecordSeconds(value);
            }
        }
        else
        {
            Find(_sums, key, tags, map => new Series(instrument.Name, map, cumulative: false))?.Add(value);
        }
    }

    // Npgsql tags every measurement with its data source: only the engine's own counts (J17).
    private static bool Wanted(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == InstrumentNames.Tags.PoolName)
            {
                return tag.Value as string == InstrumentNames.EnginePool;
            }
        }

        return true;
    }

    private T? Find<T>(ConcurrentDictionary<string, T> series, string key, ReadOnlySpan<KeyValuePair<string, object?>> tags, Func<Dictionary<string, string>, T> create)
        where T : class
    {
        if (series.TryGetValue(key, out var found))
        {
            return found;
        }

        if (_sums.Count + _histograms.Count + _observed.Count >= MaxSeries)
        {
            Interlocked.Increment(ref _droppedSeries);
            return null;
        }

        var map = TagsOf(tags);
        return series.GetOrAdd(key, _ => create(map));
    }

    private static string KeyOf(string instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (tags.Length == 0)
        {
            return instrument;
        }

        var parts = new string[tags.Length];
        for (var index = 0; index < tags.Length; index++)
        {
            parts[index] = $"{tags[index].Key}={tags[index].Value}";
        }

        Array.Sort(parts, StringComparer.Ordinal);
        return $"{instrument}|{string.Join('|', parts)}";
    }

    private static Dictionary<string, string> TagsOf(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var result = new Dictionary<string, string>(tags.Length);
        foreach (var tag in tags)
        {
            result[tag.Key] = Convert.ToString(tag.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return result;
    }

    private sealed class Series(string instrument, Dictionary<string, string> tags, bool cumulative)
    {
        private long _bits;

        public bool Cumulative { get; } = cumulative;

        public double Value => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _bits));

        public void Set(double value) => Interlocked.Exchange(ref _bits, BitConverter.DoubleToInt64Bits(value));

        public void Add(double value)
        {
            long seen;
            do
            {
                seen = Interlocked.Read(ref _bits);
            }
            while (Interlocked.CompareExchange(ref _bits, BitConverter.DoubleToInt64Bits(BitConverter.Int64BitsToDouble(seen) + value), seen) != seen);
        }

        public CounterValue ToValue(double baseline) => new(instrument, tags, Value - baseline);
    }

    private sealed class HistogramSeries(string instrument, Dictionary<string, string> tags)
    {
        public LatencyHistogram Histogram { get; } = new();

        public HistogramValue ToValue() => new(
            instrument,
            tags,
            Histogram.Count,
            Histogram.Percentile(0.50).TotalSeconds,
            Histogram.Percentile(0.95).TotalSeconds,
            Histogram.Percentile(0.99).TotalSeconds,
            Histogram.Max.TotalSeconds);
    }
}
