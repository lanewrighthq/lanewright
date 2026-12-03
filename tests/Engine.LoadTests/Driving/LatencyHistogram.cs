namespace Engine.LoadTests.Driving;

/// <summary>
/// The one percentile implementation of the tool (the driver and the host meters use it). Buckets grow by
/// <see cref="GrowthFactor"/> from <see cref="LowerLimit"/> to <see cref="UpperLimit"/>, so a percentile is never more than one
/// bucket (2 %) above the true value. Thread-safe and lock-free.
/// </summary>
internal sealed class LatencyHistogram
{
    public const double GrowthFactor = 1.02;

    public static readonly TimeSpan LowerLimit = TimeSpan.FromMicroseconds(10);
    public static readonly TimeSpan UpperLimit = TimeSpan.FromSeconds(60);

    // The upper bound of each bucket, in ticks; the last one is UpperLimit.
    private static readonly long[] Bounds = BuildBounds();

    private readonly long[] _counts = new long[Bounds.Length];
    private long _count;
    private long _maxTicks;

    public long Count => Interlocked.Read(ref _count);

    public TimeSpan Max => TimeSpan.FromTicks(Interlocked.Read(ref _maxTicks));

    /// <summary>A value below the range goes to the first bucket and one above it to the last.</summary>
    public void Record(TimeSpan value)
    {
        var ticks = Math.Max(value.Ticks, 0);
        var index = Array.BinarySearch(Bounds, ticks);
        if (index < 0)
        {
            index = Math.Min(~index, Bounds.Length - 1);
        }

        Interlocked.Increment(ref _counts[index]);
        Interlocked.Increment(ref _count);
        long seen;
        while (ticks > (seen = Interlocked.Read(ref _maxTicks)) && Interlocked.CompareExchange(ref _maxTicks, ticks, seen) != seen)
        {
            // Another thread raised the maximum first: look again.
        }
    }

    /// <summary>Records a duration given in seconds (the unit of the meters), without the millisecond rounding of <see cref="TimeSpan.FromSeconds(double)"/>.</summary>
    public void RecordSeconds(double seconds) => Record(FromSeconds(seconds));

    public static TimeSpan FromSeconds(double seconds) => TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond));

    /// <param name="fraction">From 0 to 1, for example 0.99.</param>
    /// <returns>The upper bound of the bucket that holds the value of that rank; zero when nothing was recorded.</returns>
    public TimeSpan Percentile(double fraction)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fraction, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fraction, 1);

        var total = Count;
        if (total == 0)
        {
            return TimeSpan.Zero;
        }

        var rank = Math.Max(1, (long)Math.Ceiling(fraction * total));
        long seen = 0;
        for (var index = 0; index < _counts.Length; index++)
        {
            seen += Interlocked.Read(ref _counts[index]);
            if (seen >= rank)
            {
                return TimeSpan.FromTicks(Bounds[index]);
            }
        }

        return TimeSpan.FromTicks(Bounds[^1]);
    }

    /// <summary>Adds the counts of another histogram to this one.</summary>
    public void Add(LatencyHistogram other)
    {
        ArgumentNullException.ThrowIfNull(other);

        for (var index = 0; index < _counts.Length; index++)
        {
            var count = Interlocked.Read(ref other._counts[index]);
            if (count > 0)
            {
                Interlocked.Add(ref _counts[index], count);
            }
        }

        Interlocked.Add(ref _count, other.Count);
        var otherMax = Interlocked.Read(ref other._maxTicks);
        long seen;
        while (otherMax > (seen = Interlocked.Read(ref _maxTicks)) && Interlocked.CompareExchange(ref _maxTicks, otherMax, seen) != seen)
        {
            // Another thread raised the maximum first: look again.
        }
    }

    private static long[] BuildBounds()
    {
        var bounds = new List<long>();
        var bound = (double)LowerLimit.Ticks;
        while (bound < UpperLimit.Ticks)
        {
            bounds.Add((long)Math.Ceiling(bound));
            bound *= GrowthFactor;
        }

        bounds.Add(UpperLimit.Ticks);
        return [.. bounds];
    }
}
