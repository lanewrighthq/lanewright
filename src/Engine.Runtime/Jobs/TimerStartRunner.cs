using Engine.Core.Execution;
using Engine.Persistence.Definitions;
using Engine.Persistence.Instances;
using Engine.Persistence.Jobs;
using Engine.Runtime.Commands;
using Engine.Runtime.Telemetry;
using Microsoft.Extensions.Logging;

namespace Engine.Runtime.Jobs;

/// <summary>
/// Fires the timer start event a job names: it starts an instance of the job's definition and schedules the next
/// firing on the cycle's grid, in one transaction that consumes the job. However many workers try, one firing
/// starts one instance.
/// </summary>
/// <remarks>
/// A firing that comes late (a stopped worker, a retry) starts one instance, not one for each missed time, and the
/// next job is on the first grid time after now (R47). Every attempt starts an instance with an id of its own, so
/// that an attempt after a failure can never collide with what an earlier one wrote (P11).
/// </remarks>
internal sealed class TimerStartRunner(
    DefinitionStore definitions,
    CommandProcessor commands,
    IInstanceStore instances,
    IIdGenerator ids,
    TimeProvider time,
    EngineMetrics metrics,
    ILogger<TimerStartRunner> logger)
{
    /// <summary>Fires the timer start job a worker has taken.</summary>
    /// <returns>
    /// <see cref="CommitOutcome.Committed"/>, or <see cref="CommitOutcome.JobGone"/> if another worker fired it or a
    /// new version of the process cancelled it; then nothing was stored.
    /// </returns>
    /// <exception cref="ArgumentException">The job is not a timer start job.</exception>
    public async Task<CommitOutcome> FireAsync(AcquiredJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Kind != StoredJobKind.TimerStart || job.DefinitionId is not { } definitionId)
        {
            throw new ArgumentException($"The job {job.Id} is not a timer start job.", nameof(job));
        }

        // A start by timer is a command like any other, counted and traced the same way (F24).
        return await metrics.TrackAsync(
            job.TenantId,
            nameof(StartInstance),
            telemetry =>
            {
                telemetry.SetAttempts(1);
                return FireOnceAsync(job, definitionId, telemetry, ct);
            },
            outcome => outcome == CommitOutcome.Committed ? CommandOutcome.Applied : CommandOutcome.JobGone);
    }

    private async Task<CommitOutcome> FireOnceAsync(
        AcquiredJob job, Guid definitionId, CommandTelemetry telemetry, CancellationToken ct)
    {
        var definition = await definitions.GetAsync(job.TenantId, definitionId, ct)
            ?? throw new InvalidOperationException(
                $"The timer start job {job.Id} names the definition {definitionId}, which the tenant does not have.");
        var start = commands.PrepareStart(definition, new StartInstance(ids.NewId(), null, null, job.ElementId));
        telemetry.SetInstance(start.InstanceId);
        var (next, cycleStopped) = NextFiring(job);

        var outcome = await instances.CommitTimerStartAsync(
            new TimerStartFire(start, definition.Key, job.Id, job.ElementId, next), ct);
        if (outcome == CommitOutcome.Committed)
        {
            metrics.IncidentsStored(start.Effects);
        }

        if (cycleStopped && outcome == CommitOutcome.Committed)
        {
            Log.TimerStartCycleStopped(logger, job.TenantId, definition.Key, job.ElementId);
        }

        return outcome;
    }

    // The first grid time after both now and the time this job was due. No payload: a one-off timer.
    private (NextTimerStart? Next, bool CycleStopped) NextFiring(AcquiredJob job)
    {
        if (job.Payload is null)
        {
            return (null, false);
        }

        var now = time.GetUtcNow();
        var after = now > job.DueAt ? now : job.DueAt;
        if (!TimerStartPayload.Parse(job.Payload).ToCycle().TryFirstAfter(after, out var next))
        {
            return (null, true);
        }

        return next is { } occurrence
            ? (new NextTimerStart(ids.NewId(), occurrence.DueAt, job.Payload), false)
            : (null, false);
    }
}
