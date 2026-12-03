using Engine.LoadTests.Driving;

namespace Engine.Integration.Tests.Load;

public sealed class HistogramTests
{
    [Fact]
    public void Percentile_is_within_one_bucket_above_the_true_value()
    {
        var histogram = new LatencyHistogram();
        for (var millis = 1; millis <= 10_000; millis++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(millis));
        }

        AssertWithinOneBucket(5000, histogram.Percentile(0.50));
        AssertWithinOneBucket(9900, histogram.Percentile(0.99));
        Assert.Equal(TimeSpan.FromSeconds(10), histogram.Max);
        Assert.Equal(10_000, histogram.Count);
    }

    [Fact]
    public void Empty_histogram_has_zero_percentiles()
    {
        var histogram = new LatencyHistogram();

        Assert.Equal(TimeSpan.Zero, histogram.Percentile(0.99));
        Assert.Equal(TimeSpan.Zero, histogram.Max);
        Assert.Equal(0, histogram.Count);
    }

    [Fact]
    public void Add_merges_counts()
    {
        var first = new LatencyHistogram();
        var second = new LatencyHistogram();
        var both = new LatencyHistogram();
        for (var millis = 1; millis <= 1000; millis++)
        {
            var value = TimeSpan.FromMilliseconds(millis);
            (millis % 2 == 0 ? first : second).Record(value);
            both.Record(value);
        }

        first.Add(second);

        Assert.Equal(both.Count, first.Count);
        Assert.Equal(both.Max, first.Max);
        Assert.Equal(both.Percentile(0.50), first.Percentile(0.50));
        Assert.Equal(both.Percentile(0.99), first.Percentile(0.99));
    }

    [Fact]
    public void Values_outside_the_range_land_in_the_end_buckets()
    {
        var histogram = new LatencyHistogram();

        histogram.Record(TimeSpan.FromMicroseconds(1));
        histogram.Record(TimeSpan.FromMinutes(5));

        Assert.Equal(2, histogram.Count);
        Assert.Equal(TimeSpan.FromMinutes(5), histogram.Max);
        Assert.True(histogram.Percentile(0.5) <= TimeSpan.FromMicroseconds(11), "The small value belongs to the first bucket.");
        Assert.True(histogram.Percentile(1.0) >= LatencyHistogram.UpperLimit, "The large value belongs to the last bucket.");
    }

    [Fact]
    public void Recording_from_many_threads_loses_nothing()
    {
        var histogram = new LatencyHistogram();

        Parallel.For(0, 8, _ =>
        {
            for (var index = 0; index < 10_000; index++)
            {
                histogram.Record(TimeSpan.FromMicroseconds(50 + index));
            }
        });

        Assert.Equal(80_000, histogram.Count);
    }

    private static void AssertWithinOneBucket(double trueMillis, TimeSpan actual)
    {
        Assert.InRange(actual.TotalMilliseconds, trueMillis, trueMillis * LatencyHistogram.GrowthFactor);
    }
}
