using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Execution;

public class ServiceTaskTests
{
    private const string SvcBody = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="svc"/>
        <serviceTask id="svc" ext:type="send-email"/>
        <sequenceFlow id="f2" sourceRef="svc" targetRef="e"/><endEvent id="e"/>
        """;

    // The instance stays active after the job, because a user task follows it.
    private const string SvcThenTaskBody = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="svc"/>
        <serviceTask id="svc" ext:type="send-email"/>
        <sequenceFlow id="f2" sourceRef="svc" targetRef="t"/><userTask id="t"/>
        <sequenceFlow id="f3" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        """;

    // Leaving svc fails unless "ok" is true.
    private const string GuardedExitBody = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="svc"/>
        <serviceTask id="svc" ext:type="send-email"/>
        <sequenceFlow id="f2" sourceRef="svc" targetRef="e"><conditionExpression>ok</conditionExpression></sequenceFlow>
        <endEvent id="e"/>
        """;

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    private static Guid OpenJobId(EngineHarness h) => Assert.Single(h.OpenJobs).JobId;

    [Fact]
    public void Schedules_job_and_waits()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Time.Advance(TimeSpan.FromMinutes(7));

        var r = h.Start();

        var job = Assert.Single(r.Effects.OfType<JobScheduled>());
        Assert.Equal(JobKind.Service, job.Kind);
        Assert.Equal("svc", job.ElementId);
        Assert.Equal("send-email", job.HandlerType);
        Assert.Equal(3, job.Retries);
        Assert.Equal(h.Time.GetUtcNow(), job.DueAt);
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Job, (Guid?)job.JobId, "svc"), (token.Wait, token.WaitRefId, token.ElementId));
        Assert.NotEqual(token.Id, job.JobId);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal((HistoryKind.ElementActivated, "svc"), History(r)[^1]);
    }

    [Fact]
    public void Custom_retries_from_attribute()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="svc"/>
            <serviceTask id="svc" ext:type="send-email" ext:retries="5"/>
            <sequenceFlow id="f2" sourceRef="svc" targetRef="e"/><endEvent id="e"/>
            """);

        h.Start();

        Assert.Equal(5, Assert.Single(h.OpenJobs).Retries);
    }

    [Fact]
    public void Complete_job_continues_with_variables()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();

        var r = h.CompleteJob("svc", new() { ["sent"] = true });

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.True(h.State.Variables["sent"]!.GetValue<bool>());
        Assert.Empty(h.OpenJobs);
        Assert.Equal(
            [(HistoryKind.VariablesChanged, "svc"), (HistoryKind.ElementCompleted, "svc"),
             (HistoryKind.ElementActivated, "e"), (HistoryKind.ElementCompleted, "e"),
             (HistoryKind.InstanceEnded, null)],
            History(r));
    }

    [Fact]
    public void Complete_job_without_variables_records_no_change()
    {
        var h = EngineHarness.FromProcessBody(SvcThenTaskBody);
        h.Start();

        var r = h.CompleteJob("svc");

        Assert.DoesNotContain(r.Effects, e => e is HistoryRecorded { Kind: HistoryKind.VariablesChanged });
        Assert.Equal<IEnumerable<string>>(["t"], h.ActiveElementIds);
    }

    [Theory]
    [InlineData(SvcThenTaskBody, InstanceStatus.Active)]
    [InlineData(SvcBody, InstanceStatus.Completed)]
    public void Duplicate_complete_job_is_noop(string body, InstanceStatus afterFirst)
    {
        var h = EngineHarness.FromProcessBody(body);
        h.Start();
        var jobId = OpenJobId(h);
        h.Execute(new CompleteJob(jobId, null));
        Assert.Equal(afterFirst, h.Status);
        var state = h.State;
        var before = InstanceStateSerializer.Serialize(state);

        var r = h.Execute(new CompleteJob(jobId, new JsonObject { ["sent"] = true }));

        Assert.False(r.Changed);
        Assert.Same(state, r.State);
        Assert.Equal(before, InstanceStateSerializer.Serialize(r.State));
        Assert.Null(r.State.Variables["sent"]);
    }

    [Fact]
    public void Unknown_job_is_noop()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        var state = h.State;
        var unknown = new Guid("00000000-0000-0000-0000-00000000beef");

        var completed = h.Execute(new CompleteJob(unknown, null));
        var failed = h.Execute(new FailJob(unknown, "boom"));

        Assert.False(completed.Changed);
        Assert.False(failed.Changed);
        Assert.Same(state, failed.State);
        Assert.Single(h.OpenJobs);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void A_task_id_is_not_a_job_id()
    {
        var h = EngineHarness.FromProcessBody(SvcThenTaskBody);
        h.Start();
        h.CompleteJob("svc");

        var r = h.Execute(new CompleteJob(h.SingleOpenTask("t").TaskId, null));

        Assert.False(r.Changed);
        Assert.Single(h.OpenTasks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Job_commands_after_the_instance_ended_are_noops(bool cancelled)
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        var jobId = OpenJobId(h);
        if (cancelled)
        {
            h.Cancel();
        }
        else
        {
            h.Execute(new CompleteJob(jobId, null));
        }

        var ended = h.State;

        var completed = h.Execute(new CompleteJob(jobId, null));
        var failed = h.Execute(new FailJob(jobId, "late"));

        Assert.False(completed.Changed);
        Assert.False(failed.Changed);
        Assert.Same(ended, failed.State);
    }

    [Fact]
    public void Fail_job_raises_incident_and_retry_reschedules()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();

        h.FailJob("svc", "smtp down");

        var inc = h.OpenIncidents.Single();
        Assert.Equal("JobFailed", inc.Code);
        Assert.Empty(h.OpenJobs);

        h.RetryIncident("svc");

        Assert.Empty(h.OpenIncidents);
        Assert.Single(h.OpenJobs);

        h.CompleteJob("svc");

        Assert.Equal(InstanceStatus.Completed, h.Status);
    }

    [Fact]
    public void Failed_job_leaves_the_token_waiting_for_the_incident()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        var jobId = OpenJobId(h);

        var r = h.FailJob("svc", "smtp down");

        var raised = Assert.Single(r.Effects.OfType<IncidentRaised>());
        Assert.Equal((IncidentCodes.JobFailed, "svc", (Guid?)jobId, "smtp down"),
                     (raised.Code, raised.ElementId, raised.JobId, raised.Message));
        // The failed job was consumed by the runtime; nothing is cancelled.
        Assert.Equal<IEnumerable<EngineEffect>>([raised], r.Effects);
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Incident, (Guid?)raised.IncidentId, "svc"), (token.Wait, token.WaitRefId, token.ElementId));
        Assert.Equal(
            new IncidentRecord(raised.IncidentId, token.Id, "svc", jobId, "JobFailed", "smtp down", IncidentResume.Enter),
            Assert.Single(h.State.Incidents));
        Assert.Equal(InstanceStatus.Active, h.Status);
    }

    [Fact]
    public void A_failed_job_cannot_be_completed_or_failed_again()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        var jobId = OpenJobId(h);
        h.FailJob("svc");
        var state = h.State;

        var completed = h.Execute(new CompleteJob(jobId, null));
        var failed = h.Execute(new FailJob(jobId, "again"));

        Assert.False(completed.Changed);
        Assert.False(failed.Changed);
        Assert.Same(state, failed.State);
        Assert.Single(h.OpenIncidents);
    }

    [Fact]
    public void Retry_of_a_failed_job_enters_the_node_again_with_a_new_job()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        var oldJobId = OpenJobId(h);
        h.FailJob("svc");
        var incidentId = h.OpenIncidents.Single().IncidentId;

        var r = h.RetryIncident("svc");

        Assert.Equal(new IncidentResolved(incidentId), r.Effects[0]);
        var job = Assert.Single(r.Effects.OfType<JobScheduled>());
        Assert.NotEqual(oldJobId, job.JobId);
        // The token had activated svc already; entering again adds no second activation (R50).
        Assert.Empty(History(r));
        Assert.Empty(h.State.Incidents);
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Job, (Guid?)job.JobId), (token.Wait, token.WaitRefId));
    }

    [Fact]
    public void Retrying_a_resolved_incident_throws_IncidentNotFound()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        h.FailJob("svc");
        var incidentId = h.OpenIncidents.Single().IncidentId;
        h.Execute(new RetryIncident(incidentId));
        var state = h.State;
        var before = InstanceStateSerializer.Serialize(state);

        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new RetryIncident(incidentId)));

        Assert.Equal(ExecutionErrorCode.IncidentNotFound, ex.Code);
        Assert.Same(state, h.State);
        Assert.Equal(before, InstanceStateSerializer.Serialize(state));
    }

    [Fact]
    public void Retry_on_an_ended_instance_throws_InstanceNotActive()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        h.FailJob("svc");
        var incidentId = h.OpenIncidents.Single().IncidentId;
        h.Cancel();

        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new RetryIncident(incidentId)));

        Assert.Equal(ExecutionErrorCode.InstanceNotActive, ex.Code);
    }

    [Fact]
    public void Retry_after_leaving_failed_only_leaves_again()
    {
        var h = EngineHarness.FromProcessBody(GuardedExitBody);
        h.Start(new JsonObject { ["ok"] = false });
        h.CompleteJob("svc");
        Assert.Equal(IncidentCodes.NoOutgoingFlowTaken, h.OpenIncidents.Single().Code);
        h.SetVariables(new JsonObject { ["ok"] = true });

        var r = h.RetryIncident("svc");

        // The work was done: no second job, and the node is not activated again.
        Assert.DoesNotContain(r.Effects, e => e is JobScheduled);
        Assert.DoesNotContain(History(r), x => x == (HistoryKind.ElementActivated, "svc"));
        Assert.Equal((HistoryKind.ElementCompleted, "svc"), History(r)[0]);
        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.State.Incidents);
    }

    [Fact]
    public void Retrying_a_leave_incident_before_the_cause_is_fixed_raises_it_again()
    {
        var h = EngineHarness.FromProcessBody(GuardedExitBody);
        h.Start(new JsonObject { ["ok"] = false });
        h.CompleteJob("svc");
        var first = h.OpenIncidents.Single();

        h.RetryIncident("svc");

        var second = h.OpenIncidents.Single();
        Assert.NotEqual(first.IncidentId, second.IncidentId);
        Assert.Equal(IncidentCodes.NoOutgoingFlowTaken, second.Code);
        Assert.Equal(second.IncidentId, Assert.Single(h.State.Incidents).Id);
        Assert.Empty(h.OpenJobs);
    }

    [Fact]
    public void Retry_after_leaving_a_user_task_failed_creates_no_second_task()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="e"><conditionExpression>amount &gt; 1</conditionExpression></sequenceFlow>
            <endEvent id="e"/>
            """);
        h.Start();
        h.CompleteTask("t", new() { ["amount"] = "x" });
        Assert.Equal(IncidentCodes.ConditionError, h.OpenIncidents.Single().Code);
        h.SetVariables(new JsonObject { ["amount"] = 5 });

        var r = h.RetryIncident("t");

        Assert.DoesNotContain(r.Effects, e => e is UserTaskCreated);
        Assert.Equal(InstanceStatus.Completed, h.Status);
    }

    [Fact]
    public void Retry_of_an_assignment_error_evaluates_the_assignment_again()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t" ext:assignee="${initiator}"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start(new JsonObject { ["initiator"] = 5 });
        h.SetVariables(new JsonObject { ["initiator"] = "ali" });

        h.RetryIncident("t");

        Assert.Equal("ali", h.SingleOpenTask("t").Assignee);
        Assert.Empty(h.OpenIncidents);
        Assert.Equal(WaitKind.UserTask, Assert.Single(h.State.Tokens).Wait);
    }

    [Fact]
    public void Retrying_a_loop_limit_incident_enters_the_node_the_token_never_reached()
    {
        // The loop guard stops both chains at a500 and b500.
        var h = EngineHarness.FromProcessBody(BpmnXml.TwoLongChains());
        h.Start();

        var first = h.RetryIncident("a500");
        var second = h.RetryIncident("b500");

        Assert.Equal([(HistoryKind.ElementActivated, "a500"), (HistoryKind.ElementCompleted, "a500")], History(first)[..2]);
        Assert.Equal((HistoryKind.ElementCompleted, "ea"), History(first)[^1]);
        Assert.Contains(second.Effects, e => e is InstanceEnded);
        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.State.Incidents);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Cancel_cancels_the_job_of_a_waiting_service_task()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        var jobId = OpenJobId(h);

        var r = h.Cancel();

        Assert.Contains(new JobCancelled(jobId), r.Effects);
        Assert.Empty(h.OpenJobs);
        Assert.Contains((HistoryKind.ElementCancelled, "svc"), History(r));
    }

    [Fact]
    public void Cancel_resolves_the_incident_of_a_failed_job()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        h.FailJob("svc");
        var incidentId = h.OpenIncidents.Single().IncidentId;

        var r = h.Cancel();

        Assert.Contains(new IncidentResolved(incidentId), r.Effects);
        // The job was consumed when it failed; there is nothing to cancel.
        Assert.DoesNotContain(r.Effects, e => e is JobCancelled);
        Assert.Contains((HistoryKind.ElementCancelled, "svc"), History(r));
        Assert.Empty(h.State.Incidents);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Cancel_records_no_element_for_tokens_the_loop_guard_stopped()
    {
        var h = EngineHarness.FromProcessBody(BpmnXml.TwoLongChains());
        h.Start();

        var r = h.Cancel();

        Assert.Equal(2, r.Effects.Count(e => e is IncidentResolved));
        Assert.DoesNotContain(r.Effects, e => e is HistoryRecorded { Kind: HistoryKind.ElementCancelled });
        Assert.Empty(h.State.Incidents);
        Assert.Empty(h.State.Tokens);
        Assert.Equal(InstanceStatus.Cancelled, h.Status);
    }
}
