using Engine.Core.Execution;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Core.Tests.Execution;

public class IdGeneratorTests
{
    [Fact]
    public void Ids_are_version_7_ordered_by_the_clock()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var ids = new GuidV7IdGenerator(time);

        var first = ids.NewId();
        time.Advance(TimeSpan.FromMilliseconds(1));
        var second = ids.NewId();

        Assert.Equal(7, first.Version);
        Assert.NotEqual(first, second);
        Assert.True(first.CompareTo(second) < 0);
        // The first 48 bits are the Unix time in milliseconds.
        Assert.Equal(time.GetUtcNow().ToUnixTimeMilliseconds(), long.Parse(second.ToString("N")[..12], System.Globalization.NumberStyles.HexNumber, null));
    }
}
