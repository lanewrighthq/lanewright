using System.Globalization;
using Engine.Core.Expressions;

namespace Engine.Core.Timers;

public enum TimerKind
{
    Duration,
    Date,
    Cycle,
}

/// <summary>A firing of a timer.</summary>
/// <param name="DueAt">When the timer fires.</param>
/// <param name="RemainingRepetitions">
/// How many firings of a cycle follow this one (0 for a one-off timer); <c>null</c> for a cycle that never ends.
/// </param>
public readonly record struct TimerOccurrence(DateTimeOffset DueAt, int? RemainingRepetitions)
{
    /// <summary>The cycle this is a firing of, which gives the next ones; <c>null</c> for a one-off timer.</summary>
    public TimerCycle? Cycle { get; init; }
}

/// <summary>An immutable timer definition: an ISO 8601 duration, date or repeating interval.</summary>
public sealed class TimerSpec
{
    /// <summary>
    /// The shortest interval a cycle may have. A shorter one would keep the engine busy firing, and
    /// sub-microsecond steps are lost when a due date is stored.
    /// </summary>
    public static readonly TimeSpan MinimumCycleInterval = TimeSpan.FromSeconds(1);

    // Set only for a literal value, which is parsed once; an expression is parsed on every resolve.
    private readonly Schedule? _literal;

    private TimerSpec(TimerKind kind, ValueTemplate value, Schedule? literal)
    {
        Kind = kind;
        Value = value;
        _literal = literal;
    }

    public TimerKind Kind { get; }

    public ValueTemplate Value { get; }

    /// <summary>
    /// A cycle is written <c>R[n]/duration</c> or <c>R[n]/start/duration</c>, where <c>n</c> is the total
    /// number of firings (at least one; endless if omitted) and the duration is at least <see cref="MinimumCycleInterval"/>.
    /// </summary>
    /// <exception cref="FormatException">The literal value does not fit the kind.</exception>
    /// <exception cref="ExpressionSyntaxException">The value is a malformed expression.</exception>
    public static TimerSpec Create(TimerKind kind, string raw, IExpressionCompiler compiler)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown timer kind.");
        }

        var value = ValueTemplate.Parse(raw, compiler);
        return new TimerSpec(kind, value, value.IsExpression ? null : ParseSchedule(kind, raw));
    }

    /// <summary>
    /// A duration is counted from now and a date is used as it is. A cycle fires on its grid
    /// (<see cref="TimerCycle"/>), counted from its start or, if it has none, from now: first on the first grid
    /// time strictly after now.
    /// </summary>
    /// <returns><c>null</c> for a cycle whose occurrences have all passed.</returns>
    /// <exception cref="ExpressionEvaluationException">
    /// The expression fails or yields an unusable value, or the due date is outside the calendar.
    /// </exception>
    public TimerOccurrence? ResolveFirst(EvaluationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var schedule = _literal ?? EvaluateSchedule(ctx);
        var start = schedule.Start ?? ctx.Now;

        if (schedule.Duration is not { } duration)
        {
            return new TimerOccurrence(start, 0);
        }

        if (Kind == TimerKind.Cycle)
        {
            return new TimerCycle(start, duration, schedule.Repetitions).TryFirstAfter(ctx.Now, out var occurrence)
                ? occurrence
                : throw OutsideTheCalendar(null);
        }

        try
        {
            return new TimerOccurrence(duration.AddTo(start), 0);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw OutsideTheCalendar(exception);
        }
    }

    private static ExpressionEvaluationException OutsideTheCalendar(Exception? cause) =>
        new("The timer's due date is outside the calendar.", cause);

    private Schedule EvaluateSchedule(EvaluationContext ctx)
    {
        var result = Value.Evaluate(ctx);

        // date() and now() already produce a date.
        if (Kind == TimerKind.Date && result is DateTimeOffset date)
        {
            return new Schedule(Start: date);
        }

        if (result is not string text)
        {
            throw new ExpressionEvaluationException($"The expression of a {Kind} timer must produce ISO 8601 text.");
        }

        try
        {
            return ParseSchedule(Kind, text);
        }
        catch (FormatException exception)
        {
            throw new ExpressionEvaluationException(exception.Message, exception);
        }
    }

    private static Schedule ParseSchedule(TimerKind kind, string text) => kind switch
    {
        TimerKind.Duration => new Schedule(Duration: IsoDuration.Parse(text)),
        TimerKind.Date => new Schedule(Start: ParseDate(text)),
        _ => ParseCycle(text),
    };

    private static DateTimeOffset ParseDate(string text) =>
        IsoDateTime.TryParse(text, out var date)
            ? date
            : throw new FormatException("The text is not an ISO 8601 date.");

    private static Schedule ParseCycle(string text)
    {
        var parts = text.Split('/');
        if (parts.Length is not (2 or 3) || !parts[0].StartsWith('R'))
        {
            throw new FormatException("A timer cycle is written R[n]/duration or R[n]/start/duration.");
        }

        var repetitions = ParseRepetitions(parts[0].AsSpan(1));
        DateTimeOffset? start = parts.Length == 3 ? ParseDate(parts[1]) : null;
        var interval = IsoDuration.Parse(parts[^1]);

        // A year, a month or a day is never shorter than the minimum, so only a pure time can be too short.
        var isTooShort = interval is { Years: 0, Months: 0, Days: 0 } && interval.Time < MinimumCycleInterval;
        return isTooShort
            ? throw new FormatException(
                $"The interval of a timer cycle must be at least {MinimumCycleInterval.TotalSeconds:0} second.")
            : new Schedule(start, interval, repetitions);
    }

    private static int? ParseRepetitions(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return null;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
            ? count
            : throw new FormatException("The repetition count of a timer cycle must be a positive integer.");
    }

    /// <summary>A parsed value: a date has only a start; a duration and a cycle have a duration.</summary>
    private readonly record struct Schedule(
        DateTimeOffset? Start = null, IsoDuration? Duration = null, int? Repetitions = null);
}
