using System.Globalization;
using Engine.Core.Timers;

namespace Engine.Core.Tests.Timers;

public class IsoDateTimeTests
{
    [Theory]
    [InlineData("2026-03-04", "2026-03-04T00:00:00+00:00")]
    [InlineData("2026-03-04T05:06", "2026-03-04T05:06:00+00:00")]
    [InlineData("2026-03-04T05:06:07", "2026-03-04T05:06:07+00:00")]
    [InlineData("2026-03-04T05:06Z", "2026-03-04T05:06:00+00:00")]
    [InlineData("2026-03-04T05:06:07Z", "2026-03-04T05:06:07+00:00")]
    [InlineData("2026-03-04T05:06:07.1234567Z", "2026-03-04T05:06:07.1234567+00:00")]
    [InlineData("2026-03-04T05:06:07.5+03:00", "2026-03-04T05:06:07.5000000+03:00")]
    [InlineData("2026-03-04T05:06:07-05:30", "2026-03-04T05:06:07-05:30")]
    public void Parses_iso_8601_and_assumes_utc_without_offset(string input, string expected)
    {
        Assert.True(IsoDateTime.TryParse(input, out var result));

        var expectedDate = DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture);
        Assert.Equal(expectedDate, result);
        Assert.Equal(expectedDate.Offset, result.Offset);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nope")]
    [InlineData("")]
    [InlineData("01/02/2026")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-30")]
    [InlineData("2026-1-1")]
    [InlineData("2026-01-01 10:00:00")]
    [InlineData("2026-01-01T10")]
    [InlineData(" 2026-01-01")]
    [InlineData("2026-01-01 ")]
    [InlineData("2026-01-01\n")]
    [InlineData("12:00:00")]
    [InlineData("Thu, 01 Jan 2026 00:00:00 GMT")]
    [InlineData("2026-01-01Z")]
    [InlineData("2026-01-01T10:00 Z")]
    [InlineData("2026-01-01T10:00 +03:00")]
    [InlineData("2026-01-01T10:00:00GMT")]
    [InlineData("2026-01-01T10:00z")]
    [InlineData("2026-01-01t10:00")]
    [InlineData("2026-01-01T10:00+3")]
    [InlineData("2026-01-01T10:00+3:00")]
    [InlineData("2026-01-01T10:00+25:00")]
    [InlineData("2026-01-01T10:00:00.Z")]
    [InlineData("2026-01-01T10:00:00.12345678Z")]
    [InlineData("0001-01-01T00:00:00+01:00")]
    public void Rejects_non_iso_8601_text(string? input) => Assert.False(IsoDateTime.TryParse(input, out _));
}
