namespace Engine.Runtime;

/// <summary>The loop of the runtime's background services (F27).</summary>
internal static class PollingLoop
{
    /// <summary>
    /// Runs rounds until the token is cancelled. A round that reports no more work waiting is followed by a wait of
    /// <paramref name="interval"/>. A failed round, whose exception goes to <paramref name="roundFailed"/>, is
    /// followed by the wait of a <see cref="FailureBackoff"/>, so that a failure that repeats is neither retried nor
    /// logged many times a second. Nothing else leaves the loop: shutdown ends it quietly (F4).
    /// </summary>
    /// <param name="round">One round; <c>true</c> if more work is waiting, so the next one follows at once.</param>
    public static async Task RunAsync(
        Func<CancellationToken, Task<bool>> round,
        TimeSpan interval,
        TimeProvider time,
        Action<Exception> roundFailed,
        CancellationToken stoppingToken)
    {
        var backoff = new FailureBackoff(interval, time);
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = time.GetTimestamp();
            TimeSpan? wait;
            try
            {
                var moreWaiting = await round(stoppingToken);
                backoff.Succeeded();
                wait = moreWaiting ? null : interval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                roundFailed(failure);
                wait = backoff.Failed(started);
            }

            if (wait is { } delay)
            {
                try
                {
                    await Task.Delay(delay, time, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }
}

/// <summary>
/// The wait after a failed round of a loop: it doubles with each failure in a row, from the loop's interval up to a
/// minute. A success starts the count anew, and so does a round that ran for a minute or more before it failed.
/// </summary>
internal sealed class FailureBackoff(TimeSpan interval, TimeProvider time)
{
    // The longest wait after a failure, also for a loop whose interval is longer.
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    private readonly TimeSpan _firstWait = interval < MaxWait ? interval : MaxWait;
    private int _failures;

    public void Succeeded() => _failures = 0;

    /// <param name="started">The <see cref="TimeProvider.GetTimestamp"/> of the start of the round that failed.</param>
    /// <returns>How long to wait before the next round.</returns>
    public TimeSpan Failed(long started)
    {
        _failures = time.GetElapsedTime(started) >= MaxWait ? 1 : _failures + 1;
        return Backoff.Exponential(_firstWait, MaxWait, _failures);
    }
}
