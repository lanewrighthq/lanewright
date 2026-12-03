using System.Diagnostics;

namespace Engine.LoadTests.Driving;

/// <summary>
/// An open-loop generator (K104): the <c>k</c>-th call of a plan is due at <c>k / rate</c> and is started when it is due, whether
/// or not the earlier calls have ended. Latency is taken from the due time, so a slow system, or a slow generator, shows in the
/// number and is never hidden by a client that waits. A call that is due while <see cref="DriverSettings.MaxInFlight"/> calls
/// run is dropped and counted. The window is the half-open span after the warm-up: a window of <c>D</c> seconds at <c>r</c> calls a second
/// has exactly <c>r * D</c> calls.
/// </summary>
internal static class OpenLoopDriver
{
    /// <summary>How long the no-op self-check runs (the generator's own cost at the run's rate).</summary>
    public static readonly TimeSpan SelfCheckDuration = TimeSpan.FromSeconds(5);

    /// <summary>The p99 of a no-op action above which the generator cannot hold the run's rate; also the limit of the send lag of a run.</summary>
    public static readonly TimeSpan SelfCheckLimit = TimeSpan.FromMilliseconds(1);

    /// <summary>How long calls that are still running at the end get before they are cancelled.</summary>
    public static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(30);

    // The self-check never drops: it measures the generator, not the system.
    private const int SelfCheckMaxInFlight = 100_000;

    // The pacing thread sleeps only while the next call is further away than twice this, and wakes this much early.
    private static readonly TimeSpan SleepMargin = TimeSpan.FromMilliseconds(20);

    /// <exception cref="ArgumentException">No plan, a rate that is not positive, or two plans with one name.</exception>
    public static async Task<IReadOnlyList<ActionStats>> RunAsync(IReadOnlyList<ActionPlan> plans, DriverSettings settings, CancellationToken ct) =>
        (await RunWithLagAsync(plans, settings, ct)).Actions;

    /// <summary>
    /// <see cref="RunAsync"/> and the send lag of the whole generator: the p99 over every call of every plan in the window. A plan of a few
    /// calls a second has too few calls for a p99 of its own, and the generator is one thing (J14).
    /// </summary>
    public static async Task<DriverResult> RunWithLagAsync(IReadOnlyList<ActionPlan> plans, DriverSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(settings);
        if (plans.Count == 0 || plans.Any(plan => plan.RatePerSecond <= 0) || plans.Select(plan => plan.Name).Distinct().Count() != plans.Count)
        {
            throw new ArgumentException("A run needs plans with different names and positive rates.", nameof(plans));
        }

        using var run = new Run(plans, settings, ct);
        return await run.ExecuteAsync();
    }

    /// <param name="SendLagP99">How late the calls left the generator, over every call of the window: send start minus due time.</param>
    internal sealed record DriverResult(IReadOnlyList<ActionStats> Actions, TimeSpan SendLagP99);

    /// <returns>The p99 of a no-op action at the given rate: what the generator itself costs.</returns>
    public static async Task<TimeSpan> SelfCheckAsync(double ratePerSecond, CancellationToken ct, TimeSpan? duration = null)
    {
        var plan = new ActionPlan("self-check", ActionClass.Read, ratePerSecond, _ => Task.FromResult(ActionOutcome.Ok));
        var length = duration ?? SelfCheckDuration;
        var stats = await RunAsync([plan], new DriverSettings(TimeSpan.Zero, length, length, SelfCheckMaxInFlight), ct);
        return stats[0].P99;
    }

    private sealed class Run : IDisposable
    {
        private readonly PlanRun[] _runs;
        private readonly DriverSettings _settings;
        private readonly CancellationToken _ct;
        private readonly CancellationTokenSource _callCancel;
        private readonly Stopwatch _clock = new();
        private readonly LatencyHistogram _sendLag = new();
        private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _inFlight;
        private volatile bool _pacingDone;

        public Run(IReadOnlyList<ActionPlan> plans, DriverSettings settings, CancellationToken ct)
        {
            _settings = settings;
            _ct = ct;
            _runs = [.. plans.Select(plan => new PlanRun(plan))];
            _callCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        }

        private TimeSpan Total => _settings.WarmUp + _settings.Duration;

        public void Dispose() => _callCancel.Dispose();

