using System.Globalization;
using System.Text.RegularExpressions;

namespace Engine.Core.Timers;

/// <summary>
/// A non-negative ISO 8601 duration. The calendar parts are kept apart from <see cref="Time"/>
/// because the length of a year or a month depends on the date it is added to.
/// </summary>
public readonly partial record struct IsoDuration(int Years, int Months, int Days, TimeSpan Time)
{
    private const int DaysPerWeek = 7;

    /// <summary>
    /// Parses <c>PnYnMnDTnHnMnS</c> or <c>PnW</c>. Every part is optional but at least one is needed,
    /// and only the seconds may have a fraction (up to seven digits).
    /// </summary>
    /// <exception cref="FormatException">The text is not such a duration, or a part is too large.</exception>
    public static IsoDuration Parse(string s)
    {
        ArgumentNullException.ThrowIfNull(s);

        // The pattern has only optional parts, so a designator with nothing after it needs its own check.
        var match = Shape().Match(s);
        if (!match.Success || s[^1] is 'P' or 'T')
        {
            throw new FormatException("The text is not an ISO 8601 duration.");
        }

        try
        {
            var weeks = ParseCount(match.Groups["weeks"]);
            var ticks = (ParseNumber(match.Groups["hours"]) * TimeSpan.TicksPerHour)
                + (ParseNumber(match.Groups["minutes"]) * TimeSpan.TicksPerMinute)
                + (ParseNumber(match.Groups["seconds"]) * TimeSpan.TicksPerSecond);

            return new IsoDuration(
                ParseCount(match.Groups["years"]),
                ParseCount(match.Groups["months"]),
                checked((weeks * DaysPerWeek) + ParseCount(match.Groups["days"])),
                TimeSpan.FromTicks(decimal.ToInt64(ticks)));
        }
        catch (OverflowException exception)
        {
            throw new FormatException("A part of the ISO 8601 duration is too large.", exception);
        }
    }

    /// <summary>
    /// Adds years and months (as one number of months, so a month end is clamped only once),
    /// then days, then the time.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The result is outside the calendar.</exception>
    public DateTimeOffset AddTo(DateTimeOffset start)
    {
        // Saturating keeps a huge count out of range, so AddMonths rejects it instead of it wrapping around.
        var months = int.CreateSaturating((Years * 12L) + Months);
        return start.AddMonths(months).AddDays(Days).Add(Time);
    }

    private static int ParseCount(Group group) => decimal.ToInt32(ParseNumber(group));

    // A part that is absent counts as zero. The pattern allows only ASCII digits and a decimal point.
    private static decimal ParseNumber(Group group) =>
        group.Success
            ? decimal.Parse(group.ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
            : 0;

    [GeneratedRegex(
        @"^P(?:(?<weeks>[0-9]+)W|(?:(?<years>[0-9]+)Y)?(?:(?<months>[0-9]+)M)?(?:(?<days>[0-9]+)D)?"
        + @"(?:T(?:(?<hours>[0-9]+)H)?(?:(?<minutes>[0-9]+)M)?(?:(?<seconds>[0-9]+(?:\.[0-9]{1,7})?)S)?)?)\z",
        RegexOptions.ExplicitCapture)]
    private static partial Regex Shape();
}
