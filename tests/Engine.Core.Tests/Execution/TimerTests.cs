using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;
using Engine.Core.Timers;

namespace Engine.Core.Tests.Execution;

public class TimerTests
{
    private static readonly Guid UnknownJob = new("00000000-0000-0000-0000-00000000beef");

    private static string IntermediateBody(string duration) => $"""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="timer"/>
        <intermediateCatchEvent id="timer"><timerEventDefinition><timeDuration>{duration}</timeDuration></timerEventDefinition></intermediateCatchEvent>
        <sequenceFlow id="f2" sourceRef="timer" targetRef="e"/><endEvent id="e"/>
        """;

    // User task t with boundary b -> escalate (user task).
    private static string BoundaryOn(string activity, string timer, bool interrupting = true) => $"""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        {activity}
        <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        <boundaryEvent id="b" attachedToRef="t" cancelActivity="{(interrupting ? "true" : "false")}">
          <timerEventDefinition>{timer}</timerEventDefinition>
        </boundaryEvent>
        <sequenceFlow id="fb" sourceRef="b" targetRef="escalate"/>
        <userTask id="escalate"/><sequenceFlow id="f3" sourceRef="escalate" targetRef="e2"/><endEvent id="e2"/>
        """;

    private static readonly string BoundaryBody = BoundaryOn("""<userTask id="t"/>""", "<timeDuration>PT1H</timeDuration>");

    private static readonly string ServiceBoundaryBody =
        BoundaryOn("""<serviceTask id="t" ext:type="send-email"/>""", "<timeDuration>PT1H</timeDuration>");

    // t with a non-interrupting cycle b -> reminder (service task).
    private static string ReminderBody(string cycle) => $"""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        <userTask id="t"/><sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        <boundaryEvent id="b" attachedToRef="t" cancelActivity="false">
          <timerEventDefinition><timeCycle>{cycle}</timeCycle></timerEventDefinition>
        </boundaryEvent>
        <sequenceFlow id="fb" sourceRef="b" targetRef="reminder"/>
        <serviceTask id="reminder" ext:type="send-reminder"/>
        <sequenceFlow id="f3" sourceRef="reminder" targetRef="e2"/><endEvent id="e2"/>
        """;

