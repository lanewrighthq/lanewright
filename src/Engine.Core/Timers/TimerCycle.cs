namespace Engine.Core.Timers;

/// <summary>
/// The occurrences of a repeating timer: a grid of times <c>Start + k·Interval</c> for <c>k = 1, 2, …</c>, up to
/// <see cref="Repetitions"/> of them. This is the one misfire policy of the engine: every grid time counts
/// against the repetitions whether it fired or was missed, and a timer is always scheduled on the first grid
/// time strictly after now, so a cycle that fell behind (a past start, an outage) fires once and then keeps to
/// its grid.
/// </summary>
/// <param name="Start">The time the grid counts from: the start in the cycle, or the time the timer was created.</param>
/// <param name="Interval">The time between occurrences.</param>
/// <param name="Repetitions">How many occurrences there are in all; <c>null</c> for no end.</param>
public readonly record struct TimerCycle(DateTimeOffset Start, IsoDuration Interval, int? Repetitions)
{
    /// <summary>
    /// How many grid steps a calendar interval (one with years or months, whose length varies) may take from
    /// an estimate to the occurrence. More means the occurrence cannot be computed.
    /// </summary>
    public const int MaxCalendarSteps = 1000;

    // The average length of a month in the Gregorian calendar, for the first estimate of a calendar grid step.
    private static readonly long AverageMonthTicks = TimeSpan.FromDays(365.2425 / 12).Ticks;

    /// <summary>
    /// Finds the first occurrence strictly after <paramref name="after"/>. Each grid time is computed from
    /// <see cref="Start"/> by multiplying the interval, never by adding it up, so month ends do not drift.
    /// </summary>
    /// <param name="occurrence">
    /// The occurrence, with the repetitions left after it; <c>null</c> if every occurrence is at or before
    /// <paramref name="after"/>.
    /// </param>
    /// <returns>
    /// <c>false</c> if the occurrence cannot be computed: it lies past the end of the calendar, or a calendar
    /// interval needs more than <see cref="MaxCalendarSteps"/> steps.
    /// </returns>
    public bool TryFirstAfter(DateTimeOffset after, out TimerOccurrence? occurrence)
    {
        occurrence = null;
        long index;
        DateTimeOffset dueAt;
        if (Interval is { Years: 0, Months: 0 })
        {
            if (!TryPureTimeIndex(after, out index))
            {
                return false;
            }

            if (Repetitions is { } total && index > total)
            {
                return true;
            }

            if (!TryAt(index, out dueAt))
            {
                return false;
            }
        }
        else if (!TryCalendarIndex(after, out index, out dueAt))
        {
            return false;
        }
        else if (Repetitions is { } total && index > total)
        {
            return true;
        }

        occurrence = new TimerOccurrence(dueAt, Repetitions is { } count ? (int)(count - index) : null)
        {
            Cycle = this,
        };
        return true;
    }

    // Days are exact multiples of 24 hours on a DateTimeOffset, so without months the grid is linear.
    private bool TryPureTimeIndex(DateTimeOffset after, out long index)
    {
        index = 1;
        if (after < Start)
        {
            return true;
        }

        try
        {
            var step = checked((Interval.Days * TimeSpan.TicksPerDay) + Interval.Time.Ticks);
            index = checked(((after - Start).Ticks / step) + 1);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    // Estimates the index from the average step length, then steps to the exact grid time. The grid only
    // grows with the index, so the first time after `after` is found by moving down while the time before it
    // is still after, and up while the time itself is not.
    private bool TryCalendarIndex(DateTimeOffset after, out long index, out DateTimeOffset dueAt)
    {
        index = 1;
        if (after > Start)
        {
            var averageStep = ((((Interval.Years * 12L) + Interval.Months) * AverageMonthTicks)
                + (Interval.Days * TimeSpan.TicksPerDay) + Interval.Time.Ticks);
            index = Math.Max(1, (after - Start).Ticks / averageStep);
        }

        for (var steps = 0; steps <= MaxCalendarSteps; steps++)
        {
            if (!TryAt(index, out dueAt))
            {
                return false;
            }

            if (dueAt <= after)
            {
                // Past the last repetition nothing is left; no need to find the grid time.
                if (Repetitions is { } total && index >= total)
                {
                    index = total + 1L;
                    return true;
                }

                index++;
            }
            else if (index > 1 && TryAt(index - 1, out var previous) && previous > after)
            {
                index--;
            }
            else
            {
                return true;
            }
        }

        dueAt = default;
        return false;
    }

    // Start + k·Interval, with every part multiplied, in the order IsoDuration.AddTo adds them.
    private bool TryAt(long index, out DateTimeOffset dueAt)
    {
        dueAt = default;
        try
        {
            var months = checked(((Interval.Years * 12L) + Interval.Months) * index);
            var days = checked(Interval.Days * index);
            var ticks = checked(Interval.Time.Ticks * index);
            if (months > int.MaxValue || days > int.MaxValue)
            {
                return false;
            }

            dueAt = Start.AddMonths((int)months).AddDays(days).AddTicks(ticks);
            return true;
        }
        catch (Exception exception) when (exception is OverflowException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
