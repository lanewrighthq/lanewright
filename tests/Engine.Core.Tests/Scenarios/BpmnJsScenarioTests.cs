using System.Xml.Linq;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Scenarios;

/// <summary>Whole processes as bpmn.io saves them (collaboration, lanes and diagram included), run to the end.</summary>
public class BpmnJsScenarioTests
{
    private const string LeaveRequest = "bpmnjs-leave-request.bpmn";
    private const string PurchaseOrder = "bpmnjs-purchase-order.bpmn";

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    // A purchase of this amount whose request has been filled in (R18: no variables with the completion).
    private static EngineHarness RequestedPurchase(int amount)
    {
        var h = EngineHarness.FromFixture(PurchaseOrder);
        h.Start(new() { ["amount"] = amount });
        h.CompleteTask("request");
        return h;
    }

    [Fact]
    public void Leave_request_approved_path()
    {
        var h = EngineHarness.FromFixture(LeaveRequest);

        h.Start(new() { ["manager"] = "ali" });

        var task = h.SingleOpenTask("managerApproval");
        Assert.Equal("ali", task.Assignee);
        Assert.Equal<IEnumerable<string>>(["hr"], task.CandidateGroups);
        Assert.Equal("leave-approval", task.FormKey);
        Assert.Equal<IEnumerable<string>>(["managerApproval"], h.ActiveElementIds);

        h.CompleteTask("managerApproval", new() { ["approved"] = true });

        var job = Assert.Single(h.OpenJobs);
        Assert.Equal((JobKind.Service, "notify", "send-email", 3), (job.Kind, job.ElementId, job.HandlerType, job.Retries));
        Assert.Empty(h.OpenTasks);
        Assert.Equal<IEnumerable<string>>(["notify"], h.ActiveElementIds);
        Assert.Equal(InstanceStatus.Active, h.Status);

        var last = h.CompleteJob("notify");

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Contains(new InstanceEnded(InstanceStatus.Completed, EngineHarness.StartTime), last.Effects);
        Assert.Contains((HistoryKind.ElementCompleted, "done"), History(last));
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.ActiveElementIds);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Leave_request_rejected_path()
    {
        var h = EngineHarness.FromFixture(LeaveRequest);
        h.Start(new() { ["manager"] = "ali" });

        var last = h.CompleteTask("managerApproval", new() { ["approved"] = false });

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Contains((HistoryKind.ElementCompleted, "rejected"), History(last));
        Assert.DoesNotContain(h.AllEffects, e => e is JobScheduled);
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.OpenTasks);
        Assert.Empty(h.ActiveElementIds);
        Assert.Empty(h.OpenIncidents);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(10000)] // the condition is "more than 10000"
    public void Purchase_small_amount_skips_approvals(int amount)
    {
        var h = RequestedPurchase(amount);

        var job = Assert.Single(h.OpenJobs);
        Assert.Equal((JobKind.Service, "createPo", "erp.create-po"), (job.Kind, job.ElementId, job.HandlerType));
        Assert.Empty(h.OpenTasks);
        Assert.Equal<IEnumerable<string>>(["createPo"], h.ActiveElementIds);
        Assert.Equal(["request"], h.AllEffects.OfType<UserTaskCreated>().Select(t => t.ElementId));

        h.CompleteJob("createPo");

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Purchase_big_amount_needs_both_approvals()
    {
        var h = RequestedPurchase(20000);

        Assert.Equal<IEnumerable<string>>(["financeApproval", "managerApproval"], h.ActiveElementIds);
        Assert.Equal<IEnumerable<string>>(
            ["financeApproval", "managerApproval"], h.OpenTasks.Select(t => t.ElementId).Order(StringComparer.Ordinal));
        // One expiry timer for each approval.
        Assert.Equal<IEnumerable<string>>(
            ["financeExpiry", "managerExpiry"], h.OpenJobs.Select(j => j.ElementId).Order(StringComparer.Ordinal));
        Assert.All(h.OpenJobs, j => Assert.Equal(
            (JobKind.Timer, EngineHarness.StartTime.AddDays(2)), (j.Kind, j.DueAt)));
        var financeTimer = Assert.Single(h.OpenJobs, j => j.ElementId == "financeExpiry").JobId;

        var first = h.CompleteTask("financeApproval");

        Assert.Contains(new JobCancelled(financeTimer), first.Effects);
        Assert.Equal<IEnumerable<string>>(["join", "managerApproval"], h.ActiveElementIds);
        Assert.DoesNotContain(h.OpenJobs, j => j.Kind == JobKind.Service);

        h.CompleteTask("managerApproval");

        var job = Assert.Single(h.OpenJobs);
        Assert.Equal((JobKind.Service, "createPo", "erp.create-po"), (job.Kind, job.ElementId, job.HandlerType));
        Assert.Equal<IEnumerable<string>>(["createPo"], h.ActiveElementIds);
        Assert.Empty(h.OpenTasks);

        // Once both approved, no expiry can fire.
        h.Advance(TimeSpan.FromDays(3));
        Assert.Equal<IEnumerable<string>>(["createPo"], h.ActiveElementIds);

        h.CompleteJob("createPo");

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.State.JoinArrivals);
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void Purchase_approval_expires_after_two_days()
    {
        var h = RequestedPurchase(20000);
        var financeTask = h.SingleOpenTask("financeApproval").TaskId;
        var managerTask = h.SingleOpenTask("managerApproval").TaskId;
        h.CompleteTask("managerApproval");
        Assert.Equal<IEnumerable<string>>(["financeApproval", "join"], h.ActiveElementIds);

        h.Advance(TimeSpan.FromDays(2) - TimeSpan.FromSeconds(1));
        Assert.Equal(InstanceStatus.Active, h.Status);

        h.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(InstanceStatus.Terminated, h.Status);
        Assert.Contains(new UserTaskCancelled(financeTask), h.AllEffects);
        Assert.DoesNotContain(new UserTaskCancelled(managerTask), h.AllEffects);
        Assert.Equal(
            new InstanceEnded(InstanceStatus.Terminated, EngineHarness.StartTime.AddDays(2)), h.Last.Effects[^1]);
        // The expiry interrupts the approval; the terminate end then cancels the token waiting at the join (R46).
        Assert.Equal(
            [(HistoryKind.ElementCancelled, "financeApproval"), (HistoryKind.ElementActivated, "financeExpiry"),
             (HistoryKind.ElementCompleted, "financeExpiry"), (HistoryKind.ElementActivated, "expired"),
             (HistoryKind.ElementCompleted, "expired"), (HistoryKind.ElementCancelled, "join"),
             (HistoryKind.InstanceEnded, null)],
            History(h.Last));
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.OpenTasks);
        Assert.Empty(h.ActiveElementIds);
        Assert.Empty(h.State.JoinArrivals);
        Assert.Empty(h.OpenIncidents);
        Assert.DoesNotContain(h.AllEffects, e => e is JobScheduled { ElementId: "createPo" });
    }

    [Fact]
    public void Purchase_with_no_approvals_expires_and_cancels_the_other_one()
    {
        var h = RequestedPurchase(20000);
        var financeTask = h.SingleOpenTask("financeApproval").TaskId;
        var managerTask = h.SingleOpenTask("managerApproval").TaskId;
        var managerTimer = Assert.Single(h.OpenJobs, j => j.ElementId == "managerExpiry").JobId;

        h.Advance(TimeSpan.FromDays(2));

        Assert.Equal(InstanceStatus.Terminated, h.Status);
        Assert.Contains(new UserTaskCancelled(financeTask), h.AllEffects);
        Assert.Contains(new UserTaskCancelled(managerTask), h.AllEffects);
        // The terminate end also cancels the other approval's timer, which therefore never fires.
        Assert.Contains(new JobCancelled(managerTimer), h.AllEffects);
        Assert.DoesNotContain(h.AllEffects, e => e is HistoryRecorded { ElementId: "managerExpiry" });
        Assert.Empty(h.OpenJobs);
        Assert.Empty(h.OpenTasks);
    }

    // The fixtures stand for what the modeler saves, so every node, flow and lane is drawn in the diagram.
    [Theory]
    [InlineData(LeaveRequest)]
    [InlineData(PurchaseOrder)]
    public void Every_lane_node_and_flow_of_a_fixture_is_drawn(string file)
    {
        XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
        XNamespace di = "http://www.omg.org/spec/BPMN/20100524/DI";
        var document = XDocument.Parse(Fixtures.Read(file));
        var process = Assert.Single(document.Root!.Elements(bpmn + "process"));
        var definition = EngineHarness.FromFixture(file).Definition;

        var shapes = document.Descendants(di + "BPMNShape").Select(e => (string)e.Attribute("bpmnElement")!).ToHashSet();
        var edges = document.Descendants(di + "BPMNEdge").Select(e => (string)e.Attribute("bpmnElement")!).ToHashSet();
        var lanes = process.Descendants(bpmn + "lane").Select(e => (string)e.Attribute("id")!).ToList();

        Assert.Equal("false", (string?)process.Attribute("isExecutable"));
        Assert.Equal(2, lanes.Count);
        Assert.All(lanes, id => Assert.Contains(id, shapes));
        Assert.All(definition.Nodes.Keys, id => Assert.Contains(id, shapes));
        Assert.All(definition.Flows.Keys, id => Assert.Contains(id, edges));
    }
}
