using System.Diagnostics.Metrics;
using Engine.Core.Execution;
using Engine.Persistence.Jobs;
using Engine.Persistence.Outbox;
using Engine.Runtime.Commands;

namespace Engine.Runtime.Telemetry;

/// <summary>The engine's instruments, all on one meter named <see cref="EngineTelemetry.MeterName"/> (spec 5.10).</summary>
/// <remarks>
/// One instance per service provider. The outbox gauges report what the dispatcher of this node last saw, and nothing
/// until it has looked: a node without a dispatcher does not claim an empty outbox.
/// </remarks>
internal sealed class EngineMetrics
{
    private readonly Counter<long> _commands;
    private readonly Histogram<double> _commandDuration;
    private readonly Counter<long> _conflicts;
    private readonly Counter<long> _incidents;
    private readonly Counter<long> _jobsAcquired;
    private readonly Histogram<double> _jobDelay;
    private readonly Counter<long> _jobsFailed;
    private readonly Counter<long> _dispatched;
    private readonly UpDownCounter<long> _abandoned;
    private volatile OutboxBacklog? _backlog;

    public EngineMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        Meter = meterFactory.Create(EngineTelemetry.MeterName);
        _commands = Meter.CreateCounter<long>("engine.commands", description: "Commands, by their outcome.");
        _commandDuration = Meter.CreateHistogram<double>("engine.command.duration", "s", "How long a command took.");
        _conflicts = Meter.CreateCounter<long>(
            "engine.command.conflicts", description: "Commits that found the instance changed.");
        _incidents = Meter.CreateCounter<long>("engine.incidents.raised", description: "Incidents that were stored.");
        _jobsAcquired = Meter.CreateCounter<long>("engine.jobs.acquired", description: "Jobs a worker took.");
        _jobDelay = Meter.CreateHistogram<double>("engine.job.delay", "s", "How long after it was due a job was taken.");
        _jobsFailed = Meter.CreateCounter<long>("engine.jobs.failed", description: "Failed handler attempts.");
        _dispatched = Meter.CreateCounter<long>("engine.outbox.dispatched", description: "History events written.");
        _abandoned = Meter.CreateUpDownCounter<long>(
            "engine.jobs.abandoned", description: "Handlers that ignored their timeout and still run after their attempt failed.");
        Meter.CreateObservableGauge(
            "engine.outbox.backlog",
            () => _backlog is { } backlog ? [new Measurement<long>(backlog.Rows)] : Array.Empty<Measurement<long>>(),
            description: "History rows waiting in the outbox, counted up to 10 000.");
        Meter.CreateObservableGauge(
            "engine.outbox.oldest_age",
            () => _backlog is { } backlog
                ? [new Measurement<double>(backlog.OldestAge?.TotalSeconds ?? 0)]
                : Array.Empty<Measurement<double>>(),
            "s",
            "How long the oldest history row in the outbox has waited.");
    }

    public Meter Meter { get; }

    /// <summary>
    /// Follows one command from here to its end: counted and timed when disposed, and traced as an
    /// <c>engine.command</c> activity.
    /// </summary>
    internal CommandTelemetry StartCommand(string tenantId, string command) => new(this, tenantId, command);

    /// <summary>
    /// Runs one command inside its telemetry: counted, timed and traced, with the outcome the result gives, or with
    /// the exception it throws. The one place where an outcome is classified.
    /// </summary>
    internal async Task<T> TrackAsync<T>(
        string tenantId, string command, Func<CommandTelemetry, Task<T>> run, Func<T, CommandOutcome> outcomeOf)
    {
        using var telemetry = StartCommand(tenantId, command);
        try
        {
            var result = await run(telemetry);
            telemetry.Succeeded(outcomeOf(result));
            return result;
        }
        catch (Exception failure)
        {
            telemetry.Failed(failure);
            throw;
        }
    }

    internal void CommandEnded(string command, string outcome, TimeSpan duration)
    {
        _commands.Add(1, new("command", command), new("outcome", outcome));
        _commandDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("command", command));
    }

    internal void ConflictOccurred(string command) => _conflicts.Add(1, new KeyValuePair<string, object?>("command", command));

    /// <summary>Counts the incidents of a commit that was stored.</summary>
    internal void IncidentsStored(IReadOnlyList<EngineEffect> effects)
    {
        foreach (var raised in effects.OfType<IncidentRaised>())
        {
            _incidents.Add(1, new KeyValuePair<string, object?>("code", raised.Code));
        }
    }

    internal void JobAcquired(AcquiredJob job, DateTimeOffset now)
    {
        var kind = new KeyValuePair<string, object?>("kind", job.Kind.ToString());
        _jobsAcquired.Add(1, kind);
        _jobDelay.Record((now - job.DueAt).TotalSeconds, kind);
    }

    /// <param name="final">Whether the attempt was the last one, which fails the job into an incident.</param>
    internal void HandlerAttemptFailed(bool final) => _jobsFailed.Add(1, new KeyValuePair<string, object?>("final", final));

    internal void HistoryDispatched(int events) => _dispatched.Add(events);

    /// <summary>A handler outlived its timeout and was left running (+1); <see cref="AbandonedHandlerEnded"/> takes it back.</summary>
    internal void HandlerAbandoned() => _abandoned.Add(1);

    /// <summary>An abandoned handler ended after all (−1).</summary>
    internal void AbandonedHandlerEnded() => _abandoned.Add(-1);

    internal void BacklogMeasured(OutboxBacklog backlog) => _backlog = backlog;
}
