using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Core.Tests.Execution;

public class UserTaskTests
{
    private const string Body = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        <userTask id="t" ext:assignee="${initiator}" ext:candidateGroups="hr,it" ext:formKey="leave-form"/>
        <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
        """;

    private static readonly Guid UnknownTaskId = new("00000000-0000-0000-0000-00000000dead");

    private const string TwoTasksBody = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t1"/>
        <userTask id="t1"/><sequenceFlow id="f2" sourceRef="t1" targetRef="t2"/>
        <userTask id="t2"/><sequenceFlow id="f3" sourceRef="t2" targetRef="e"/><endEvent id="e"/>
        """;

    // s splits into t1 and t2.
    private const string ParallelTasksBody = """
        <startEvent id="s"/>
        <sequenceFlow id="f1" sourceRef="s" targetRef="t1"/><sequenceFlow id="f2" sourceRef="s" targetRef="t2"/>
        <userTask id="t1"/><userTask id="t2"/>
        <sequenceFlow id="f3" sourceRef="t1" targetRef="e"/><sequenceFlow id="f4" sourceRef="t2" targetRef="e"/>
        <endEvent id="e"/>
        """;

    private static JsonObject Initiator(JsonNode? value) => new() { ["initiator"] = value };

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    [Fact]
    public void Creates_task_with_evaluated_assignment()
    {
        var h = EngineHarness.FromProcessBody(Body);

        h.Start(new() { ["initiator"] = "ali" });

        var t = h.SingleOpenTask("t");
        Assert.Equal("ali", t.Assignee);
        Assert.Equal<IEnumerable<string>>(["hr", "it"], t.CandidateGroups);
        Assert.Equal("leave-form", t.FormKey);
        Assert.Equal<IEnumerable<string>>(["t"], h.ActiveElementIds);
    }

    [Fact]
    public void Entering_a_user_task_makes_the_token_wait_for_it()
    {
        var h = EngineHarness.FromProcessBody(Body);

        var r = h.Start(Initiator("ali"));

        var task = h.SingleOpenTask("t");
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal(token.Id, task.TokenId);
        Assert.Equal(EngineHarness.StartTime, task.CreatedAt);
        Assert.Equal((WaitKind.UserTask, (Guid?)task.TaskId), (token.Wait, token.WaitRefId));
        Assert.NotEqual(token.Id, task.TaskId);
        Assert.Equal(InstanceStatus.Active, h.Status);
        // The task was entered, not completed.
        Assert.Equal(
            [(HistoryKind.InstanceStarted, null), (HistoryKind.ElementActivated, "s"),
             (HistoryKind.ElementCompleted, "s"), (HistoryKind.ElementActivated, "t")],
            History(r));
    }

    [Fact]
    public void Task_without_assignment_has_no_assignee_or_groups()
    {
        var h = EngineHarness.FromProcessBody(TwoTasksBody);

        h.Start();

        var task = h.SingleOpenTask("t1");
        Assert.Null(task.Assignee);
        Assert.Empty(task.CandidateGroups);
        Assert.Null(task.FormKey);
    }

    [Fact]
    public void Candidate_groups_can_come_from_an_array_variable()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t" ext:candidateGroups="${groups}"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);

        h.Start(new JsonObject { ["groups"] = new JsonArray("finance", "audit") });

