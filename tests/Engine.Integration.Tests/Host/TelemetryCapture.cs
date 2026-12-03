using System.Collections.Concurrent;
using System.Diagnostics;
using Engine.Host;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Engine.Integration.Tests.Host;

/// <summary>What one span held when it ended: every tag and every event, which is where a value could be.</summary>
internal sealed record CapturedSpan(string Source, string Name, IReadOnlyDictionary<string, string> Tags)
{
    public string Text => string.Join('\n', Tags.Select(tag => $"{tag.Key}={tag.Value}"));
}

internal sealed record CapturedRecord(string? Category, string Text);

/// <summary>
/// The host's own signals, as it registers them, with in-memory exporters after them that keep what the signals hold. Nothing
/// leaves the process.
/// </summary>
internal sealed class TelemetryCapture
{
    private static readonly TimeSpan NoExportInterval = TimeSpan.FromMinutes(1);

    public ConcurrentQueue<CapturedSpan> Spans { get; } = new();

    public ConcurrentQueue<CapturedRecord> Records { get; } = new();

    /// <summary>Every metric tag as <c>key=value</c>, once the meter provider has been flushed.</summary>
    public ConcurrentQueue<string> MetricTags { get; } = new();

    public void AddTo(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var telemetry = services.AddOpenTelemetry();
        telemetry.ConfigureSignals("probe");
        telemetry
            .WithTracing(tracing => tracing.AddProcessor(new SpanKeeper(Spans)))
            .WithLogging(logging => logging.AddProcessor(new RecordKeeper(Records)))
            .WithMetrics(metrics => metrics.AddReader(new PeriodicExportingMetricReader(new MetricKeeper(MetricTags), (int)NoExportInterval.TotalMilliseconds)));
    }

    private sealed class SpanKeeper(ConcurrentQueue<CapturedSpan> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            ArgumentNullException.ThrowIfNull(data);

            var tags = data.TagObjects.ToDictionary(tag => tag.Key, tag => tag.Value?.ToString() ?? string.Empty);
            foreach (var (index, activityEvent) in data.Events.Index())
            {
                foreach (var tag in activityEvent.Tags)
                {
                    tags[$"event{index}.{tag.Key}"] = tag.Value?.ToString() ?? string.Empty;
                }
            }

            spans.Enqueue(new CapturedSpan(data.Source.Name, data.DisplayName, tags));
        }
    }

    private sealed class RecordKeeper(ConcurrentQueue<CapturedRecord> records) : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord data)
        {
            ArgumentNullException.ThrowIfNull(data);

            var attributes = data.Attributes is null
                ? string.Empty
                : string.Join('\n', data.Attributes.Select(pair => $"{pair.Key}={pair.Value}"));
            records.Enqueue(new CapturedRecord(data.CategoryName, $"{data.FormattedMessage}\n{data.Body}\n{attributes}\n{data.Exception}"));
        }
    }

    private sealed class MetricKeeper(ConcurrentQueue<string> tags) : BaseExporter<Metric>
    {
        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
            {
                foreach (var point in metric.GetMetricPoints())
                {
                    foreach (var tag in point.Tags)
                    {
                        tags.Enqueue($"{tag.Key}={tag.Value}");
                    }
                }
            }

            return ExportResult.Success;
        }
    }
}
