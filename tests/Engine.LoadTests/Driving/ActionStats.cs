namespace Engine.LoadTests.Driving;

/// <summary>What an action sends; the client verdict on command latency looks at <see cref="Command"/> only.</summary>
internal enum ActionClass
{
    /// <summary>One request that is one command of the engine.</summary>
    Command,

    /// <summary>A read, which is no command.</summary>
    Read,

    /// <summary>More than one request (a claim and a completion): its latency is the sum, so it is reported and never judged against the p99 of one command.</summary>
    Composite,
}

/// <summary>How a call ended.</summary>
internal enum ActionOutcome
{
    Ok,

    /// <summary>
    /// The API refused a claim or a completion because the task was claimed or gone (409 task-claimed, 404 task-not-found). The feed gives
    /// every task to one user once, so none should happen: they are counted on their own and a run with more than
    /// <c>RunRules.RefusedShareLimit</c> of them is invalid, so that a task handed out twice cannot hide.
    /// </summary>
    Refused,

    /// <summary>Anything else: another status, a timeout, a transport error.</summary>
    Failed,

    /// <summary>The action found nothing to work on and sent no request; a run with starved calls in its window is invalid.</summary>
    Starved,

    /// <summary>The action chose not to send a request (a poll whose queue is full): neither work nor a failure.</summary>
    Skipped,
}

/// <summary>One action of the workload: <paramref name="RatePerSecond"/> calls a second of <paramref name="Run"/>.</summary>
internal sealed record ActionPlan(string Name, ActionClass Class, double RatePerSecond, Func<CancellationToken, Task<ActionOutcome>> Run);

/// <param name="WarmUp">Calls due in the warm-up are sent and not recorded.</param>
/// <param name="Duration">The measured window.</param>
/// <param name="TimelineInterval">How often the timeline gets a point.</param>
/// <param name="MaxInFlight">A call that is due while this many are running is not sent; it is counted as dropped.</param>
/// <param name="DrainTimeout">How long the calls still running at the end of the window get before they are cancelled and counted as failed.</param>
internal sealed record DriverSettings(TimeSpan WarmUp, TimeSpan Duration, TimeSpan TimelineInterval, int MaxInFlight, TimeSpan? DrainTimeout = null);

/// <summary>What happened in one interval of the window.</summary>
internal sealed record TimelinePoint(TimeSpan At, long Sent, long Failed, TimeSpan P99);

/// <summary>What the driver measured of one action in the window (the warm-up is not in it).</summary>
internal sealed record ActionStats(
    string Name,
    ActionClass Class,
    double IntendedRate,
    long Sent,
    long Ok,
    long Refused,
    long Failed,
    long Starved,
    long Dropped,
    TimeSpan P50,
    TimeSpan P95,
    TimeSpan P99,
    TimeSpan Max,
    IReadOnlyList<TimelinePoint> Timeline)
{
    public long Skipped { get; init; }

    /// <summary>Calls of the window that were still running when the run gave up waiting for them: <c>Sent</c> is the sum of every outcome and this.</summary>
    public long Abandoned { get; init; }

    /// <summary>How late the calls left the generator: send start minus due time (J14). A lagging generator makes the run invalid.</summary>
    public TimeSpan SendLagP50 { get; init; }

    public TimeSpan SendLagP99 { get; init; }

    public TimeSpan SendLagMax { get; init; }

    /// <summary>The type and message of the first exception an action threw (an action reports failures as outcomes, so this is a bug of the tool).</summary>
    public string? FirstFault { get; init; }
}

/// <summary>The schedule of one action: the <c>k</c>-th call (from 1) is due at <c>k / rate</c> after the start.</summary>
internal static class Schedule
{
    public static long DueCount(TimeSpan elapsed, double ratePerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratePerSecond);

        return elapsed <= TimeSpan.Zero ? 0 : (long)Math.Floor(elapsed.Ticks * ratePerSecond / TimeSpan.TicksPerSecond);
    }

    public static TimeSpan DueAt(long k, double ratePerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratePerSecond);
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);

        return TimeSpan.FromTicks((long)Math.Ceiling(k * TimeSpan.TicksPerSecond / ratePerSecond));
    }
}
