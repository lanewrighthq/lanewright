using Engine.Core.Expressions;
using Engine.Core.Model;
using Engine.Core.Timers;

namespace Engine.Core.Execution.Behaviors;

/// <summary>
/// The boundary timers of activities. An activity resolves them on entry before it starts anything, schedules
/// them once it has started, and the timers fire through <see cref="Fire"/>. Leaving the activity
/// (<see cref="RunContext.LeaveVia(Token, IReadOnlyList{SequenceFlow})"/>) and cancelling its token
/// (<see cref="RunContext.CancelToken"/>) cancel them.
/// </summary>
internal static class BoundaryTimerSupport
{
    /// <summary>
    /// Resolves the first occurrence of every boundary timer on the token's activity, in document order. Once
    /// they were scheduled for this activity instance (<see cref="Token.BoundariesScheduled"/>), entering it
    /// again after an incident needs none, even if some have fired since.
    /// </summary>
    /// <returns>
    /// The occurrences to <see cref="Schedule"/>; <c>null</c> if a timer could not be resolved, and the token now
    /// has a <see cref="IncidentCodes.TimerError"/> incident.
    /// </returns>
    public static TimerOccurrence?[]? Resolve(RunContext ctx, Token token)
    {
        var boundaries = ctx.Definition.BoundariesOf(token.ElementId);
        if (boundaries.Count == 0 || token.BoundariesScheduled)
        {
            return [];
        }

        var occurrences = new TimerOccurrence?[boundaries.Count];
        for (var i = 0; i < boundaries.Count; i++)
        {
            if (!TryResolveTimer(ctx, token, boundaries[i].Id, boundaries[i].Timer, out occurrences[i]))
            {
                return null;
            }
        }

        return occurrences;
    }

    /// <summary>
    /// Schedules the resolved boundary timers of the token's activity, records them on the token and marks them
    /// scheduled for this activity instance. A cycle with no occurrence left gets no job.
    /// </summary>
    public static void Schedule(RunContext ctx, Token token, TimerOccurrence?[] occurrences)
    {
        if (occurrences.Length == 0)
        {
            return;
        }

        token.BoundariesScheduled = true;
        var boundaries = ctx.Definition.BoundariesOf(token.ElementId);
        for (var i = 0; i < occurrences.Length; i++)
        {
            if (occurrences[i] is { } occurrence)
            {
                token.Boundaries.Add(ScheduleJob(ctx, boundaries[i].Id, occurrence));
            }
        }
    }

    /// <summary>Resolves the first occurrence of a timer.</summary>
    /// <param name="ownerId">The element the timer belongs to, named in the incident.</param>
    /// <param name="occurrence">The occurrence; <c>null</c> for a cycle whose occurrences have all passed.</param>
    /// <returns>
    /// <c>false</c> if the timer could not be resolved, and the token now has a
    /// <see cref="IncidentCodes.TimerError"/> incident.
    /// </returns>
    public static bool TryResolveTimer(
        RunContext ctx, Token token, string ownerId, TimerSpec timer, out TimerOccurrence? occurrence)
    {
        try
        {
            occurrence = timer.ResolveFirst(ctx.Evaluation);
            return true;
        }
        catch (ExpressionEvaluationException exception)
        {
            ctx.RaiseIncident(
                token,
                IncidentCodes.TimerError,
                $"The timer of '{ownerId}' failed: {exception.Message}",
                IncidentResume.Enter);
            occurrence = null;
            return false;
        }
    }

    /// <summary>
    /// Fires the boundary timer with this job on the activity token. An interrupting timer cancels the activity
    /// (with its other timers); a non-interrupting one leaves it running and, for a cycle with firings left,
    /// schedules the next one from this one's due time. Either way a new token leaves the boundary event.
    /// </summary>
    public static void Fire(RunContext ctx, Token activity, Guid jobId)
    {
        var index = activity.Boundaries.FindIndex(boundary => boundary.JobId == jobId);
        var fired = activity.Boundaries[index];
        var boundary = (BoundaryTimerEvent)ctx.Definition.Nodes[fired.BoundaryId];

        // The fired job is consumed by the runtime, so it is taken off before anything cancels the others.
        activity.Boundaries.RemoveAt(index);
        if (boundary.CancelActivity)
        {
            ctx.CancelToken(activity);
        }
        else if (Next(fired, ctx.Now) is { } next)
        {
            activity.Boundaries.Insert(index, ScheduleJob(ctx, boundary.Id, next));
        }

        ctx.AddToken(boundary.Id, activity.ScopeInstanceId, null);
    }

    // The next occurrence of a cycle: the first grid time strictly after both the fired one and now, so the
    // occurrences missed while the job waited are coalesced into this firing (TimerCycle). Null when the
    // cycle has no firings left, or when the next one cannot be computed (past the end of the calendar):
    // then the cycle stops on purpose, without an incident, because nothing the activity token waits for
    // has failed and an incident on it would stop work that can go on.
    private static TimerOccurrence? Next(BoundaryTimerRef fired, DateTimeOffset now) =>
        fired.Cycle is { } cycle && cycle.TryFirstAfter(now > fired.DueAt ? now : fired.DueAt, out var next)
            ? next
            : null;

    private static BoundaryTimerRef ScheduleJob(RunContext ctx, string boundaryId, TimerOccurrence occurrence)
    {
        var jobId = ctx.NewId();
        ctx.Emit(new JobScheduled(jobId, JobKind.Timer, boundaryId, occurrence.DueAt, null, 0));
        return new BoundaryTimerRef(jobId, boundaryId, occurrence.RemainingRepetitions)
        {
            DueAt = occurrence.DueAt,
            Cycle = occurrence.Cycle,
        };
    }
}
