namespace Engine.Runtime;

/// <summary>The waits between attempts, for conflicts and for failed jobs alike.</summary>
internal static class Backoff
{
    /// <summary>
    /// <paramref name="baseDelay"/> × 2^(<paramref name="attempt"/> − 1), but at most <paramref name="max"/>. A caller
    /// that wants jitter applies it to the result.
    /// </summary>
    /// <param name="attempt">1 for the wait after the first failed attempt.</param>
    public static TimeSpan Exponential(TimeSpan baseDelay, TimeSpan max, int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(baseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, baseDelay);
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

        // In doubles, so that a high attempt reaches the cap instead of overflowing.
        var ticks = baseDelay.Ticks * Math.Pow(2, attempt - 1);
        return ticks >= max.Ticks ? max : TimeSpan.FromTicks((long)ticks);
    }
}