        Assert.Equal<IEnumerable<string>>(["finance", "audit"], h.SingleOpenTask("t").CandidateGroups);
    }

    [Fact]
    public void Completing_merges_variables_and_continues()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(new() { ["initiator"] = "ali" });

        h.CompleteTask("t", new() { ["approved"] = true });

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.True(h.State.Variables["approved"]!.GetValue<bool>());
        Assert.Equal("ali", h.State.Variables["initiator"]!.GetValue<string>());
    }

    [Fact]
    public void Completing_records_the_variables_then_the_completion_then_leaves()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator("ali"));
        var taskId = h.SingleOpenTask("t").TaskId;

        var r = h.CompleteTask("t", new() { ["approved"] = true }, by: "veli");

        var changed = Assert.IsType<HistoryRecorded>(r.Effects[0]);
        Assert.Equal((HistoryKind.VariablesChanged, "t"), (changed.Kind, changed.ElementId));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["approved"] = true }, changed.Data));
        Assert.Equal(new UserTaskCompleted(taskId, "veli"), r.Effects[1]);
        Assert.Equal(
            [(HistoryKind.VariablesChanged, "t"), (HistoryKind.ElementCompleted, "t"),
             (HistoryKind.ElementActivated, "e"), (HistoryKind.ElementCompleted, "e"),
             (HistoryKind.InstanceEnded, null)],
            History(r));
        Assert.Empty(h.OpenTasks);
    }

    [Fact]
    public void Completing_without_variables_records_no_change()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator("ali"));

        var r = h.CompleteTask("t");

        Assert.DoesNotContain(r.Effects, e => e is HistoryRecorded { Kind: HistoryKind.VariablesChanged });
        Assert.Equal(InstanceStatus.Completed, h.Status);
    }

    [Fact]
    public void Completing_a_task_leads_to_the_next_one()
    {
        var h = EngineHarness.FromProcessBody(TwoTasksBody);
        h.Start();
        var first = h.SingleOpenTask("t1").TaskId;

        h.CompleteTask("t1");

        var second = h.SingleOpenTask("t2");
        Assert.NotEqual(first, second.TaskId);
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.UserTask, (Guid?)second.TaskId, "f2"), (token.Wait, token.WaitRefId, token.ArrivedViaFlowId));
    }

    [Fact]
    public void Completing_one_of_two_tasks_keeps_the_other_open()
    {
        var h = EngineHarness.FromProcessBody(ParallelTasksBody);
        h.Start();

        h.CompleteTask("t2");

        Assert.Equal<IEnumerable<string>>(["t1"], h.ActiveElementIds);
        Assert.Equal("t1", Assert.Single(h.OpenTasks).ElementId);
        Assert.Equal(InstanceStatus.Active, h.Status);
    }

    [Fact]
    public void Conditions_after_a_task_see_the_variables_it_was_completed_with()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="e"><conditionExpression>approved</conditionExpression></sequenceFlow>
            <endEvent id="e"/>
            """);
        h.Start();

        h.CompleteTask("t", new() { ["approved"] = true });

        Assert.Equal(InstanceStatus.Completed, h.Status);
    }

    [Fact]
    public void Failing_to_leave_a_completed_task_keeps_it_completed_with_a_leave_incident()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="e"><conditionExpression>approved</conditionExpression></sequenceFlow>
            <endEvent id="e"/>
            """);
        h.Start();
        var taskId = h.SingleOpenTask("t").TaskId;

        var r = h.CompleteTask("t", new() { ["approved"] = false });

        Assert.Contains(r.Effects, e => e is UserTaskCompleted);
        Assert.DoesNotContain(r.Effects, e => e is HistoryRecorded { Kind: HistoryKind.ElementCompleted });
        var incident = Assert.Single(h.State.Incidents);
        Assert.Equal((IncidentCodes.NoOutgoingFlowTaken, IncidentResume.Leave), (incident.Code, incident.ResumeAt));
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Incident, (Guid?)incident.Id), (token.Wait, token.WaitRefId));
        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(taskId, null, "u")));
        Assert.Equal(ExecutionErrorCode.TaskNotFound, ex.Code);
    }

    [Fact]
    public void Completing_task_twice_throws_TaskNotFound()
    {
        // s -> t1 -> t2 -> e: the instance is still active once t1 is done.
        var h = EngineHarness.FromProcessBody(TwoTasksBody);
        h.Start();
        var id = h.SingleOpenTask("t1").TaskId;
        h.Execute(new CompleteUserTask(id, null, "u"));
        var stateAfterFirst = h.State;

        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(id, null, "u")));

        Assert.Equal(ExecutionErrorCode.TaskNotFound, ex.Code);
        Assert.Same(stateAfterFirst, h.State);
        Assert.Equal<IEnumerable<string>>(["t2"], h.ActiveElementIds);
    }

    [Fact]
    public void Completing_task_on_finished_instance_throws_InstanceNotActive()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator("ali"));
        var id = h.SingleOpenTask("t").TaskId;
        h.Execute(new CompleteUserTask(id, null, "u"));

        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(id, null, "u")));

        Assert.Equal(ExecutionErrorCode.InstanceNotActive, ex.Code);
    }

    [Fact]
    public void Unknown_task_on_active_instance_throws_TaskNotFound()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator("ali"));
        var state = h.State;
        var before = InstanceStateSerializer.Serialize(state);

        var ex = Assert.Throws<ExecutionException>(
            () => h.Execute(new CompleteUserTask(UnknownTaskId, new() { ["approved"] = true }, "u")));

        Assert.Equal(ExecutionErrorCode.TaskNotFound, ex.Code);
        Assert.Same(state, h.State);
        Assert.Equal(before, InstanceStateSerializer.Serialize(state));
    }

    [Fact]
    public void A_token_id_is_not_a_task_id()
    {
        var h = EngineHarness.FromProcessBody(TwoTasksBody);
        h.Start();
        var tokenId = Assert.Single(h.State.Tokens).Id;

        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(tokenId, null, "u")));

        Assert.Equal(ExecutionErrorCode.TaskNotFound, ex.Code);
    }

    [Theory]
    [InlineData("""ext:assignee="${initiator}" """, "assignee")]
    [InlineData("""ext:candidateGroups="${initiator}" """, "candidateGroups")]
    public void Assignment_error_raises_incident(string attribute, string named)
    {
        var h = EngineHarness.FromProcessBody($"""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t" {attribute}/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);

        var r = h.Start(Initiator(5));

        var raised = Assert.Single(h.OpenIncidents);
        Assert.Equal((IncidentCodes.AssignmentError, "t"), (raised.Code, raised.ElementId));
        Assert.Contains(named, raised.Message, StringComparison.Ordinal);
        Assert.Empty(h.OpenTasks);
        Assert.DoesNotContain(r.Effects, e => e is UserTaskCreated);
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Incident, (Guid?)raised.IncidentId, "t"), (token.Wait, token.WaitRefId, token.ElementId));
        Assert.Equal(IncidentResume.Enter, Assert.Single(h.State.Incidents).ResumeAt);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal((HistoryKind.ElementActivated, "t"), History(r)[^1]);
    }

    [Fact]
    public void An_assignment_error_stops_only_its_own_token()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="t1"/><sequenceFlow id="f2" sourceRef="s" targetRef="t2"/>
            <userTask id="t1" ext:assignee="${initiator}"/><userTask id="t2"/>
            <sequenceFlow id="f3" sourceRef="t1" targetRef="e"/><sequenceFlow id="f4" sourceRef="t2" targetRef="e"/>
            <endEvent id="e"/>
            """);

        h.Start(Initiator(5));

        Assert.Equal("t2", Assert.Single(h.OpenTasks).ElementId);
        Assert.Equal("t1", Assert.Single(h.OpenIncidents).ElementId);
    }

    [Fact]
    public void Cancel_cancels_open_tasks()
    {
        var h = EngineHarness.FromProcessBody(ParallelTasksBody);
        h.Start();
        var first = h.SingleOpenTask("t1").TaskId;
        var second = h.SingleOpenTask("t2").TaskId;

        var r = h.Cancel();

        Assert.Equal<IEnumerable<EngineEffect>>(
            [new UserTaskCancelled(first), new UserTaskCancelled(second)], r.Effects.Where(e => e is UserTaskCancelled));
        Assert.Equal(new InstanceEnded(InstanceStatus.Cancelled, EngineHarness.StartTime), r.Effects[^1]);
        Assert.Empty(h.OpenTasks);
        Assert.Equal(InstanceStatus.Cancelled, h.Status);
        Assert.Empty(h.State.Tokens);
        Assert.Empty(h.State.Scopes);
        Assert.Equal(
            [(HistoryKind.ElementCancelled, "t1"), (HistoryKind.ElementCancelled, "t2"),
             (HistoryKind.InstanceEnded, null)],
            History(r));
    }

    [Fact]
    public void Cancel_records_its_reason()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator("ali"));

        var r = h.Execute(new CancelInstance("duplicate request"));

        var ended = Assert.Single(r.Effects.OfType<HistoryRecorded>(), e => e.Kind == HistoryKind.InstanceEnded);
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["reason"] = "duplicate request" }, ended.Data));
    }

    [Fact]
    public void Cancel_removes_a_token_that_has_an_incident()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator(5));
        var incidentId = h.OpenIncidents.Single().IncidentId;

        var r = h.Cancel();

        Assert.Equal(InstanceStatus.Cancelled, h.Status);
        Assert.Empty(h.State.Tokens);
        Assert.Contains(new IncidentResolved(incidentId), r.Effects);
        Assert.Empty(h.State.Incidents);
    }

    [Fact]
    public void A_cancelled_instance_takes_no_more_commands()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start(Initiator("ali"));
        var taskId = h.SingleOpenTask("t").TaskId;
        h.Cancel();

        var again = Assert.Throws<ExecutionException>(() => h.Cancel());
        var complete = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(taskId, null, "u")));

        Assert.Equal(ExecutionErrorCode.InstanceNotActive, again.Code);
        Assert.Equal(ExecutionErrorCode.InstanceNotActive, complete.Code);
    }

    [Fact]
    public void SetVariables_merges_shallow()
    {
        var h = EngineHarness.FromProcessBody(TwoTasksBody);
        h.Start(new JsonObject { ["a"] = 1, ["b"] = 1 });

        var r = h.SetVariables(new JsonObject { ["b"] = 2 });

        Assert.True(JsonNode.DeepEquals(new JsonObject { ["a"] = 1, ["b"] = 2 }, h.State.Variables));
        var history = Assert.IsType<HistoryRecorded>(Assert.Single(r.Effects));
        Assert.Equal((HistoryKind.VariablesChanged, (string?)null), (history.Kind, history.ElementId));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["b"] = 2 }, history.Data));
    }

    [Fact]
    public void SetVariables_replaces_nested_values_and_moves_nothing()
    {
        var h = EngineHarness.FromProcessBody(TwoTasksBody);
        h.Start(new JsonObject { ["order"] = new JsonObject { ["id"] = 1, ["total"] = 5 } });
        var taskId = h.SingleOpenTask("t1").TaskId;
        var incoming = new JsonObject { ["order"] = new JsonObject { ["id"] = 2 } };

        h.SetVariables(incoming);

        Assert.True(JsonNode.DeepEquals(
            new JsonObject { ["order"] = new JsonObject { ["id"] = 2 } }, h.State.Variables));
        Assert.Same(incoming, incoming["order"]!.Parent);
        Assert.Equal(taskId, h.SingleOpenTask("t1").TaskId);
        Assert.Equal<IEnumerable<string>>(["t1"], h.ActiveElementIds);
    }

    [Fact]
    public void Setting_no_variables_changes_nothing()
    {
        var h = EngineHarness.FromProcessBody(TwoTasksBody);
        h.Start();

        var r = h.SetVariables([]);

        Assert.False(r.Changed);
    }

    [Fact]
    public void Input_state_is_not_mutated_by_completing_a_task()
    {
        // Completing t splits into two new tasks, so the run changes tokens, variables and creates ids.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="t1"/><sequenceFlow id="f3" sourceRef="t" targetRef="t2"/>
            <userTask id="t1"/><userTask id="t2"/>
            <sequenceFlow id="f4" sourceRef="t1" targetRef="e"/><sequenceFlow id="f5" sourceRef="t2" targetRef="e"/>
            <endEvent id="e"/>
            """);
        h.Start(new JsonObject { ["order"] = new JsonObject { ["total"] = 5 } });
        var input = h.State;
        var before = InstanceStateSerializer.Serialize(input);
        var command = new CompleteUserTask(
            h.SingleOpenTask("t").TaskId, new JsonObject { ["order"] = new JsonObject { ["total"] = 9 } }, "u");

        // Two independent executors that give out the same ids.
        ExecutionResult Complete() => new ProcessExecutor(
            new FakeTimeProvider(EngineHarness.StartTime), new SequentialIds(100)).Execute(h.Definition, input, command);
        var first = Complete();
        var second = Complete();

        Assert.Equal(before, InstanceStateSerializer.Serialize(input));
        Assert.NotSame(input, first.State);
        Assert.NotSame(first.State, second.State);
        Assert.Equal(
            Encoding.UTF8.GetString(InstanceStateSerializer.Serialize(first.State)),
            Encoding.UTF8.GetString(InstanceStateSerializer.Serialize(second.State)));
        Assert.Equal<IEnumerable<string>>(Describe(first), Describe(second));
        Assert.Equal<IEnumerable<string>>(["t1", "t2"], first.State.Tokens.Select(t => t.ElementId));
    }

    // Effects as text: their records compare lists and JSON by reference.
    private static IEnumerable<string> Describe(ExecutionResult result) =>
        result.Effects.Select(e => $"{e.GetType().Name} {JsonSerializer.Serialize(e, e.GetType())}");
}
