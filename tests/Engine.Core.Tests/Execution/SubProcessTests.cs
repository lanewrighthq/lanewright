using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Execution;

public class SubProcessTests
{
    // s -> sp[ss -> inner -> se] -> after -> e, with extra content inside sp and after the process body.
    private static string Body(string inside = "", string outside = "", string spExit = "") => $"""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="sp"/>
        <subProcess id="sp">
          <startEvent id="ss"/><sequenceFlow id="i1" sourceRef="ss" targetRef="inner"/>
          <userTask id="inner"/><sequenceFlow id="i2" sourceRef="inner" targetRef="se"/><endEvent id="se"/>
          {inside}
        </subProcess>
        <sequenceFlow id="f2" sourceRef="sp" targetRef="after">{spExit}</sequenceFlow>
        <userTask id="after"/><sequenceFlow id="f3" sourceRef="after" targetRef="e"/><endEvent id="e"/>
        {outside}
        """;

    private static string Boundary(string timer, bool interrupting = true) => $"""
        <boundaryEvent id="b" attachedToRef="sp" cancelActivity="{(interrupting ? "true" : "false")}">
          <timerEventDefinition><timeDuration>{timer}</timeDuration></timerEventDefinition>
        </boundaryEvent>
        <sequenceFlow id="fb" sourceRef="b" targetRef="timeout"/>
        <userTask id="timeout"/><sequenceFlow id="ft" sourceRef="timeout" targetRef="e2"/><endEvent id="e2"/>
        """;

