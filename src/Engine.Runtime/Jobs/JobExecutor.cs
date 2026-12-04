using System.Diagnostics;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Persistence.Instances;
using Engine.Persistence.Jobs;
using Engine.Runtime.Commands;
using Engine.Runtime.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Jobs;

/// <summary>
/// One worker: takes due jobs under a lease and carries each out through the command processor. A service task's
/// handler runs outside any transaction; its outcome is a command of its own. A timer start job goes to
/// <see cref="TimerStartRunner"/>.
/// </summary>
/// <remarks>
/// <para>
/// A failed attempt of a handler (an exception, a timeout, no handler, a result the instance cannot take) uses up one
/// retry and backs off; the last one sends <see cref="FailJob"/>, which raises an incident (CONTRACT 6 and 7).
/// </para>
/// <para>
/// Any other failure is the engine's (the database, conflicts, a bug). It uses up no retry and raises no incident:
/// the job backs off the same way and the whole job runs again, handler included (K30). A handler therefore uses the
/// job id to make its effect happen once.
/// </para>
/// <para>
/// Every command a job sends is fenced by the worker's lease (P13): once the lease ran out and another worker took
/// the job, the late outcome stores nothing, and the worker that holds the job decides it. A handler that does not
/// stop when its time is up is abandoned: the attempt fails, and the handler's task is left to end on its own
/// (Review Focus 1).
/// </para>
/// </remarks>
internal sealed class JobExecutor
{
    private readonly JobStore _jobs;
    private readonly CommandProcessor _commands;
    private readonly IInstanceStore _instances;
    private readonly TimerStartRunner _timerStarts;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly JobExecutorOptions _options;
    private readonly ILogger<JobExecutor> _logger;
    private readonly EngineMetrics _metrics;

    /// <exception cref="ArgumentException">
    /// An option is out of range, or the handler timeout is not shorter than the lease.
    /// </exception>
    public JobExecutor(
        JobStore jobs,
        CommandProcessor commands,
        IInstanceStore instances,
        TimerStartRunner timerStarts,
        IServiceScopeFactory scopes,
        TimeProvider time,
        IOptions<JobExecutorOptions> options,
        EngineMetrics metrics,
        ILogger<JobExecutor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Validated();
        _jobs = jobs;
        _commands = commands;
        _instances = instances;
        _timerStarts = timerStarts;
        _scopes = scopes;
        _time = time;
        _logger = logger;
        _metrics = metrics;
        WorkerId = _options.WorkerId ?? $"{Environment.MachineName}-{Guid.NewGuid():N}";
    }

    /// <summary>The name of this worker in its leases.</summary>
    public string WorkerId { get; }

