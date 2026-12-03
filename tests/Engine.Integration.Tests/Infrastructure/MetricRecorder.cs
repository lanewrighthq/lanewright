using System.Diagnostics.Metrics;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>One value an instrument reported.</summary>
public sealed record Measured(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags);

/// <summary>Listens to one <see cref="Meter"/> and no other, and keeps everything its instruments report.</summary>
public sealed class MetricRecorder : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<Measured> _measurements = [];
    private readonly MeterListener _listener = new();

    public MetricRecorder(Meter meter)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
        _listener.Start();
    }

    public IReadOnlyList<Measured> Measurements
    {
        get
        {
            lock (_gate)
            {
                return [.. _measurements];
            }
        }
    }

    /// <summary>The measurements of the instrument that carry all of the tags.</summary>
    public IReadOnlyList<Measured> Of(string instrument, params (string Key, object Value)[] tags) =>
        [.. Measurements.Where(m => m.Instrument == instrument
            && tags.All(tag => m.Tags.TryGetValue(tag.Key, out var value) && Equals(value, tag.Value)))];

    /// <summary>The sum of those measurements.</summary>
    public long Sum(string instrument, params (string Key, object Value)[] tags) => (long)Of(instrument, tags).Sum(m => m.Value);

    /// <summary>Asks the gauges for their values.</summary>
    public void RecordObservableInstruments() => _listener.RecordObservableInstruments();

    public void Dispose() => _listener.Dispose();

    private void Record(string instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var tag in tags)
        {
            copy[tag.Key] = tag.Value;
        }

        lock (_gate)
        {
            _measurements.Add(new Measured(instrument, value, copy));
        }
    }
}
