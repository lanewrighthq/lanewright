using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Execution;

/// <summary>History pairs per token: each activation of an element by a token ends in one completion or cancellation by it.</summary>
public class HistoryTests
{
    private const string SvcBody = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="svc"/>
        <serviceTask id="svc" ext:type="send-email"/>
        <sequenceFlow id="f2" sourceRef="svc" targetRef="e"/><endEvent id="e"/>
        """;

    private static List<(HistoryKind Kind, Guid? TokenId)> Of(EngineHarness h, string elementId) =>
        [.. h.AllEffects.OfType<HistoryRecorded>().Where(e => e.ElementId == elementId).Select(e => (e.Kind, e.TokenId))];

    // Every element entry ends once per token, except for tokens still on the element.
    private static void AssertPairedPerToken(EngineHarness h)
    {
        var open = new Dictionary<(Guid, string), int>();
        foreach (var entry in h.AllEffects.OfType<HistoryRecorded>().Where(e => e.ElementId is not null && e.Kind != HistoryKind.VariablesChanged))
        {
            var key = (entry.TokenId!.Value, entry.ElementId!);
            var count = open.GetValueOrDefault(key) + (entry.Kind == HistoryKind.ElementActivated ? 1 : -1);
            Assert.InRange(count, 0, 1);
            open[key] = count;
        }

        var stillOn = h.State.Tokens.Select(t => (t.Id, t.ElementId)).ToHashSet();
        Assert.All(open.Where(entry => entry.Value == 1), entry => Assert.Contains(entry.Key, stillOn));
    }

    [Fact]
    public void A_retried_service_task_is_activated_and_completed_once_by_the_same_token()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();
        h.FailJob("svc");
        h.RetryIncident("svc");

        h.CompleteJob("svc");

        var tokenId = h.AllEffects.OfType<HistoryRecorded>().First(e => e.ElementId == "svc").TokenId;
        Assert.NotNull(tokenId);
        Assert.Equal([(HistoryKind.ElementActivated, tokenId), (HistoryKind.ElementCompleted, tokenId)], Of(h, "svc"));
        AssertPairedPerToken(h);
    }

    [Fact]
    public void A_retried_assignment_or_gateway_is_activated_once()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
            <exclusiveGateway id="x"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="t"><conditionExpression>go</conditionExpression></sequenceFlow>
            <userTask id="t" ext:assignee="${who}"/><sequenceFlow id="f3" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start(new JsonObject { ["go"] = false, ["who"] = 5 });
        h.SetVariables(new JsonObject { ["go"] = true });
        h.RetryIncident("x");
        h.SetVariables(new JsonObject { ["who"] = "ali" });

        h.RetryIncident("t");
        h.CompleteTask("t");

        Assert.Equal(2, Of(h, "x").Count);
        Assert.Equal([HistoryKind.ElementActivated, HistoryKind.ElementCompleted], Of(h, "t").Select(e => e.Kind));
        Assert.Equal(InstanceStatus.Completed, h.Status);
        AssertPairedPerToken(h);
    }

    [Fact]
    public void Element_entries_carry_their_token_and_instance_entries_none()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);

        var r = h.Start();

        var history = r.Effects.OfType<HistoryRecorded>().ToList();
        var token = Assert.Single(h.State.Tokens);
        Assert.Null(history[0].TokenId);
        Assert.All(history.Skip(1), e => Assert.Equal(token.Id, e.TokenId));

        var last = h.CompleteJob("svc", new JsonObject { ["sent"] = true });

        var changed = Assert.Single(last.Effects.OfType<HistoryRecorded>(), e => e.Kind == HistoryKind.VariablesChanged);
        Assert.Equal(("svc", (Guid?)token.Id), (changed.ElementId, changed.TokenId));
        Assert.Null(last.Effects.OfType<HistoryRecorded>().Single(e => e.Kind == HistoryKind.InstanceEnded).TokenId);
    }

    [Fact]
    public void Variables_set_from_outside_belong_to_no_token()
    {
        var h = EngineHarness.FromProcessBody(SvcBody);
        h.Start();

        var r = h.SetVariables(new JsonObject { ["a"] = 1 });

        var changed = Assert.IsType<HistoryRecorded>(Assert.Single(r.Effects));
        Assert.Equal((null, null), (changed.ElementId, changed.TokenId));
    }

    [Fact]
    public void Tokens_at_a_join_pair_by_id()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/>
            <sequenceFlow id="s_a" sourceRef="s" targetRef="a"/><sequenceFlow id="s_a2" sourceRef="s" targetRef="a2"/><sequenceFlow id="s_b" sourceRef="s" targetRef="b"/>
            <userTask id="a"/><userTask id="a2"/><userTask id="b"/>
            <sequenceFlow id="a_m" sourceRef="a" targetRef="m"/><sequenceFlow id="a2_m" sourceRef="a2" targetRef="m"/>
            <exclusiveGateway id="m"/><sequenceFlow id="fm" sourceRef="m" targetRef="join"/>
            <sequenceFlow id="fb" sourceRef="b" targetRef="join"/>
            <parallelGateway id="join"/><sequenceFlow id="j_after" sourceRef="join" targetRef="after"/>
            <userTask id="after"/><sequenceFlow id="after_e" sourceRef="after" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start();
        var aToken = Assert.Single(h.State.Tokens, t => t.ElementId == "a").Id;
        var a2Token = Assert.Single(h.State.Tokens, t => t.ElementId == "a2").Id;
        var bToken = Assert.Single(h.State.Tokens, t => t.ElementId == "b").Id;

        h.CompleteTask("a");
        h.CompleteTask("a2");
        h.CompleteTask("b");

        Assert.Equal(
            [(HistoryKind.ElementActivated, aToken), (HistoryKind.ElementActivated, a2Token), (HistoryKind.ElementActivated, bToken),
             (HistoryKind.ElementCompleted, aToken), (HistoryKind.ElementCompleted, bToken)],
            Of(h, "join"));
        AssertPairedPerToken(h);
    }

    [Fact]
    public void Scenarios_pair_per_token()
    {
        var h = EngineHarness.FromFixture("bpmnjs-purchase-order.bpmn");
        h.Start(new JsonObject { ["amount"] = 20000 });
        h.CompleteTask("request");
        h.CompleteTask("managerApproval");

        h.Advance(TimeSpan.FromDays(2));

        Assert.Equal(InstanceStatus.Terminated, h.Status);
        AssertPairedPerToken(h);
    }
}