    /// <summary>
    /// Runs jobs until the token is cancelled, in two lanes with slots of their own (P17): at most
    /// <see cref="JobExecutorOptions.TimerConcurrency"/> timers and <see cref="JobExecutorOptions.MaxConcurrency"/>
    /// service jobs at a time, so that service handlers that hang never hold up a timer. In each lane a freed slot is
    /// filled at once (P12); when nothing is due, the lane waits <see cref="JobExecutorOptions.PollInterval"/>. A
    /// failed acquisition is logged and tried again after a wait that grows while it keeps failing
    /// (<see cref="FailureBackoff"/>).
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled, once the running jobs have ended.</exception>
    public async Task RunAsync(CancellationToken ct)
    {
        // A lane that fails stops the other, so that the service hosting both starts them again together.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAll(
            RunLaneAsync(JobLane.Timers, _options.TimerConcurrency, stop),
            RunLaneAsync(JobLane.Services, _options.MaxConcurrency, stop));
    }

    private async Task RunLaneAsync(JobLane lane, int concurrency, CancellationTokenSource stop)
    {
        try
        {
            await RunLaneAsync(lane, concurrency, stop.Token);
        }
        catch
        {
            await stop.CancelAsync();
            throw;
        }
    }

    private async Task RunLaneAsync(JobLane lane, int concurrency, CancellationToken ct)
    {
        var slots = new SemaphoreSlim(concurrency, concurrency);
        var backoff = new FailureBackoff(_options.PollInterval, _time);
        try
        {
            while (true)
            {
                await slots.WaitAsync(ct);
                var free = 1;
                while (free < _options.BatchSize && slots.Wait(0, CancellationToken.None))
                {
                    free++;
                }

                IReadOnlyList<AcquiredJob> acquired;
                var started = _time.GetTimestamp();
                try
                {
                    acquired = await AcquireAsync(free, lane, ct);
                    backoff.Succeeded();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    slots.Release(free);
                    throw;
                }
                catch (Exception failure)
                {
                    slots.Release(free);
                    Log.JobRoundFailed(_logger, failure);
                    await Task.Delay(backoff.Failed(started), _time, ct);
                    continue;
                }

                if (acquired.Count < free)
                {
                    slots.Release(free - acquired.Count);
                }

                foreach (var job in acquired)
                {
                    _ = RunInSlotAsync(job, slots, ct);
                }

                // Fewer than asked for: nothing more is due now.
                if (acquired.Count < free)
                {
                    await Task.Delay(_options.PollInterval, _time, ct);
                }
            }
        }
        finally
        {
            // Every running job gives its slot back when it ends; holding all of them means none runs any more.
            for (var i = 0; i < concurrency; i++)
            {
                await slots.WaitAsync(CancellationToken.None);
            }

            slots.Dispose();
        }
    }

    /// <summary>
    /// One round, for tests and tools: takes up to a batch of due jobs, carries them out (at most
    /// <see cref="JobExecutorOptions.MaxConcurrency"/> at a time) and returns when they have ended.
    /// </summary>
    /// <returns>How many jobs the round took.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled; the jobs not finished keep their lease.</exception>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var acquired = await AcquireAsync(_options.BatchSize, JobLane.Any, ct);
        var started = new System.Collections.Concurrent.ConcurrentDictionary<Guid, bool>();
        try
        {
            await Parallel.ForEachAsync(
                acquired,
                new ParallelOptions { MaxDegreeOfParallelism = _options.MaxConcurrency, CancellationToken = ct },
                async (job, token) =>
                {
                    started[job.Id] = true;
                    await RunJobAsync(job, token);
                });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The jobs shutdown kept from starting go back at once, not after their lease (M4).
            foreach (var job in acquired.Where(job => !started.ContainsKey(job.Id)))
            {
                await ReleaseAsync(job);
            }

            throw;
        }

        return acquired.Count;
    }

    private async Task<IReadOnlyList<AcquiredJob>> AcquireAsync(int limit, JobLane lane, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var acquired = await _jobs.AcquireAsync(WorkerId, now, _options.LeaseDuration, limit, lane, ct);
        foreach (var job in acquired)
        {
            _metrics.JobAcquired(job, now);
        }

        return acquired;
    }

    private async Task RunInSlotAsync(AcquiredJob job, SemaphoreSlim slots, CancellationToken ct)
    {
        try
        {
            await RunJobAsync(job, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: the job has been given back.
        }
        finally
        {
            slots.Release();
        }
    }

    // A job's failure never ends the round; only shutdown does.
    private async Task RunJobAsync(AcquiredJob job, CancellationToken ct)
    {
        var watch = new HandlerWatch();
        using var activity = EngineTelemetry.ActivitySource.StartActivity("engine.job");
        activity?.SetTag("engine.tenant", job.TenantId);
        activity?.SetTag("engine.job_id", job.Id.ToString());
        activity?.SetTag("engine.job_kind", job.Kind.ToString());
        try
        {
            switch (job.Kind)
            {
                case StoredJobKind.Service:
                    await RunServiceAsync(job, activity, watch, ct);
                    break;
                case StoredJobKind.Timer:
                    await SendAsync(job, new FireTimer(job.Id), ct);
                    break;
                case StoredJobKind.TimerStart:
                    if (await _timerStarts.FireAsync(job, ct) == CommitOutcome.JobGone)
                    {
                        Log.TimerStartJobGone(_logger, job.TenantId, job.Id);
                    }

                    break;
                default:
                    throw new NotSupportedException($"Jobs of the kind {job.Kind} are not known.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown: the job goes back with no attempt counted, for another worker to take at once (M4), unless
            // its handler is still running. That one keeps the lease, which runs out on its own, so that no second
            // worker runs the job beside it (N1); the handler is abandoned as at a timeout.
            if (!watch.StillRunning)
            {
                await ReleaseAsync(job);
            }

            throw;
        }
        catch (Exception failure)
        {
            // The engine's failure, not the handler's: the whole job runs again later (K30, P11).
            activity?.SetStatus(ActivityStatusCode.Error, failure.GetType().Name);
            var dueAt = _time.GetUtcNow() + RetryBackoff(job);
            Log.JobEngineFailure(_logger, failure, job.TenantId, job.Id, dueAt);
            await GiveBackAsync(job, dueAt);
        }
    }

    private async Task RunServiceAsync(AcquiredJob job, Activity? activity, HandlerWatch watch, CancellationToken ct)
    {
        var instanceId = job.InstanceId
            ?? throw new InvalidOperationException($"The service job {job.Id} belongs to no instance.");
        var stored = await _instances.LoadAsync(job.TenantId, InstanceTarget.Instance(instanceId), ct);
        var state = stored is null ? null : InstanceStateSerializer.Deserialize(stored.StateJson);
        if (state is null || !state.AwaitsJob(job.Id))
        {
            // Nobody waits for it any more: consumed without running the handler (CONTRACT 5).
            await _instances.ConsumeJobAsync(job.TenantId, job.Id, ct);
            return;
        }

        var outcome = await RunHandlerAsync(job, instanceId, state, watch, ct);
        if (outcome.Failure is null)
        {
            try
            {
                await SendAsync(job, new CompleteJob(job.Id, outcome.Variables), ct);
                return;
            }
            catch (ExecutionException invalid) when (invalid.Code == ExecutionErrorCode.InvalidVariables)
            {
                // The handler produced what the state cannot hold (CONTRACT 7).
                outcome = HandlerOutcome.Failed(invalid.Message, invalid);
            }
            catch (EngineException tooLarge) when (tooLarge.Code == EngineErrorCode.StateTooLarge)
            {
                outcome = HandlerOutcome.Failed(tooLarge.Message, tooLarge);
            }
        }

        activity?.SetStatus(ActivityStatusCode.Error, outcome.Exception?.GetType().Name);
        await FailAttemptAsync(job, StorableText.Sanitize(outcome.Failure!), outcome.Exception, ct);
    }

    // The handler's variables, re-parsed so that the core can check them (CONTRACT 9), or why the attempt failed.
    private async Task<HandlerOutcome> RunHandlerAsync(
        AcquiredJob job, Guid instanceId, InstanceState state, HandlerWatch watch, CancellationToken ct)
    {
        var type = job.HandlerType ?? "";
        var scope = _scopes.CreateAsyncScope();
        IServiceTaskHandler? handler;
        try
        {
            handler = scope.ServiceProvider.GetKeyedService<IServiceTaskHandler>(type);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }

        if (handler is null)
        {
            await scope.DisposeAsync();
            return HandlerOutcome.Failed($"No handler is registered for '{type}'.", null);
        }

        var timeout = new CancellationTokenSource(_options.HandlerTimeout, _time);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var context = new ServiceTaskContext(
            job.TenantId, job.Id, instanceId, job.ElementId, type, state.Variables.DeepClone().AsObject(), job.Attempts + 1);

        // On a thread of its own, so that a handler that blocks, even before its first await, holds up nothing.
        var running = Task.Run(() => handler.HandleAsync(context, linked.Token), CancellationToken.None);
        try
        {
            // Waits for the handler only as long as the token allows: one that ignores its token is abandoned.
            var result = await running.WaitAsync(linked.Token);
            return HandlerOutcome.Succeeded(result is null ? null : JsonNode.Parse(result.ToJsonString())!.AsObject());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown has asked the handler to stop: it gets a short grace to end before the job may go back (N1).
            await ((Task)running.WaitAsync(_options.ShutdownGrace, _time, CancellationToken.None))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            watch.StillRunning = !running.IsCompleted;
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return HandlerOutcome.Failed($"The handler did not finish within {_options.HandlerTimeout}.", null);
        }
        catch (Exception failure)
        {
            // Whatever the handler threw, or a result that is not JSON: the attempt failed.
            return HandlerOutcome.Failed($"{failure.GetType().Name}: {failure.Message}", failure);
        }
        finally
        {
            if (running.IsCompleted)
            {
                await ReleaseAsync(scope, linked, timeout);
            }
            else
            {
                Log.JobHandlerAbandoned(_logger, job.TenantId, job.Id);
                _metrics.HandlerAbandoned();
                _ = running.ContinueWith(
                        ended => EndAbandonedAsync(ended, job, scope, linked, timeout),
                        CancellationToken.None,
                        TaskContinuationOptions.None,
                        TaskScheduler.Default)
                    .Unwrap();
            }
        }
    }

    // The handler of a failed attempt ended after all: its outcome is only logged, and its scope goes now.
    private async Task EndAbandonedAsync(
        Task<JsonObject?> ended, AcquiredJob job, AsyncServiceScope scope, CancellationTokenSource linked, CancellationTokenSource timeout)
    {
        // Taken back first: whatever happens below, the handler no longer runs.
        _metrics.AbandonedHandlerEnded();
        try
        {
            // Read whatever the log level is: it also marks the task's exception as observed.
            var thrown = ended.Exception?.GetBaseException();
            Log.AbandonedHandlerEnded(_logger, thrown, job.TenantId, job.Id, ended.Status);
            await ReleaseAsync(scope, linked, timeout);
        }
        catch (Exception failure)
        {
            Log.AbandonedHandlerEnded(_logger, failure, job.TenantId, job.Id, ended.Status);
        }
    }

    private static async Task ReleaseAsync(AsyncServiceScope scope, CancellationTokenSource linked, CancellationTokenSource timeout)
    {
        linked.Dispose();
        timeout.Dispose();
        await scope.DisposeAsync();
    }

    // One retry used up: back off, or, after the last one, fail the job into an incident (CONTRACT 6).
    private async Task FailAttemptAsync(AcquiredJob job, string failure, Exception? exception, CancellationToken ct)
    {
        Log.JobAttemptFailed(_logger, exception, job.TenantId, job.Id, job.ElementId, job.Attempts + 1, failure);
        _metrics.HandlerAttemptFailed(final: job.Retries <= 1);
        if (job.Retries > 1)
        {
            if (!await _jobs.RescheduleAsync(job, _time.GetUtcNow() + RetryBackoff(job), consumeRetry: true, ct))
            {
                Log.JobLeaseLost(_logger, job.TenantId, job.Id);
            }

            return;
        }

        await SendAsync(job, new FailJob(job.Id, failure), ct);
    }

    // A job's command, fenced by this worker's lease on the job (P13).
    private async Task SendAsync(AcquiredJob job, EngineCommand command, CancellationToken ct)
    {
        var instanceId = job.InstanceId ?? throw new InvalidOperationException($"The job {job.Id} belongs to no instance.");
        var result = await _commands.ExecuteAsync(
            new CommandRequest(job.TenantId, InstanceTarget.Instance(instanceId), command)
            {
                ConsumedJobLease = job.Lease,
            },
            ct);
        if (result.Outcome == CommandOutcome.JobGone)
        {
            Log.JobLeaseLost(_logger, job.TenantId, job.Id);
        }
    }

    // At shutdown. Not cancelled by it: one short statement, which spares the job the wait for its lease. If it fails,
    // the job waits for its lease to end.
    private async Task ReleaseAsync(AcquiredJob job)
    {
        try
        {
            await _jobs.ReleaseAsync(job, _time.GetUtcNow(), CancellationToken.None);
        }
        catch (Exception failure)
        {
            Log.JobRescheduleFailed(_logger, failure, job.TenantId, job.Id, job.LockedUntil);
        }
    }

    // After an engine failure. If this fails too, the job waits for its lease to end.
    private async Task GiveBackAsync(AcquiredJob job, DateTimeOffset dueAt)
    {
        try
        {
            // Not cancelled by shutdown: it is short, and it spares the job the wait for its lease.
            if (!await _jobs.RescheduleAsync(job, dueAt, consumeRetry: false, CancellationToken.None))
            {
                Log.JobLeaseLost(_logger, job.TenantId, job.Id);
            }
        }
        catch (Exception failure)
        {
            Log.JobRescheduleFailed(_logger, failure, job.TenantId, job.Id, job.LockedUntil);
        }
    }

    // 10 s, 20 s, 40 s … for the attempt after this one.
    private TimeSpan RetryBackoff(AcquiredJob job) =>
        Backoff.Exponential(_options.RetryBackoffBase, _options.RetryBackoffMax, job.Attempts + 1);

    private readonly record struct HandlerOutcome(JsonObject? Variables, string? Failure, Exception? Exception)
    {
        public static HandlerOutcome Succeeded(JsonObject? variables) => new(variables, null, null);

        public static HandlerOutcome Failed(string failure, Exception? exception) => new(null, failure, exception);
    }

    // Whether shutdown left a job's handler running, so that the job keeps its lease.
    private sealed class HandlerWatch
    {
        public bool StillRunning { get; set; }
    }
}
