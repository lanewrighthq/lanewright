using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Core.Expressions;
using Engine.Core.Timers;
using Engine.Expressions;

namespace Engine.Core.Tests.Timers;

public class TimerSpecTests
{
    private static readonly ExpressionCompiler C = new();

    private static EvaluationContext Ctx(JsonObject? vars = null) =>
        new(vars ?? [], new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static DateTimeOffset Date(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static TimerOccurrence Resolve(TimerKind kind, string raw, JsonObject? vars = null) =>
        TimerSpec.Create(kind, raw, C).ResolveFirst(Ctx(vars))
        ?? throw new InvalidOperationException("The timer has no occurrence left.");

    [Fact]
    public void Create_exposes_kind_and_template()
    {
        var spec = TimerSpec.Create(TimerKind.Date, "${due}", C);

        Assert.Equal(TimerKind.Date, spec.Kind);
        Assert.True(spec.Value.IsExpression);
    }

    [Fact]
    public void Duration_fires_once_after_now() => Assert.Equal(
        new TimerOccurrence(Date("2026-01-01T00:05:00Z"), 0),
        Resolve(TimerKind.Duration, "PT5M"));

    [Fact]
    public void Date_fires_once_at_that_date() => Assert.Equal(
        new TimerOccurrence(Date("2026-03-04T05:06:00Z"), 0),
        Resolve(TimerKind.Date, "2026-03-04T05:06:00Z"));

    [Fact]
    public void Cycle_with_count()
    {
        var o = Resolve(TimerKind.Cycle, "R3/PT1H");

        Assert.Equal(Date("2026-01-01T01:00:00Z"), o.DueAt);
        Assert.Equal(2, o.RemainingRepetitions);
        Assert.Equal(IsoDuration.Parse("PT1H"), o.Cycle!.Value.Interval);
    }

    [Fact]
    public void Cycle_infinite() => Assert.Null(Resolve(TimerKind.Cycle, "R/PT1H").RemainingRepetitions);

    [Fact]
    public void Cycle_with_start_counts_from_the_start() => Assert.Equal(
        new TimerOccurrence(Date("2026-02-01T01:00:00Z"), 2)
        {
            Cycle = new TimerCycle(Date("2026-02-01T00:00:00Z"), IsoDuration.Parse("PT1H"), 3),
        },
        Resolve(TimerKind.Cycle, "R3/2026-02-01T00:00:00Z/PT1H"));

    [Fact]
    public void Cycle_without_start_starts_now()
    {
        var o = Resolve(TimerKind.Cycle, "R/PT1M");

        Assert.Equal(new TimerCycle(Ctx().Now, IsoDuration.Parse("PT1M"), null), o.Cycle);
        Assert.Equal(Ctx().Now.AddMinutes(1), o.DueAt);
    }

    [Theory]
    [InlineData("R/2020-01-01T00:00:00Z/PT1S", "2026-01-01T00:00:01Z")]
    [InlineData("R/2025-12-31T23:59:59.5Z/PT1S", "2026-01-01T00:00:00.5Z")]
    [InlineData("R/2025-11-30T09:00:00Z/P1D", "2026-01-01T09:00:00Z")]
    public void Cycle_with_a_past_start_fires_first_on_the_grid_after_now(string raw, string expected)
    {
        Assert.Equal(Date(expected), Resolve(TimerKind.Cycle, raw).DueAt);
        Assert.Equal(Date(expected), Resolve(TimerKind.Cycle, "${v}", new() { ["v"] = raw }).DueAt);
    }

    [Fact]
    public void Cycle_whose_occurrences_have_all_passed_has_none() =>
        Assert.Null(TimerSpec.Create(TimerKind.Cycle, "R3/2020-01-01T00:00:00Z/P1D", C).ResolveFirst(Ctx()));

    [Fact]
    public void One_off_timers_have_no_cycle()
    {
        Assert.Null(Resolve(TimerKind.Duration, "PT5M").Cycle);
        Assert.Null(Resolve(TimerKind.Date, "2020-01-01").Cycle);
    }

    [Fact]
    public void Single_repetition_leaves_none_remaining() =>
        Assert.Equal(0, Resolve(TimerKind.Cycle, "R1/PT1H").RemainingRepetitions);

    [Theory]
    [InlineData(TimerKind.Duration, "PT10M", "2026-01-01T00:10:00Z")]
    [InlineData(TimerKind.Date, "2026-05-06", "2026-05-06T00:00:00Z")]
    [InlineData(TimerKind.Cycle, "R2/PT20M", "2026-01-01T00:20:00Z")]
    public void Value_from_variable(TimerKind kind, string value, string expected) => Assert.Equal(
        Date(expected),
        Resolve(kind, "${wait}", new() { ["wait"] = value }).DueAt);

    [Fact]
    public void Date_expression_may_return_a_date_value() => Assert.Equal(
        Date("2026-05-06T00:00:00Z"),
        Resolve(TimerKind.Date, "${date(due)}", new() { ["due"] = "2026-05-06" }).DueAt);

    [Theory]
    [InlineData(TimerKind.Duration, "5 minutes")]
    [InlineData(TimerKind.Duration, "PT")]
    [InlineData(TimerKind.Duration, "0 0 * * *")]
    [InlineData(TimerKind.Duration, "")]
    [InlineData(TimerKind.Duration, "R3/PT1H")]
    [InlineData(TimerKind.Date, "tomorrow")]
    [InlineData(TimerKind.Date, "PT5M")]
    [InlineData(TimerKind.Cycle, "0 0 * * *")]
    [InlineData(TimerKind.Cycle, "0 0/5 * * * ?")]
    [InlineData(TimerKind.Cycle, "PT1H")]
    [InlineData(TimerKind.Cycle, "R3")]
    [InlineData(TimerKind.Cycle, "R3/")]
    [InlineData(TimerKind.Cycle, "r3/PT1H")]
    [InlineData(TimerKind.Cycle, "3/PT1H")]
    [InlineData(TimerKind.Cycle, "R0/PT1H")]
    [InlineData(TimerKind.Cycle, "R-1/PT1H")]
    [InlineData(TimerKind.Cycle, "R+3/PT1H")]
    [InlineData(TimerKind.Cycle, "R 3/PT1H")]
    [InlineData(TimerKind.Cycle, "R2147483648/PT1H")]
    [InlineData(TimerKind.Cycle, "R3/tomorrow/PT1H")]
    [InlineData(TimerKind.Cycle, "R3//PT1H")]
    [InlineData(TimerKind.Cycle, "R3/PT1H/2026-01-01T00:00:00Z")]
    [InlineData(TimerKind.Cycle, "R3/2026-01-01/PT1H/PT1H")]
    // A zero interval would fire again and again without time passing.
    [InlineData(TimerKind.Cycle, "R/PT0S")]
    [InlineData(TimerKind.Cycle, "R5/P0D")]
    public void Invalid_literal_rejected_at_create(TimerKind kind, string raw) =>
        Assert.Throws<FormatException>(() => TimerSpec.Create(kind, raw, C));

    [Theory]
    [InlineData(TimerKind.Duration, "soon")]
    [InlineData(TimerKind.Date, "soon")]
    [InlineData(TimerKind.Cycle, "R/PT0S")]
    public void Invalid_expression_value_is_an_evaluation_error(TimerKind kind, string value)
    {
        var error = Assert.Throws<ExpressionEvaluationException>(
            () => Resolve(kind, "${v}", new() { ["v"] = value }));

        Assert.IsType<FormatException>(error.InnerException);
    }

    [Theory]
    [InlineData(TimerKind.Duration, "${missing}")]
    [InlineData(TimerKind.Date, "${missing}")]
    [InlineData(TimerKind.Cycle, "${5}")]
    [InlineData(TimerKind.Duration, "${now()}")]
    public void Wrong_expression_type_is_an_evaluation_error(TimerKind kind, string raw) =>
        Assert.Throws<ExpressionEvaluationException>(() => Resolve(kind, raw));

    [Theory]
    [InlineData(TimerKind.Duration, "P10000Y")]
    [InlineData(TimerKind.Cycle, "R/P10000Y")]
    [InlineData(TimerKind.Duration, "${'P10000Y'}")]
    public void Due_date_outside_the_calendar_is_an_evaluation_error(TimerKind kind, string raw) =>
        Assert.Throws<ExpressionEvaluationException>(() => Resolve(kind, raw));

    [Fact]
    public void Minimum_cycle_interval_is_one_second() =>
        Assert.Equal(TimeSpan.FromSeconds(1), TimerSpec.MinimumCycleInterval);

    [Theory]
    [InlineData("R/PT1S")]
    [InlineData("R/P1D")]
    [InlineData("R/P1W")]
    [InlineData("R/P1M")]
    [InlineData("R/P1Y")]
    [InlineData("R/P1DT0.5S")]
    public void Cycle_interval_of_at_least_the_minimum_is_accepted(string raw)
    {
        Assert.NotNull(Resolve(TimerKind.Cycle, raw).Cycle);
        Assert.NotNull(Resolve(TimerKind.Cycle, "${v}", new() { ["v"] = raw }).Cycle);
    }

    [Theory]
    [InlineData("R/PT0.999S")]
    [InlineData("R/PT0.9999999S")]
    [InlineData("R/PT0.0000001S")]
    [InlineData("R3/2026-02-01T00:00:00Z/PT0.5S")]
    public void Cycle_interval_below_the_minimum_is_rejected(string raw)
    {
        Assert.Throws<FormatException>(() => TimerSpec.Create(TimerKind.Cycle, raw, C));

        var error = Assert.Throws<ExpressionEvaluationException>(
            () => Resolve(TimerKind.Cycle, "${v}", new() { ["v"] = raw }));
        Assert.IsType<FormatException>(error.InnerException);
    }

    [Fact]
    public void Minimum_interval_does_not_limit_a_one_off_duration() => Assert.Equal(
        Date("2026-01-01T00:00:00.5Z"),
        Resolve(TimerKind.Duration, "PT0.5S").DueAt);

    [Theory]
    [InlineData(TimerKind.Duration, "PT2H", "9999-12-31T23:00:00+00:00")]
    [InlineData(TimerKind.Cycle, "R/PT2H", "9999-12-31T23:00:00+00:00")]
    // UTC passes the maximum while the local time is still inside it.
    [InlineData(TimerKind.Duration, "PT2H", "9999-12-31T18:00:00-05:00")]
    // The local time passes the maximum while UTC is still inside it.
    [InlineData(TimerKind.Duration, "PT2H", "9999-12-31T23:00:00+05:00")]
    [InlineData(TimerKind.Cycle, "R/P1D", "9999-12-31T12:00:00+14:00")]
    public void Now_near_the_maximum_date_is_an_evaluation_error(TimerKind kind, string raw, string now)
    {
        var spec = TimerSpec.Create(kind, raw, C);

        Assert.Throws<ExpressionEvaluationException>(() => spec.ResolveFirst(new([], Date(now))));
    }

    [Theory]
    [InlineData("R/9999-12-31T23:00:00Z/PT2H")]
    [InlineData("R/9999-12-31T18:00:00-05:00/PT2H")]
    [InlineData("R/9999-12-31T23:00:00+05:00/PT2H")]
    [InlineData("R3/9999-12-31/P1D")]
    public void Cycle_start_near_the_maximum_date_is_an_evaluation_error(string raw)
    {
        // The start itself is valid, so only the first due date fails.
        var spec = TimerSpec.Create(TimerKind.Cycle, raw, C);

        Assert.Throws<ExpressionEvaluationException>(() => spec.ResolveFirst(Ctx()));
        Assert.Throws<ExpressionEvaluationException>(
            () => Resolve(TimerKind.Cycle, "${v}", new() { ["v"] = raw }));
    }

    [Theory]
    // The local time is in the year 9999 but UTC is already past the maximum.
    [InlineData(TimerKind.Date, "9999-12-31T23:00:00-05:00")]
    [InlineData(TimerKind.Cycle, "R/9999-12-31T23:00:00-05:00/PT2H")]
    public void Start_past_the_maximum_in_utc_is_rejected(TimerKind kind, string raw)
    {
        Assert.Throws<FormatException>(() => TimerSpec.Create(kind, raw, C));
        Assert.Throws<ExpressionEvaluationException>(() => Resolve(kind, "${v}", new() { ["v"] = raw }));
    }

    [Fact]
    public void Unknown_kind_is_rejected() => Assert.Throws<ArgumentOutOfRangeException>(
        () => TimerSpec.Create((TimerKind)42, "PT1H", C));
}