    // sp holds a fork into a and b; a goes to a terminate end, b to a none end.
    private const string TerminateInside = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="sp"/>
        <subProcess id="sp">
          <startEvent id="ss"/><sequenceFlow id="i1" sourceRef="ss" targetRef="fork"/>
          <parallelGateway id="fork"/>
          <sequenceFlow id="i2" sourceRef="fork" targetRef="a"/><sequenceFlow id="i3" sourceRef="fork" targetRef="b"/>
          <userTask id="a"/><userTask id="b"/>
          <sequenceFlow id="i4" sourceRef="a" targetRef="term"/><endEvent id="term"><terminateEventDefinition/></endEvent>
          <sequenceFlow id="i5" sourceRef="b" targetRef="se"/><endEvent id="se"/>
        </subProcess>
        <sequenceFlow id="f2" sourceRef="sp" targetRef="after"/>
        <userTask id="after"/><sequenceFlow id="f3" sourceRef="after" targetRef="e"/><endEvent id="e"/>
        """;

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    private static Token TokenOn(EngineHarness h, string elementId) => Assert.Single(h.State.Tokens, t => t.ElementId == elementId);

    [Fact]
    public void Subprocess_runs_and_returns()
    {
        var h = EngineHarness.FromProcessBody(Body());

        h.Start();

        // The sub-process token waits while its content runs.
        Assert.Equal<IEnumerable<string>>(["inner", "sp"], h.ActiveElementIds);

        var r = h.CompleteTask("inner");

        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
        Assert.Equal(
            [(HistoryKind.ElementCompleted, "inner"), (HistoryKind.ElementActivated, "se"), (HistoryKind.ElementCompleted, "se"),
             (HistoryKind.ElementCompleted, "sp"), (HistoryKind.ElementActivated, "after")],
            History(r));
        Assert.Single(h.State.Scopes);
        Assert.Equal(InstanceStatus.Active, h.Status);
    }

    [Fact]
    public void Entering_a_subprocess_opens_a_child_scope()
    {
        var h = EngineHarness.FromProcessBody(Body());

        var r = h.Start();

        var sp = TokenOn(h, "sp");
        var child = Assert.Single(h.State.Scopes, s => s.ElementId == "sp");
        Assert.Equal(sp.Id, child.ParentTokenId);
        Assert.Equal((WaitKind.SubProcess, (Guid?)child.Id), (sp.Wait, sp.WaitRefId));
        Assert.Equal(child.Id, TokenOn(h, "inner").ScopeInstanceId);
        Assert.Equal(h.State.Scopes[0].Id, sp.ScopeInstanceId);
        Assert.Equal(
            [(HistoryKind.InstanceStarted, null), (HistoryKind.ElementActivated, "s"), (HistoryKind.ElementCompleted, "s"),
             (HistoryKind.ElementActivated, "sp"), (HistoryKind.ElementActivated, "ss"), (HistoryKind.ElementCompleted, "ss"),
             (HistoryKind.ElementActivated, "inner")],
            History(r));
    }

    [Fact]
    public void A_subprocess_completes_only_when_its_last_token_ends()
    {
        // ss splits into inner and other.
        var h = EngineHarness.FromProcessBody(Body(inside: """
            <sequenceFlow id="i3" sourceRef="ss" targetRef="other"/>
            <userTask id="other"/><sequenceFlow id="i4" sourceRef="other" targetRef="se2"/><endEvent id="se2"/>
            """));
        h.Start();

        h.CompleteTask("inner");

        Assert.Equal<IEnumerable<string>>(["other", "sp"], h.ActiveElementIds);
        Assert.Equal(2, h.State.Scopes.Count);

        h.CompleteTask("other");

        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
    }

    [Fact]
    public void Nested_subprocesses_run_and_return()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="outer"/>
            <subProcess id="outer">
              <startEvent id="os"/><sequenceFlow id="o1" sourceRef="os" targetRef="innerSp"/>
              <subProcess id="innerSp">
                <startEvent id="is"/><sequenceFlow id="n1" sourceRef="is" targetRef="t"/>
                <userTask id="t"/><sequenceFlow id="n2" sourceRef="t" targetRef="ie"/><endEvent id="ie"/>
              </subProcess>
              <sequenceFlow id="o2" sourceRef="innerSp" targetRef="oe"/><endEvent id="oe"/>
            </subProcess>
            <sequenceFlow id="f2" sourceRef="outer" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start();

        Assert.Equal<IEnumerable<string>>(["innerSp", "outer", "t"], h.ActiveElementIds);
        Assert.Equal(3, h.State.Scopes.Count);

        h.CompleteTask("t");

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.State.Scopes);
    }

    [Fact]
    public void Failing_to_leave_a_subprocess_raises_a_leave_incident_on_its_token()
    {
        var h = EngineHarness.FromProcessBody(Body(spExit: "<conditionExpression>ok</conditionExpression>"));
        h.Start(new JsonObject { ["ok"] = false });

        h.CompleteTask("inner");

        var incident = Assert.Single(h.State.Incidents);
        Assert.Equal((IncidentCodes.NoOutgoingFlowTaken, "sp", IncidentResume.Leave), (incident.Code, incident.ElementId, incident.ResumeAt));
        Assert.Single(h.State.Scopes);

        h.SetVariables(new JsonObject { ["ok"] = true });
        h.RetryIncident("sp");

        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
    }

    [Fact]
    public void Boundary_on_subprocess_cancels_inner_scope()
    {
        var h = EngineHarness.FromProcessBody(Body(outside: Boundary("PT1H")));
        h.Start();
        var innerTask = h.SingleOpenTask("inner").TaskId;

        h.Advance(TimeSpan.FromHours(1));

        Assert.Contains(new UserTaskCancelled(innerTask), h.Last.Effects);
        Assert.Single(h.State.Scopes);
        Assert.Equal<IEnumerable<string>>(["timeout"], h.ActiveElementIds);
        Assert.Equal(
            [(HistoryKind.ElementCancelled, "inner"), (HistoryKind.ElementCancelled, "sp"), (HistoryKind.ElementActivated, "b"),
             (HistoryKind.ElementCompleted, "b"), (HistoryKind.ElementActivated, "timeout")],
            History(h.Last));
        Assert.Empty(h.OpenJobs);
    }

    [Fact]
    public void Boundary_on_subprocess_cancels_everything_inside_it()
    {
        // Inside sp: a service task with its own boundary timer, and a nested sub-process with a task.
        var h = EngineHarness.FromProcessBody(Body(
            inside: """
                <sequenceFlow id="i3" sourceRef="ss" targetRef="svc"/>
                <serviceTask id="svc" ext:type="work"/><sequenceFlow id="i4" sourceRef="svc" targetRef="se2"/><endEvent id="se2"/>
                <boundaryEvent id="svcTimer" attachedToRef="svc"><timerEventDefinition><timeDuration>PT5H</timeDuration></timerEventDefinition></boundaryEvent>
                <sequenceFlow id="i5" sourceRef="svcTimer" targetRef="se3"/><endEvent id="se3"/>
                <sequenceFlow id="i6" sourceRef="ss" targetRef="nested"/>
                <subProcess id="nested">
                  <startEvent id="ns"/><sequenceFlow id="n1" sourceRef="ns" targetRef="deep"/>
                  <userTask id="deep"/><sequenceFlow id="n2" sourceRef="deep" targetRef="ne"/><endEvent id="ne"/>
                </subProcess>
                <sequenceFlow id="i7" sourceRef="nested" targetRef="se4"/><endEvent id="se4"/>
                """,
            outside: Boundary("PT1H")));
        h.Start();
        Assert.Equal(3, h.OpenJobs.Count); // svc, svcTimer, b

        h.Advance(TimeSpan.FromHours(1));

        Assert.Empty(h.OpenJobs);
        Assert.Equal("timeout", Assert.Single(h.OpenTasks).ElementId);
        Assert.Single(h.State.Scopes);
        Assert.Equal<IEnumerable<string>>(["timeout"], h.ActiveElementIds);
    }

    [Fact]
    public void Completing_a_subprocess_cancels_its_boundary_timer()
    {
        var h = EngineHarness.FromProcessBody(Body(outside: Boundary("PT1H")));
        h.Start();
        var boundaryJob = Assert.Single(h.OpenJobs).JobId;

        var r = h.CompleteTask("inner");

        Assert.Contains(new JobCancelled(boundaryJob), r.Effects);
        Assert.Empty(h.OpenJobs);
        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
    }

    [Fact]
    public void A_non_interrupting_boundary_leaves_the_subprocess_running()
    {
        var h = EngineHarness.FromProcessBody(Body(outside: Boundary("PT1H", interrupting: false)));
        h.Start();

        h.Advance(TimeSpan.FromHours(1));

        Assert.Equal<IEnumerable<string>>(["inner", "sp", "timeout"], h.ActiveElementIds);
        Assert.Equal(2, h.State.Scopes.Count);
    }

    [Fact]
    public void A_boundary_timer_error_keeps_the_subprocess_from_starting()
    {
        var h = EngineHarness.FromProcessBody(Body(outside: Boundary("${wait}")));

        var r = h.Start(new JsonObject { ["wait"] = 5 });

        var incident = Assert.Single(h.State.Incidents);
        Assert.Equal((IncidentCodes.TimerError, "sp", IncidentResume.Enter), (incident.Code, incident.ElementId, incident.ResumeAt));
        Assert.Single(h.State.Scopes);
        Assert.Equal<IEnumerable<string>>(["sp"], h.ActiveElementIds);
        Assert.DoesNotContain(r.Effects, e => e is JobScheduled);

        h.SetVariables(new JsonObject { ["wait"] = "PT1H" });
        h.RetryIncident("sp");

        Assert.Equal<IEnumerable<string>>(["inner", "sp"], h.ActiveElementIds);
        Assert.Single(h.OpenJobs);
        Assert.True(TokenOn(h, "sp").BoundariesScheduled);
    }

    [Fact]
    public void Terminate_in_subprocess_ends_only_subprocess()
    {
        var h = EngineHarness.FromProcessBody(TerminateInside);
        h.Start();
        var bTask = h.SingleOpenTask("b").TaskId;

        var r = h.CompleteTask("a");

        Assert.Contains(new UserTaskCancelled(bTask), r.Effects);
        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
        Assert.Single(h.State.Scopes);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal(
            [(HistoryKind.ElementCompleted, "a"), (HistoryKind.ElementActivated, "term"), (HistoryKind.ElementCompleted, "term"),
             (HistoryKind.ElementCancelled, "b"), (HistoryKind.ElementCompleted, "sp"), (HistoryKind.ElementActivated, "after")],
            History(r));
        Assert.DoesNotContain(r.Effects, e => e is InstanceEnded);
    }

    [Fact]
    public void Terminate_in_subprocess_cancels_a_running_nested_subprocess()
    {
        // sp splits into a, which goes to a terminate end, and nested, which waits for the task deep.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="sp"/>
            <subProcess id="sp">
              <startEvent id="ss"/><sequenceFlow id="i1" sourceRef="ss" targetRef="a"/>
              <sequenceFlow id="i2" sourceRef="ss" targetRef="nested"/>
              <userTask id="a"/><sequenceFlow id="i3" sourceRef="a" targetRef="term"/>
              <endEvent id="term"><terminateEventDefinition/></endEvent>
              <subProcess id="nested">
                <startEvent id="ns"/><sequenceFlow id="n1" sourceRef="ns" targetRef="deep"/>
                <userTask id="deep"/><sequenceFlow id="n2" sourceRef="deep" targetRef="ne"/><endEvent id="ne"/>
              </subProcess>
              <sequenceFlow id="i4" sourceRef="nested" targetRef="se"/><endEvent id="se"/>
            </subProcess>
            <sequenceFlow id="f2" sourceRef="sp" targetRef="after"/>
            <userTask id="after"/><sequenceFlow id="f3" sourceRef="after" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start();
        Assert.Equal<IEnumerable<string>>(["a", "deep", "nested", "sp"], h.ActiveElementIds);
        Assert.Equal(3, h.State.Scopes.Count);
        var deepTask = h.SingleOpenTask("deep").TaskId;

        var r = h.CompleteTask("a");

        Assert.Contains(new UserTaskCancelled(deepTask), r.Effects);
        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
        Assert.Equal("after", Assert.Single(h.OpenTasks).ElementId);
        Assert.Null(Assert.Single(h.State.Scopes).ElementId);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal(
            [(HistoryKind.ElementCompleted, "a"), (HistoryKind.ElementActivated, "term"), (HistoryKind.ElementCompleted, "term"),
             (HistoryKind.ElementCancelled, "deep"), (HistoryKind.ElementCancelled, "nested"),
             (HistoryKind.ElementCompleted, "sp"), (HistoryKind.ElementActivated, "after")],
            History(r));
    }

    [Fact]
    public void Terminate_at_root_terminates_instance()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/>
            <parallelGateway id="fork"/>
            <sequenceFlow id="f1" sourceRef="fork" targetRef="t1"/><sequenceFlow id="f2" sourceRef="fork" targetRef="term"/>
            <userTask id="t1"/><sequenceFlow id="f3" sourceRef="t1" targetRef="e"/><endEvent id="e"/>
            <endEvent id="term"><terminateEventDefinition/></endEvent>
            """);

        var r = h.Start();

        Assert.Equal(InstanceStatus.Terminated, h.Status);
        var created = Assert.Single(r.Effects.OfType<UserTaskCreated>());
        Assert.Contains(new UserTaskCancelled(created.TaskId), r.Effects);
        Assert.Equal(new InstanceEnded(InstanceStatus.Terminated, EngineHarness.StartTime), r.Effects[^1]);
        Assert.Empty(h.State.Tokens);
        Assert.Empty(h.State.Scopes);
        Assert.Empty(h.OpenTasks);
        Assert.Equal(
            [(HistoryKind.ElementActivated, "term"), (HistoryKind.ElementCompleted, "term"),
             (HistoryKind.ElementCancelled, "t1"), (HistoryKind.InstanceEnded, null)],
            History(r)[^4..]);
    }

    [Fact]
    public void Terminate_at_root_cancels_running_subprocesses_and_joins()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/>
            <parallelGateway id="fork"/>
            <sequenceFlow id="f1" sourceRef="fork" targetRef="sp"/><sequenceFlow id="f2" sourceRef="fork" targetRef="join"/>
            <sequenceFlow id="f3" sourceRef="fork" targetRef="t"/>
            <subProcess id="sp">
              <startEvent id="ss"/><sequenceFlow id="i1" sourceRef="ss" targetRef="inner"/>
              <userTask id="inner"/><sequenceFlow id="i2" sourceRef="inner" targetRef="se"/><endEvent id="se"/>
            </subProcess>
            <sequenceFlow id="f4" sourceRef="sp" targetRef="join"/>
            <parallelGateway id="join"/><sequenceFlow id="f5" sourceRef="join" targetRef="e"/><endEvent id="e"/>
            <userTask id="t"/><sequenceFlow id="f6" sourceRef="t" targetRef="term"/>
            <endEvent id="term"><terminateEventDefinition/></endEvent>
            """);
        h.Start();
        Assert.Equal<IEnumerable<string>>(["inner", "join", "sp", "t"], h.ActiveElementIds);

        h.CompleteTask("t");

        Assert.Equal(InstanceStatus.Terminated, h.Status);
        Assert.Empty(h.OpenTasks);
        Assert.Empty(h.State.Tokens);
        Assert.Empty(h.State.Scopes);
        Assert.Empty(h.State.JoinArrivals);
    }

    [Fact]
    public void Cancel_cancels_a_running_subprocess_once()
    {
        var h = EngineHarness.FromProcessBody(Body(outside: Boundary("PT1H")));
        h.Start();
        var innerTask = h.SingleOpenTask("inner").TaskId;

        var r = h.Cancel();

        Assert.Single(r.Effects, e => e == new UserTaskCancelled(innerTask));
        Assert.Equal(1, History(r).Count(x => x == (HistoryKind.ElementCancelled, "inner")));
        Assert.Contains((HistoryKind.ElementCancelled, "sp"), History(r));
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.State.Scopes);
        Assert.Equal(InstanceStatus.Cancelled, h.Status);
    }

    [Fact]
    public void Retry_of_a_failed_task_inside_a_subprocess_continues_there()
    {
        var h = EngineHarness.FromProcessBody(Body().Replace(
            """<userTask id="inner"/>""", """<serviceTask id="inner" ext:type="work"/>""", StringComparison.Ordinal));
        h.Start();
        h.FailJob("inner");

        h.RetryIncident("inner");
        h.CompleteJob("inner");

        Assert.Equal<IEnumerable<string>>(["after"], h.ActiveElementIds);
    }
}
