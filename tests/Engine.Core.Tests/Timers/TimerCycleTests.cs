using System.Globalization;
using Engine.Core.Timers;

namespace Engine.Core.Tests.Timers;

public class TimerCycleTests
{
    private static DateTimeOffset Date(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static TimerCycle Cycle(string start, string interval, int? repetitions = null) =>
        new(Date(start), IsoDuration.Parse(interval), repetitions);

    private static TimerOccurrence? FirstAfter(TimerCycle cycle, string after)
    {
        Assert.True(cycle.TryFirstAfter(Date(after), out var occurrence));
        return occurrence;
    }

    [Fact]
    public void Before_the_start_the_first_occurrence_is_one_interval_after_it()
    {
        var cycle = Cycle("2026-02-01T00:00:00Z", "PT1H", 3);

        Assert.Equal(
            new TimerOccurrence(Date("2026-02-01T01:00:00Z"), 2) { Cycle = cycle },
            FirstAfter(cycle, "2026-01-01T00:00:00Z"));
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", "2026-01-01T00:00:01Z")] // on the grid: strictly after
    [InlineData("2026-01-01T00:00:00.5Z", "2026-01-01T00:00:01Z")]
    [InlineData("2019-12-31T23:59:59Z", "2020-01-01T00:00:01Z")]
    public void The_first_occurrence_is_the_first_grid_time_strictly_after(string after, string expected)
    {
        var occurrence = FirstAfter(Cycle("2020-01-01T00:00:00Z", "PT1S"), after);

        Assert.Equal(Date(expected), occurrence!.Value.DueAt);
        Assert.Null(occurrence.Value.RemainingRepetitions);
    }

    [Fact]
    public void Missed_occurrences_count_against_the_repetitions()
    {
        var cycle = Cycle("2026-01-01T00:00:00Z", "PT1H", 5);

        // 01:00 and 02:00 have passed: 03:00 is the third of five.
        Assert.Equal(
            (Date("2026-01-01T03:00:00Z"), (int?)2),
            FirstAfter(cycle, "2026-01-01T02:30:00Z") is { } o ? (o.DueAt, o.RemainingRepetitions) : default);
        Assert.Equal(0, FirstAfter(cycle, "2026-01-01T04:59:59Z")!.Value.RemainingRepetitions);
    }

    [Theory]
    [InlineData("2020-01-05T00:00:00Z")] // after all three
    [InlineData("2020-01-04T00:00:00Z")] // on the last one
    public void A_cycle_whose_occurrences_have_all_passed_has_none_left(string after) =>
        Assert.Null(FirstAfter(Cycle("2020-01-01T00:00:00Z", "P1D", 3), after));

    [Fact]
    public void Monthly_occurrences_land_on_month_ends_without_drift()
    {
        var cycle = Cycle("2020-01-31T00:00:00Z", "P1M");
        var dueDates = new List<DateTimeOffset>();
        var after = Date("2026-01-01T00:00:00Z");

        for (var i = 0; i < 4; i++)
        {
            Assert.True(cycle.TryFirstAfter(after, out var occurrence));
            after = occurrence!.Value.DueAt;
            dueDates.Add(after);
        }

        Assert.Equal(
            [Date("2026-01-31T00:00:00Z"), Date("2026-02-28T00:00:00Z"), Date("2026-03-31T00:00:00Z"), Date("2026-04-30T00:00:00Z")],
            dueDates);
    }

    [Theory]
    [InlineData("1900-01-31T00:00:00Z", "P1M", "2026-06-15T00:00:00Z", "2026-06-30T00:00:00Z")]
    [InlineData("2000-02-29T12:00:00Z", "P1Y", "2026-01-01T00:00:00Z", "2026-02-28T12:00:00Z")]
    [InlineData("2028-02-29T12:00:00Z", "P1Y", "2027-03-01T00:00:00Z", "2029-02-28T12:00:00Z")]
    // k = 2: two months from Jan 31 is Mar 31, then two days and two hours.
    [InlineData("2020-01-31T00:00:00Z", "P1M1DT1H", "2020-03-15T00:00:00Z", "2020-04-02T02:00:00Z")]
    public void Calendar_cycles_far_from_their_start_are_found_on_the_grid(
        string start, string interval, string after, string expected) =>
        Assert.Equal(Date(expected), FirstAfter(Cycle(start, interval), after)!.Value.DueAt);

    [Fact]
    public void A_long_pure_time_cycle_is_computed_without_stepping()
    {
        var occurrence = FirstAfter(Cycle("0001-01-01T00:00:00Z", "PT1S"), "9999-12-31T23:59:58Z");

        Assert.Equal(Date("9999-12-31T23:59:59Z"), occurrence!.Value.DueAt);
    }

    [Theory]
    [InlineData("9999-12-31T23:00:00Z", "PT2H")]
    [InlineData("9999-12-31T00:00:00Z", "P1M")]
    [InlineData("9999-12-31T00:00:00Z", "P1D")]
    public void An_occurrence_past_the_calendar_cannot_be_computed(string after, string interval)
    {
        Assert.False(Cycle("2026-01-01T00:00:00Z", interval).TryFirstAfter(Date(after), out var occurrence));
        Assert.Null(occurrence);
    }

    [Fact]
    public void Exhausted_repetitions_win_over_the_calendar_end() =>
        Assert.Null(FirstAfter(Cycle("2026-01-01T00:00:00Z", "PT1H", 2), "9999-12-31T23:59:59Z"));
}