    private static JobScheduled TimerJob(EngineHarness h, string elementId) =>
        Assert.Single(h.OpenJobs, j => j.ElementId == elementId && j.Kind == JobKind.Timer);

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    [Fact]
    public void Intermediate_timer_waits_then_continues()
    {
        var h = EngineHarness.FromProcessBody(IntermediateBody("PT5M"));
        h.Start();

        h.Advance(TimeSpan.FromMinutes(4));

        Assert.Equal<IEnumerable<string>>(["timer"], h.ActiveElementIds);

        h.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.OpenJobs);
    }

    [Fact]
    public void Intermediate_timer_schedules_a_timer_job_and_waits_for_it()
    {
        var h = EngineHarness.FromProcessBody(IntermediateBody("PT5M"));

        var r = h.Start();

        var job = Assert.Single(r.Effects.OfType<JobScheduled>());
        Assert.Equal((JobKind.Timer, "timer", EngineHarness.StartTime.AddMinutes(5), (string?)null),
                     (job.Kind, job.ElementId, job.DueAt, job.HandlerType));
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Timer, (Guid?)job.JobId), (token.Wait, token.WaitRefId));
        Assert.Equal((HistoryKind.ElementActivated, "timer"), History(r)[^1]);
    }

    [Fact]
    public void Firing_an_intermediate_timer_leaves_it()
    {
        var h = EngineHarness.FromProcessBody(IntermediateBody("PT5M"));
        h.Start();
        var jobId = TimerJob(h, "timer").JobId;

        var r = h.Execute(new FireTimer(jobId));

        Assert.Equal(
            [(HistoryKind.ElementCompleted, "timer"), (HistoryKind.ElementActivated, "e"),
             (HistoryKind.ElementCompleted, "e"), (HistoryKind.InstanceEnded, null)],
            History(r));
        Assert.DoesNotContain(r.Effects, e => e is JobScheduled or JobCancelled);
    }

    [Fact]
    public void Timer_from_variable()
    {
        var h = EngineHarness.FromProcessBody(IntermediateBody("${wait}"));

        h.Start(new JsonObject { ["wait"] = "PT10M" });

        Assert.Equal(EngineHarness.StartTime.AddMinutes(10), TimerJob(h, "timer").DueAt);
    }

    [Fact]
    public void Timer_error_raises_incident_and_retry_after_fix_schedules()
    {
        var h = EngineHarness.FromProcessBody(IntermediateBody("${wait}"));

        var r = h.Start(new JsonObject { ["wait"] = 5 });

        var incident = Assert.Single(h.OpenIncidents);
        Assert.Equal((IncidentCodes.TimerError, "timer"), (incident.Code, incident.ElementId));
        Assert.Equal(IncidentResume.Enter, Assert.Single(h.State.Incidents).ResumeAt);
        Assert.DoesNotContain(r.Effects, e => e is JobScheduled);

        h.SetVariables(new JsonObject { ["wait"] = "PT1M" });
        h.RetryIncident("timer");

        Assert.Equal(EngineHarness.StartTime.AddMinutes(1), TimerJob(h, "timer").DueAt);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Interrupting_boundary_cancels_task()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody);
        h.Start();
        var taskId = h.SingleOpenTask("t").TaskId;

        h.Advance(TimeSpan.FromHours(1));

        Assert.Equal<IEnumerable<string>>(["escalate"], h.ActiveElementIds);
        Assert.Contains(new UserTaskCancelled(taskId), h.AllEffects);
        Assert.Equal(
            [(HistoryKind.ElementCancelled, "t"), (HistoryKind.ElementActivated, "b"),
             (HistoryKind.ElementCompleted, "b"), (HistoryKind.ElementActivated, "escalate")],
            History(h.Last));
        Assert.Single(h.OpenTasks, t => t.ElementId == "escalate");
        Assert.Empty(h.OpenJobs);
    }

    [Fact]
    public void Entering_an_activity_schedules_its_boundary_timers()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody);

        var r = h.Start();

        var job = TimerJob(h, "b");
        Assert.Equal(EngineHarness.StartTime.AddHours(1), job.DueAt);
        // The task is created before its boundary timers are scheduled.
        Assert.IsType<UserTaskCreated>(r.Effects[^2]);
        Assert.Equal(job, r.Effects[^1]);
        var boundary = Assert.Single(Assert.Single(h.State.Tokens).Boundaries);
        Assert.Equal(new BoundaryTimerRef(job.JobId, "b", 0) { DueAt = job.DueAt }, boundary);
    }

    [Fact]
    public void Completing_task_cancels_boundary_job()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody);
        h.Start();
        var jobId = TimerJob(h, "b").JobId;

        var r = h.CompleteTask("t");

        Assert.Contains(new JobCancelled(jobId), r.Effects);
        Assert.Empty(h.OpenJobs);
        Assert.Equal(InstanceStatus.Completed, h.Status);
    }

    [Fact]
    public void Stale_timer_after_task_completed_is_noop()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody);
        h.Start();
        var jobId = h.OpenJobs.Single(j => j.ElementId == "b").JobId;
        h.CompleteTask("t");

        var r = h.Execute(new FireTimer(jobId));

        Assert.False(r.Changed);
    }

    [Fact]
    public void Stale_timer_on_an_active_instance_returns_the_given_state()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody.Replace(
            """<sequenceFlow id="f2" sourceRef="t" targetRef="e"/>""",
            """<sequenceFlow id="f2" sourceRef="t" targetRef="t2"/><userTask id="t2"/><sequenceFlow id="f4" sourceRef="t2" targetRef="e"/>""",
            StringComparison.Ordinal));
        h.Start();
        var jobId = TimerJob(h, "b").JobId;
        h.CompleteTask("t");
        var state = h.State;

        var stale = h.Execute(new FireTimer(jobId));
        var unknown = h.Execute(new FireTimer(UnknownJob));

        Assert.Same(state, stale.State);
        Assert.Same(state, unknown.State);
        Assert.False(unknown.Changed);
        Assert.Equal<IEnumerable<string>>(["t2"], h.ActiveElementIds);
    }

    [Fact]
    public void A_service_job_is_not_a_timer()
    {
        var h = EngineHarness.FromProcessBody(ServiceBoundaryBody);
        h.Start();
        var serviceJob = Assert.Single(h.OpenJobs, j => j.Kind == JobKind.Service).JobId;

        var r = h.Execute(new FireTimer(serviceJob));

        Assert.False(r.Changed);
        Assert.Equal(WaitKind.Job, Assert.Single(h.State.Tokens).Wait);
    }

    [Fact]
    public void Timer_on_an_ended_instance_is_noop()
    {
        var h = EngineHarness.FromProcessBody(IntermediateBody("PT5M"));
        h.Start();
        var jobId = TimerJob(h, "timer").JobId;
        h.Cancel();
        var state = h.State;

        var r = h.Execute(new FireTimer(jobId));

        Assert.Same(state, r.State);
        Assert.False(r.Changed);
    }

    [Fact]
    public void Interrupting_boundary_cancels_the_job_of_a_service_task()
    {
        var h = EngineHarness.FromProcessBody(ServiceBoundaryBody);
        h.Start();
        var serviceJob = Assert.Single(h.OpenJobs, j => j.Kind == JobKind.Service).JobId;

        h.Advance(TimeSpan.FromHours(1));

        Assert.Contains(new JobCancelled(serviceJob), h.Last.Effects);
        Assert.Empty(h.OpenJobs);
        Assert.Equal<IEnumerable<string>>(["escalate"], h.ActiveElementIds);
    }

    [Fact]
    public void Interrupting_boundary_resolves_the_incident_of_a_failed_service_task()
    {
        var h = EngineHarness.FromProcessBody(ServiceBoundaryBody);
        h.Start();
        h.FailJob("t");
        var incidentId = h.OpenIncidents.Single().IncidentId;

        h.Advance(TimeSpan.FromHours(1));

        Assert.Contains(new IncidentResolved(incidentId), h.Last.Effects);
        Assert.Empty(h.State.Incidents);
        Assert.Equal<IEnumerable<string>>(["escalate"], h.ActiveElementIds);
    }

    [Fact]
    public void Retrying_a_failed_activity_does_not_schedule_its_boundary_timers_again()
    {
        var h = EngineHarness.FromProcessBody(ServiceBoundaryBody);
        h.Start();
        var boundaryJob = TimerJob(h, "b").JobId;
        h.FailJob("t");

        var r = h.RetryIncident("t");

        Assert.Single(r.Effects.OfType<JobScheduled>(), j => j.Kind == JobKind.Service);
        Assert.DoesNotContain(r.Effects, e => e is JobScheduled { Kind: JobKind.Timer });
        Assert.Equal(boundaryJob, TimerJob(h, "b").JobId);
        Assert.Equal(boundaryJob, Assert.Single(Assert.Single(h.State.Tokens).Boundaries).JobId);
    }

    [Fact]
    public void A_fired_one_off_boundary_is_not_scheduled_again_when_the_activity_is_retried()
    {
        var h = EngineHarness.FromProcessBody(
            BoundaryOn("""<serviceTask id="t" ext:type="send-email"/>""", "<timeDuration>PT1H</timeDuration>", interrupting: false));
        h.Start();
        h.Advance(TimeSpan.FromHours(1));
        Assert.Empty(Assert.Single(h.State.Tokens, t => t.ElementId == "t").Boundaries);
        h.FailJob("t");

        var r = h.RetryIncident("t");

        Assert.Single(r.Effects.OfType<JobScheduled>(), j => j is { Kind: JobKind.Service, ElementId: "t" });
        Assert.DoesNotContain(r.Effects, e => e is JobScheduled { Kind: JobKind.Timer });
        Assert.True(Assert.Single(h.State.Tokens, t => t.ElementId == "t").BoundariesScheduled);

        var before = h.AllEffects.Count;
        h.Advance(TimeSpan.FromHours(1));

        Assert.Equal(before, h.AllEffects.Count);
        Assert.DoesNotContain(h.OpenJobs, j => j.Kind == JobKind.Timer);
        Assert.Single(h.State.Tokens, t => t.ElementId == "escalate");
    }

    [Fact]
    public void The_scheduled_mark_belongs_to_one_activity_instance()
    {
        // t -> t2, both with a boundary: leaving t clears the mark, so t2 schedules its own timer.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t"/><sequenceFlow id="f2" sourceRef="t" targetRef="t2"/>
            <userTask id="t2"/><sequenceFlow id="f3" sourceRef="t2" targetRef="e"/><endEvent id="e"/>
            <boundaryEvent id="b" attachedToRef="t" cancelActivity="false">
              <timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>
            </boundaryEvent>
            <sequenceFlow id="fb" sourceRef="b" targetRef="eb"/><endEvent id="eb"/>
            <boundaryEvent id="b2" attachedToRef="t2">
              <timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>
            </boundaryEvent>
            <sequenceFlow id="fb2" sourceRef="b2" targetRef="eb2"/><endEvent id="eb2"/>
            """);
        h.Start();
        Assert.True(Assert.Single(h.State.Tokens).BoundariesScheduled);

        h.CompleteTask("t");

        var token = Assert.Single(h.State.Tokens);
        Assert.Equal("t2", token.ElementId);
        Assert.True(token.BoundariesScheduled);
        TimerJob(h, "b2");
    }

    [Fact]
    public void Leaving_a_node_clears_the_scheduled_mark()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody);
        h.Start();

        h.Advance(TimeSpan.FromHours(1));

        var escalate = Assert.Single(h.State.Tokens);
        Assert.Equal("escalate", escalate.ElementId);
        Assert.False(escalate.BoundariesScheduled);
    }

    [Fact]
    public void A_boundary_timer_error_stops_the_activity_before_it_starts()
    {
        var h = EngineHarness.FromProcessBody(BoundaryOn("""<userTask id="t"/>""", "<timeDuration>${wait}</timeDuration>"));

        var r = h.Start(new JsonObject { ["wait"] = "soon" });

        var incident = Assert.Single(h.OpenIncidents);
        Assert.Equal((IncidentCodes.TimerError, "t"), (incident.Code, incident.ElementId));
        Assert.Contains("'b'", incident.Message, StringComparison.Ordinal);
        Assert.Equal(IncidentResume.Enter, Assert.Single(h.State.Incidents).ResumeAt);
        Assert.DoesNotContain(r.Effects, e => e is UserTaskCreated or JobScheduled);
        Assert.Empty(Assert.Single(h.State.Tokens).Boundaries);
        Assert.False(Assert.Single(h.State.Tokens).BoundariesScheduled);

        h.SetVariables(new JsonObject { ["wait"] = "PT2H" });
        h.RetryIncident("t");

        h.SingleOpenTask("t");
        Assert.Equal(EngineHarness.StartTime.AddHours(2), TimerJob(h, "b").DueAt);
    }

    [Fact]
    public void An_assignment_error_schedules_no_boundary_timers()
    {
        var h = EngineHarness.FromProcessBody(BoundaryOn(
            """<userTask id="t" ext:assignee="${initiator}"/>""", "<timeDuration>PT1H</timeDuration>"));

        h.Start(new JsonObject { ["initiator"] = 5 });

        Assert.Equal(IncidentCodes.AssignmentError, h.OpenIncidents.Single().Code);
        Assert.Empty(h.OpenJobs);
        Assert.Empty(Assert.Single(h.State.Tokens).Boundaries);
    }

    [Fact]
    public void Non_interrupting_cycle_fires_three_times()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R3/PT1H"));
        h.Start();

        for (var hour = 0; hour < 4; hour++)
        {
            h.Advance(TimeSpan.FromHours(1));
        }

        Assert.Equal(3, h.AllEffects.Count(e => e is JobScheduled { Kind: JobKind.Service, ElementId: "reminder" }));
        h.SingleOpenTask("t");
        Assert.DoesNotContain(h.OpenJobs, j => j.ElementId == "b");
        Assert.Empty(Assert.Single(h.State.Tokens, t => t.ElementId == "t").Boundaries);
        Assert.Equal(
            [EngineHarness.StartTime.AddHours(1), EngineHarness.StartTime.AddHours(2), EngineHarness.StartTime.AddHours(3)],
            h.AllEffects.OfType<JobScheduled>().Where(j => j.ElementId == "b").Select(j => j.DueAt));
    }

    [Fact]
    public void A_cycle_firing_keeps_the_activity_and_reschedules_from_the_due_time()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R3/PT1H"));
        h.Start();
        var taskId = h.SingleOpenTask("t").TaskId;
        var first = TimerJob(h, "b");

        // The worker fires late; the next firing still counts from the due time.
        h.Time.Advance(TimeSpan.FromMinutes(90));
        var r = h.Execute(new FireTimer(first.JobId));

        var next = TimerJob(h, "b");
        Assert.Equal(EngineHarness.StartTime.AddHours(2), next.DueAt);
        Assert.Equal(new BoundaryTimerRef(next.JobId, "b", 1)
                     {
                         DueAt = next.DueAt,
                         Cycle = new TimerCycle(EngineHarness.StartTime, new IsoDuration(0, 0, 0, TimeSpan.FromHours(1)), 3),
                     },
                     Assert.Single(Assert.Single(h.State.Tokens, t => t.ElementId == "t").Boundaries));
        Assert.Equal(taskId, h.SingleOpenTask("t").TaskId);
        Assert.DoesNotContain(r.Effects, e => e is UserTaskCancelled);
        Assert.DoesNotContain(History(r), x => x.Kind == HistoryKind.ElementCancelled);
        Assert.Equal(
            [(HistoryKind.ElementActivated, "b"), (HistoryKind.ElementCompleted, "b"), (HistoryKind.ElementActivated, "reminder")],
            History(r));
    }

    [Fact]
    public void A_cycle_with_a_long_past_start_is_first_due_on_the_grid_after_now()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R/2020-01-01T00:00:00Z/PT1S"));

        h.Start();

        Assert.Equal(EngineHarness.StartTime.AddSeconds(1), TimerJob(h, "b").DueAt);
    }

    [Fact]
    public void A_cycle_whose_occurrences_have_all_passed_schedules_nothing()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R3/2020-01-01T00:00:00Z/P1D"));

        var r = h.Start();

        Assert.DoesNotContain(r.Effects, e => e is JobScheduled);
        h.SingleOpenTask("t");
        var token = Assert.Single(h.State.Tokens);
        Assert.Empty(token.Boundaries);
        Assert.True(token.BoundariesScheduled);
    }

    [Fact]
    public void Occurrences_missed_during_an_outage_fire_once()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R/PT1M"));
        h.Start();
        var first = TimerJob(h, "b");

        // The workers were down for two hours; the job that was due fires now, once.
        h.Time.Advance(TimeSpan.FromHours(2));
        var r = h.Execute(new FireTimer(first.JobId));

        Assert.Single(r.Effects.OfType<JobScheduled>(), j => j.ElementId == "reminder");
        Assert.Equal(EngineHarness.StartTime.AddMinutes(121), TimerJob(h, "b").DueAt);
        Assert.Single(h.State.Tokens, t => t.ElementId == "reminder");
    }

    [Fact]
    public void Missed_occurrences_count_against_the_repetitions()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R5/PT1H"));
        h.Start();
        var first = TimerJob(h, "b");

        // Fired at 03:30: 01:00, 02:00 and 03:00 are used up; 04:00 is next, then 05:00 is the last.
        h.Time.Advance(TimeSpan.FromMinutes(210));
        h.Execute(new FireTimer(first.JobId));

        var next = TimerJob(h, "b");
        Assert.Equal(EngineHarness.StartTime.AddHours(4), next.DueAt);
        Assert.Equal(1, Assert.Single(Assert.Single(h.State.Tokens, t => t.ElementId == "t").Boundaries).RemainingRepetitions);
        h.Advance(TimeSpan.FromHours(10));
        Assert.Equal(3, h.AllEffects.Count(e => e is JobScheduled { ElementId: "reminder" }));
        Assert.DoesNotContain(h.OpenJobs, j => j.ElementId == "b");
    }

    [Fact]
    public void A_monthly_cycle_lands_on_month_ends()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R/2020-01-31T00:00:00Z/P1M"));
        h.Start();

        h.Advance(TimeSpan.FromDays(100));

        Assert.Equal(
            [new DateTimeOffset(2026, 1, 31, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 2, 28, 0, 0, 0, TimeSpan.Zero),
             new DateTimeOffset(2026, 3, 31, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 4, 30, 0, 0, 0, TimeSpan.Zero)],
            h.AllEffects.OfType<JobScheduled>().Where(j => j.ElementId == "b").Select(j => j.DueAt));
    }

    [Fact]
    public void An_endless_cycle_keeps_firing()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R/PT1H"));
        h.Start();

        h.Advance(TimeSpan.FromHours(5));

        Assert.Equal(5, h.AllEffects.Count(e => e is JobScheduled { Kind: JobKind.Service, ElementId: "reminder" }));
        Assert.Equal(EngineHarness.StartTime.AddHours(6), TimerJob(h, "b").DueAt);
        Assert.Null(Assert.Single(Assert.Single(h.State.Tokens, t => t.ElementId == "t").Boundaries).RemainingRepetitions);
    }

    [Fact]
    public void Non_interrupting_one_off_fires_once()
    {
        var h = EngineHarness.FromProcessBody(BoundaryOn("""<userTask id="t"/>""", "<timeDuration>PT1H</timeDuration>", interrupting: false));
        h.Start();

        h.Advance(TimeSpan.FromHours(3));

        Assert.Equal<IEnumerable<string>>(["escalate", "t"], h.ActiveElementIds);
        Assert.Empty(h.OpenJobs);
        Assert.Empty(Assert.Single(h.State.Tokens, t => t.ElementId == "t").Boundaries);

        var r = h.CompleteTask("t");

        Assert.DoesNotContain(r.Effects, e => e is JobCancelled);
    }

    [Fact]
    public void Completing_the_activity_ends_its_cycle()
    {
        var h = EngineHarness.FromProcessBody(ReminderBody("R3/PT1H"));
        h.Start();
        h.Advance(TimeSpan.FromHours(1));
        var next = TimerJob(h, "b").JobId;

        var r = h.CompleteTask("t");

        Assert.Contains(new JobCancelled(next), r.Effects);
        Assert.DoesNotContain(h.OpenJobs, j => j.Kind == JobKind.Timer);
    }

    [Fact]
    public void An_interrupting_timer_cancels_the_other_boundary_timers()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody + """
            <boundaryEvent id="late" attachedToRef="t">
              <timerEventDefinition><timeDuration>PT2H</timeDuration></timerEventDefinition>
            </boundaryEvent>
            <sequenceFlow id="fl" sourceRef="late" targetRef="e3"/><endEvent id="e3"/>
            """);
        h.Start();
        var late = TimerJob(h, "late").JobId;

        h.Advance(TimeSpan.FromHours(1));

        Assert.Contains(new JobCancelled(late), h.Last.Effects);
        Assert.Empty(h.OpenJobs);
        Assert.Equal<IEnumerable<string>>(["escalate"], h.ActiveElementIds);
    }

    [Fact]
    public void Timers_due_at_the_same_time_fire_in_the_order_they_were_scheduled()
    {
        var h = EngineHarness.FromProcessBody(BoundaryBody + """
            <boundaryEvent id="same" attachedToRef="t">
              <timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition>
            </boundaryEvent>
            <sequenceFlow id="fs" sourceRef="same" targetRef="e3"/><endEvent id="e3"/>
            """);
        h.Start();

        h.Advance(TimeSpan.FromHours(1));

        // b was scheduled first and interrupts; same's job was cancelled with the task.
        Assert.Equal<IEnumerable<string>>(["escalate"], h.ActiveElementIds);
        Assert.Empty(h.OpenJobs);
    }

    [Fact]
    public void Cancel_cancels_timer_jobs()
    {
        var waiting = EngineHarness.FromProcessBody(IntermediateBody("PT5M"));
        waiting.Start();
        var timerJob = TimerJob(waiting, "timer").JobId;
        var bounded = EngineHarness.FromProcessBody(BoundaryBody);
        bounded.Start();
        var boundaryJob = TimerJob(bounded, "b").JobId;

        var r1 = waiting.Cancel();
        var r2 = bounded.Cancel();

        Assert.Contains(new JobCancelled(timerJob), r1.Effects);
        Assert.Contains(new JobCancelled(boundaryJob), r2.Effects);
        Assert.Empty(waiting.OpenJobs);
        Assert.Empty(bounded.OpenJobs);
        Assert.Contains((HistoryKind.ElementCancelled, "timer"), History(r1));
    }
}
