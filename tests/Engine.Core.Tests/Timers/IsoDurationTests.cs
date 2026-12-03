using System.Globalization;
using Engine.Core.Timers;

namespace Engine.Core.Tests.Timers;

public class IsoDurationTests
{
    private static DateTimeOffset Date(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    [Fact]
    public void Parses_every_component() => Assert.Equal(
        new IsoDuration(1, 2, 3, new TimeSpan(4, 5, 6)),
        IsoDuration.Parse("P1Y2M3DT4H5M6S"));

    [Fact]
    public void Weeks_become_days() =>
        Assert.Equal(new IsoDuration(0, 0, 14, TimeSpan.Zero), IsoDuration.Parse("P2W"));

    [Fact]
    public void Time_components_may_exceed_their_usual_range() =>
        Assert.Equal(TimeSpan.FromMinutes(90), IsoDuration.Parse("PT90M").Time);

    [Fact]
    public void Seconds_may_have_a_fraction() =>
        Assert.Equal(TimeSpan.FromTicks(15_000_001), IsoDuration.Parse("PT1.5000001S").Time);

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    [InlineData("1D")]
    [InlineData("P1")]
    [InlineData("P1H")]
    [InlineData("PT1D")]
    [InlineData("P1D1Y")]
    [InlineData("P1W1D")]
    [InlineData("P1WT1H")]
    [InlineData("-P1D")]
    [InlineData("P-1D")]
    [InlineData("P1.5D")]
    [InlineData("PT1.5H")]
    [InlineData("PT1,5S")]
    [InlineData("PT.5S")]
    [InlineData("PT1.00000001S")]
    [InlineData("p1d")]
    [InlineData(" P1D")]
    [InlineData("P1D\n")]
    [InlineData("P١D")]
    [InlineData("P2147483648D")]
    [InlineData("P306783379W")]
    [InlineData("PT99999999999H")]
    [InlineData("PT99999999999999999999999999999S")]
    [InlineData("PT922337203685S1")]
    public void Rejects_invalid_text(string text) => Assert.Throws<FormatException>(() => IsoDuration.Parse(text));

    [Theory]
    [InlineData("PT5M", "2026-01-01T00:05:00Z")]
    [InlineData("P1D", "2026-01-02T00:00:00Z")]
    [InlineData("P1M", "2026-02-01T00:00:00Z")]
    [InlineData("P2W", "2026-01-15T00:00:00Z")]
    public void Duration_adds_calendar_aware(string d, string expected) =>
        Assert.Equal(Date(expected), IsoDuration.Parse(d).AddTo(Date("2026-01-01T00:00:00Z")));

    [Theory]
    // Years and months move together, so the end of month is clamped only once.
    [InlineData("2024-02-29T00:00:00Z", "P1Y1M", "2025-03-29T00:00:00Z")]
    // Months before days: 30 January + 1 month is 28 February, then one more day.
    [InlineData("2026-01-30T00:00:00Z", "P1M1D", "2026-03-01T00:00:00Z")]
    // Months before time, for the same reason.
    [InlineData("2026-01-30T23:00:00Z", "P1MT2H", "2026-03-01T01:00:00Z")]
    public void Calendar_parts_are_added_before_smaller_ones(string start, string duration, string expected) =>
        Assert.Equal(Date(expected), IsoDuration.Parse(duration).AddTo(Date(start)));

    [Theory]
    [InlineData("P10000Y")]
    [InlineData("P2147483647Y")]
    [InlineData("P3000000D")]
    public void Adding_past_the_calendar_range_throws(string duration) => Assert.Throws<ArgumentOutOfRangeException>(
        () => IsoDuration.Parse(duration).AddTo(Date("2026-01-01T00:00:00Z")));
}
