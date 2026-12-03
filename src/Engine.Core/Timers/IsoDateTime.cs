using System.Globalization;
using System.Text.RegularExpressions;

namespace Engine.Core.Timers;

/// <summary>The one strict ISO 8601 date-time parser of the engine.</summary>
public static partial class IsoDateTime
{
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-dd'T'HH:mmK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    /// <summary>
    /// Accepts <c>yyyy-MM-dd</c> and <c>yyyy-MM-ddTHH:mm[:ss[.fffffff]]</c> with an optional
    /// <c>Z</c> or <c>±HH:mm</c>. Text without an offset is UTC.
    /// </summary>
    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        // A date without an offset is UTC, so the result never depends on the host time zone.
        if (text is not null && Shape().IsMatch(text))
        {
            return DateTimeOffset.TryParseExact(
                text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value);
        }

        value = default;
        return false;
    }

    // TryParseExact checks the calendar but accepts malformed text such as "+3:00" or "00.Z".
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}(T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]{1,7})?)?(Z|[+-][0-9]{2}:[0-9]{2})?)?\z")]
    private static partial Regex Shape();
}