        public async Task<DriverResult> ExecuteAsync()
        {
            _clock.Start();
            using var timelineStop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
            var timeline = TimelineAsync(timelineStop.Token);

            var pacing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    Pace();
                    pacing.SetResult();
                }
                catch (Exception failure)
                {
                    pacing.SetException(failure);
                }
            })
            { IsBackground = true, Name = "open-loop pacer", Priority = ThreadPriority.Highest };
            thread.Start();
            await pacing.Task;

            _pacingDone = true;
            if (Volatile.Read(ref _inFlight) == 0)
            {
                _idle.TrySetResult();
            }

            var drain = _settings.DrainTimeout ?? DefaultDrainTimeout;
            if (await Task.WhenAny(_idle.Task, Task.Delay(drain, CancellationToken.None)) != _idle.Task)
            {
                // Calls that outlive the window get the same time again to end after they are cancelled; the ones that still run are counted as abandoned.
                await _callCancel.CancelAsync();
                await Task.WhenAny(_idle.Task, Task.Delay(drain, CancellationToken.None));
            }

            await timelineStop.CancelAsync();
            await timeline;
            return new DriverResult([.. _runs.Select(run => run.Stats())], _sendLag.Percentile(0.99));
        }

        // Walks the merged schedule of every plan on one thread, which holds a core: Windows timers are too coarse for thousands of events a second.
        private void Pace()
        {
            var queue = new PriorityQueue<PlanRun, long>();
            foreach (var run in _runs)
            {
                queue.Enqueue(run, Schedule.DueAt(run.NextK, run.Plan.RatePerSecond).Ticks);
            }

            while (queue.TryDequeue(out var next, out var dueTicks))
            {
                if (dueTicks > Total.Ticks || !WaitUntil(dueTicks))
                {
                    // This plan is finished, or the run was cancelled: it is not scheduled again.
                    continue;
                }

                Dispatch(next, dueTicks);
                next.NextK++;
                queue.Enqueue(next, Schedule.DueAt(next.NextK, next.Plan.RatePerSecond).Ticks);
            }
        }

        private bool WaitUntil(long dueTicks)
        {
            while (true)
            {
                if (_ct.IsCancellationRequested)
                {
                    return false;
                }

                var remaining = dueTicks - _clock.Elapsed.Ticks;
                if (remaining <= 0)
                {
                    return true;
                }

                if (remaining > SleepMargin.Ticks * 2)
                {
                    Thread.Sleep(TimeSpan.FromTicks(remaining - SleepMargin.Ticks));
                }
                else
                {
                    Thread.Yield();
                }
            }
        }

        private void Dispatch(PlanRun run, long dueTicks)
        {
            var inWindow = dueTicks > _settings.WarmUp.Ticks;
            if (Interlocked.Increment(ref _inFlight) > _settings.MaxInFlight)
            {
                Interlocked.Decrement(ref _inFlight);
                if (inWindow)
                {
                    run.Dropped.Increment();
                }

                return;
            }

            if (inWindow)
            {
                run.Started();
            }

            // Started on the pacing thread: a queue in front of the thread pool would put the system under test into the generator's lag.
            new Call(this, run, dueTicks, inWindow).Start();
        }

        private async Task TimelineAsync(CancellationToken stop)
        {
            try
            {
                // The warm-up is not on the timeline: the first point ends one interval after the window began.
                await Task.Delay(_settings.WarmUp, stop);
                var windowStart = _clock.Elapsed;
                using var timer = new PeriodicTimer(_settings.TimelineInterval);
                while (await timer.WaitForNextTickAsync(stop))
                {
                    foreach (var run in _runs)
                    {
                        run.TakePoint(_clock.Elapsed - windowStart);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // The run is over: the points up to now are all there is.
            }
        }

        private void CallEnded()
        {
            if (Interlocked.Decrement(ref _inFlight) == 0 && _pacingDone)
            {
                _idle.TrySetResult();
            }
        }

        private sealed class Call(Run owner, PlanRun run, long dueTicks, bool inWindow)
        {
            public void Start() => _ = ExecuteAsync();

            private async Task ExecuteAsync()
            {
                var sendLag = owner._clock.Elapsed.Ticks - dueTicks;
                ActionOutcome outcome;
                try
                {
                    outcome = await run.Plan.Run(owner._callCancel.Token);
                }
                catch (OperationCanceledException) when (owner._callCancel.IsCancellationRequested)
                {
                    outcome = ActionOutcome.Failed;
                }
                catch (Exception failure)
                {
                    run.RememberFault(failure);
                    outcome = ActionOutcome.Failed;
                }

                if (inWindow)
                {
                    var lag = TimeSpan.FromTicks(Math.Max(sendLag, 0));
                    owner._sendLag.Record(lag);
                    run.Record(outcome, TimeSpan.FromTicks(owner._clock.Elapsed.Ticks - dueTicks), lag);
                }

                owner.CallEnded();
            }
        }
    }

    private sealed class Counter
    {
        private long _value;

        public long Value => Interlocked.Read(ref _value);

        public void Increment() => Interlocked.Increment(ref _value);
    }

    private sealed class PlanRun(ActionPlan plan)
    {
        private static readonly ActionOutcome[] Timed = [ActionOutcome.Ok, ActionOutcome.Refused, ActionOutcome.Failed];

        private readonly LatencyHistogram _latency = new();
        private readonly LatencyHistogram _sendLag = new();
        private readonly Dictionary<ActionOutcome, Counter> _outcomes = Enum.GetValues<ActionOutcome>().ToDictionary(outcome => outcome, _ => new Counter());
        private readonly List<TimelinePoint> _timeline = [];
        private LatencyHistogram _interval = new();
        private long _sentAtLastPoint;
        private long _failedAtLastPoint;
        private string? _firstFault;

        public ActionPlan Plan { get; } = plan;

        public long NextK { get; set; } = 1;

        public Counter Sent { get; } = new();

        public Counter Dropped { get; } = new();

        private readonly object _gate = new();
        private long _pending;
        private bool _closed;

        /// <summary>A call of the window was sent.</summary>
        public void Started()
        {
            Sent.Increment();
            Interlocked.Increment(ref _pending);
        }

        public void Record(ActionOutcome outcome, TimeSpan latency, TimeSpan sendLag)
        {
            lock (_gate)
            {
                // A call that ends after the run has closed its books was counted as abandoned: it is counted once.
                if (_closed)
                {
                    return;
                }

                Interlocked.Decrement(ref _pending);
                _outcomes[outcome].Increment();
                if (Timed.Contains(outcome))
                {
                    _latency.Record(latency);
                    Volatile.Read(ref _interval).Record(latency);
                    _sendLag.Record(sendLag);
                }
            }
        }

        public void RememberFault(Exception failure) =>
            Interlocked.CompareExchange(ref _firstFault, $"{failure.GetType().Name}: {failure.Message}", null);

        public void TakePoint(TimeSpan at)
        {
            var interval = Interlocked.Exchange(ref _interval, new LatencyHistogram());
            var sent = Sent.Value;
            var failed = _outcomes[ActionOutcome.Failed].Value;
            _timeline.Add(new TimelinePoint(at, sent - _sentAtLastPoint, failed - _failedAtLastPoint, interval.Percentile(0.99)));
            _sentAtLastPoint = sent;
            _failedAtLastPoint = failed;
        }

        public ActionStats Stats()
        {
            long abandoned;
            lock (_gate)
            {
                _closed = true;
                abandoned = Interlocked.Read(ref _pending);
            }

            return Stats(abandoned);
        }

        private ActionStats Stats(long abandoned) => new(
            Plan.Name,
            Plan.Class,
            Plan.RatePerSecond,
            Sent.Value,
            _outcomes[ActionOutcome.Ok].Value,
            _outcomes[ActionOutcome.Refused].Value,
            _outcomes[ActionOutcome.Failed].Value,
            _outcomes[ActionOutcome.Starved].Value,
            Dropped.Value,
            _latency.Percentile(0.50),
            _latency.Percentile(0.95),
            _latency.Percentile(0.99),
            _latency.Max,
            [.. _timeline])
        {
            Skipped = _outcomes[ActionOutcome.Skipped].Value,
            Abandoned = abandoned,
            SendLagP50 = _sendLag.Percentile(0.50),
            SendLagP99 = _sendLag.Percentile(0.99),
            SendLagMax = _sendLag.Max,
            FirstFault = _firstFault,
        };
    }
}
