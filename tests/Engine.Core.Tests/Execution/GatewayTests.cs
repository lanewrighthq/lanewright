using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Execution;

public class GatewayTests
{
    // x -> high (amount > 1000), -> low (amount < 1000), default -> dflt.
    private const string ExclusiveBody = """
        <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
        <exclusiveGateway id="x" default="f_dflt"/>
        <sequenceFlow id="f_high" sourceRef="x" targetRef="high"><conditionExpression>${amount &gt; 1000}</conditionExpression></sequenceFlow>
        <sequenceFlow id="f_low" sourceRef="x" targetRef="low"><conditionExpression>${amount &lt; 1000}</conditionExpression></sequenceFlow>
        <sequenceFlow id="f_dflt" sourceRef="x" targetRef="dflt"/>
        <userTask id="high"/><userTask id="low"/><userTask id="dflt"/>
        <sequenceFlow id="h_e" sourceRef="high" targetRef="e"/><sequenceFlow id="l_e" sourceRef="low" targetRef="e"/>
        <sequenceFlow id="d_e" sourceRef="dflt" targetRef="e"/><endEvent id="e"/>
        """;

    // x -> high (the given condition), and nothing else.
    private static string SingleConditionBody(string condition) => $"""
        <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
        <exclusiveGateway id="x"/>
        <sequenceFlow id="f_high" sourceRef="x" targetRef="high"><conditionExpression>{condition}</conditionExpression></sequenceFlow>
        <userTask id="high"/><sequenceFlow id="h_e" sourceRef="high" targetRef="e"/><endEvent id="e"/>
        """;

    private const string ForkJoinBody = """
        <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/>
        <parallelGateway id="fork"/>
        <sequenceFlow id="fork_a" sourceRef="fork" targetRef="a"/><sequenceFlow id="fork_b" sourceRef="fork" targetRef="b"/>
        <userTask id="a"/><userTask id="b"/>
        <sequenceFlow id="a_join" sourceRef="a" targetRef="join"/><sequenceFlow id="b_join" sourceRef="b" targetRef="join"/>
        <parallelGateway id="join"/><sequenceFlow id="join_e" sourceRef="join" targetRef="e"/><endEvent id="e"/>
        """;

    private const string JoinBody = """
        <startEvent id="s"/>
        <sequenceFlow id="s_a" sourceRef="s" targetRef="a"/><sequenceFlow id="s_a2" sourceRef="s" targetRef="a2"/><sequenceFlow id="s_b" sourceRef="s" targetRef="b"/>
        <userTask id="a"/><userTask id="a2"/><userTask id="b"/>
        <sequenceFlow id="a_m" sourceRef="a" targetRef="m"/><sequenceFlow id="a2_m" sourceRef="a2" targetRef="m"/>
        <exclusiveGateway id="m"/><sequenceFlow id="fm" sourceRef="m" targetRef="join"/>
        <sequenceFlow id="fb" sourceRef="b" targetRef="join"/>
        <parallelGateway id="join"/><sequenceFlow id="j_after" sourceRef="join" targetRef="after"/>
        <userTask id="after"/><sequenceFlow id="after_e" sourceRef="after" targetRef="e"/><endEvent id="e"/>
        """;

    private static JsonObject Amount(int amount) => new() { ["amount"] = amount };

    private static string JoinKey(EngineHarness h, string gatewayId) => $"{h.State.Scopes[0].Id:N}/{gatewayId}";

    private static List<(HistoryKind Kind, string? ElementId)> History(ExecutionResult result) =>
        [.. result.Effects.OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId))];

    [Theory]
    [InlineData(1500, "high")]
    [InlineData(500, "low")]
    [InlineData(1000, "dflt")]
    public void Exclusive_takes_first_true_else_default(int amount, string expected)
    {
        var h = EngineHarness.FromProcessBody(ExclusiveBody);

        var r = h.Start(Amount(amount));

        Assert.Equal<IEnumerable<string>>([expected], h.ActiveElementIds);
        Assert.Equal(
            [(HistoryKind.ElementActivated, "x"), (HistoryKind.ElementCompleted, "x"), (HistoryKind.ElementActivated, expected)],
            History(r)[3..]);
        Assert.Equal($"f_{expected}", Assert.Single(h.State.Tokens).ArrivedViaFlowId);
    }

    [Fact]
    public void Exclusive_takes_only_the_first_flow_that_holds()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
            <exclusiveGateway id="x" default="f3"/>
            <sequenceFlow id="f1" sourceRef="x" targetRef="t1"><conditionExpression>amount &gt; 1</conditionExpression></sequenceFlow>
            <sequenceFlow id="f2" sourceRef="x" targetRef="t2"><conditionExpression>amount &gt; 0</conditionExpression></sequenceFlow>
            <sequenceFlow id="f3" sourceRef="x" targetRef="t3"/>
            <userTask id="t1"/><userTask id="t2"/><userTask id="t3"/>
            <sequenceFlow id="t1_e" sourceRef="t1" targetRef="e"/><sequenceFlow id="t2_e" sourceRef="t2" targetRef="e"/>
            <sequenceFlow id="t3_e" sourceRef="t3" targetRef="e"/><endEvent id="e"/>
            """);

        h.Start(Amount(5));

        Assert.Equal<IEnumerable<string>>(["t1"], h.ActiveElementIds);
    }

    [Fact]
    public void Exclusive_counts_a_flow_without_condition_as_true_but_the_default_only_last()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
            <exclusiveGateway id="x" default="f1"/>
            <sequenceFlow id="f1" sourceRef="x" targetRef="t1"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="t2"><conditionExpression>amount &gt; 100</conditionExpression></sequenceFlow>
            <sequenceFlow id="f3" sourceRef="x" targetRef="t3"/>
            <userTask id="t1"/><userTask id="t2"/><userTask id="t3"/>
            <sequenceFlow id="t1_e" sourceRef="t1" targetRef="e"/><sequenceFlow id="t2_e" sourceRef="t2" targetRef="e"/>
            <sequenceFlow id="t3_e" sourceRef="t3" targetRef="e"/><endEvent id="e"/>
            """);

        h.Start(Amount(5));

        Assert.Equal<IEnumerable<string>>(["t3"], h.ActiveElementIds);
    }

    [Fact]
    public void Exclusive_merge_passes_every_token_through()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/>
            <sequenceFlow id="s_a" sourceRef="s" targetRef="a"/><sequenceFlow id="s_b" sourceRef="s" targetRef="b"/>
            <userTask id="a"/><userTask id="b"/>
            <sequenceFlow id="a_m" sourceRef="a" targetRef="m"/><sequenceFlow id="b_m" sourceRef="b" targetRef="m"/>
            <exclusiveGateway id="m"/><sequenceFlow id="m_after" sourceRef="m" targetRef="after"/>
            <userTask id="after"/><sequenceFlow id="after_e" sourceRef="after" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start();

        h.CompleteTask("a");
        h.CompleteTask("b");

        Assert.Equal<IEnumerable<string>>(["after", "after"], h.ActiveElementIds);
    }

    [Fact]
    public void Exclusive_no_match_no_default_raises_incident_then_retry_after_fix()
    {
        var h = EngineHarness.FromProcessBody(SingleConditionBody("${amount &gt; 1000}"));

        h.Start(Amount(5));

        var incident = Assert.Single(h.OpenIncidents);
        Assert.Equal((IncidentCodes.NoMatchingCondition, "x"), (incident.Code, incident.ElementId));
        Assert.Equal(IncidentResume.Enter, Assert.Single(h.State.Incidents).ResumeAt);
        Assert.Equal(WaitKind.Incident, Assert.Single(h.State.Tokens).Wait);

        h.SetVariables(Amount(2000));
        var r = h.RetryIncident("x");

        Assert.Equal<IEnumerable<string>>(["high"], h.ActiveElementIds);
        Assert.Single(h.OpenTasks, t => t.ElementId == "high");
        Assert.Empty(h.OpenIncidents);
        // The token had activated x already: the retry chooses again without a second activation (R50).
        Assert.Equal((HistoryKind.ElementCompleted, "x"), History(r)[0]);
    }

    [Fact]
    public void Retrying_before_the_fix_raises_a_new_incident()
    {
        var h = EngineHarness.FromProcessBody(SingleConditionBody("${amount &gt; 1000}"));
        h.Start(Amount(5));
        var first = h.OpenIncidents.Single().IncidentId;

        h.RetryIncident("x");

        var second = Assert.Single(h.OpenIncidents);
        Assert.NotEqual(first, second.IncidentId);
        Assert.Equal(IncidentCodes.NoMatchingCondition, second.Code);
        Assert.Single(h.State.Incidents);
    }

    [Theory]
    [InlineData("${amount &gt; \"abc\"}")]
    [InlineData("${missing &gt; 1}")]
    [InlineData("${amount}")]
    public void Gateway_condition_type_error_raises_incident(string condition)
    {
        var h = EngineHarness.FromProcessBody(SingleConditionBody(condition));

        var r = h.Start(Amount(5));

        var incident = Assert.Single(h.OpenIncidents);
        Assert.Equal((IncidentCodes.ConditionError, "x"), (incident.Code, incident.ElementId));
        Assert.Contains("f_high", incident.Message, StringComparison.Ordinal);
        Assert.Equal(IncidentResume.Enter, Assert.Single(h.State.Incidents).ResumeAt);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal((HistoryKind.ElementActivated, "x"), History(r)[^1]);
    }

    [Fact]
    public void A_condition_error_stops_the_gateway_even_if_a_later_flow_would_hold()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
            <exclusiveGateway id="x" default="f2"/>
            <sequenceFlow id="f1" sourceRef="x" targetRef="t1"><conditionExpression>missing &gt; 1</conditionExpression></sequenceFlow>
            <sequenceFlow id="f2" sourceRef="x" targetRef="t2"/>
            <userTask id="t1"/><userTask id="t2"/>
            <sequenceFlow id="t1_e" sourceRef="t1" targetRef="e"/><sequenceFlow id="t2_e" sourceRef="t2" targetRef="e"/>
            <endEvent id="e"/>
            """);

        h.Start();

        Assert.Equal(IncidentCodes.ConditionError, Assert.Single(h.OpenIncidents).Code);
        Assert.Empty(h.OpenTasks);

        h.SetVariables(new JsonObject { ["missing"] = 5 });
        h.RetryIncident("x");

        Assert.Equal<IEnumerable<string>>(["t1"], h.ActiveElementIds);
    }

    [Fact]
    public void Parallel_fork_and_join()
    {
        var h = EngineHarness.FromProcessBody(ForkJoinBody);

        var r = h.Start();

        Assert.Equal<IEnumerable<string>>(["a", "b"], h.ActiveElementIds);
        // The branches start in the order of the flows in the document.
        Assert.Equal<IEnumerable<string?>>(
            ["s", "fork", "a", "b"],
            r.Effects.OfType<HistoryRecorded>().Where(e => e.Kind == HistoryKind.ElementActivated).Select(e => e.ElementId));

        h.CompleteTask("a");

        Assert.Equal<IEnumerable<string>>(["b", "join"], h.ActiveElementIds);
        var waiting = Assert.Single(h.State.Tokens, t => t.ElementId == "join");
        Assert.Equal((WaitKind.Join, (Guid?)null, "a_join"), (waiting.Wait, waiting.WaitRefId, waiting.ArrivedViaFlowId));
        Assert.Equal(1, h.State.JoinArrivals[JoinKey(h, "join")]["a_join"]);

        var last = h.CompleteTask("b");

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.State.JoinArrivals);
        Assert.Single(last.Effects, e => e is InstanceEnded);
        // Each token that entered the join completes it: first the one that waited, then the one that fires.
        Assert.Equal(
            [(HistoryKind.ElementCompleted, "b"), (HistoryKind.ElementActivated, "join"),
             (HistoryKind.ElementCompleted, "join"), (HistoryKind.ElementCompleted, "join"),
             (HistoryKind.ElementActivated, "e"), (HistoryKind.ElementCompleted, "e"), (HistoryKind.InstanceEnded, null)],
            History(last));
        AssertJoinHistoryPairs(h, "join");
    }

    // Over the whole run, the join was completed exactly as often as it was entered, minus the tokens still there.
    private static void AssertJoinHistoryPairs(EngineHarness h, string joinId)
    {
        var history = h.AllEffects.OfType<HistoryRecorded>().Where(e => e.ElementId == joinId).ToList();
        Assert.Equal(
            history.Count(e => e.Kind == HistoryKind.ElementActivated),
            history.Count(e => e.Kind == HistoryKind.ElementCompleted) + h.State.Tokens.Count(t => t.ElementId == joinId));
    }

    [Fact]
    public void Join_waits_for_one_token_per_incoming_flow()
    {
        var h = EngineHarness.FromProcessBody(JoinBody);
        h.Start();

        h.CompleteTask("a");
        h.CompleteTask("a2"); // two tokens reach the join on the same flow (fm)

        Assert.Equal<IEnumerable<string>>(["b", "join", "join"], h.ActiveElementIds);
        Assert.Equal(2, h.State.JoinArrivals[JoinKey(h, "join")]["fm"]);

        var last = h.CompleteTask("b");

        Assert.Equal<IEnumerable<string>>(["after", "join"], h.ActiveElementIds); // one firing; the extra token waits
        // b's token enters and fires the join; the first token that waited by fm completes it and goes, then b's
        // token completes it on its way out. The second fm token stays.
        Assert.Equal(
            [(HistoryKind.ElementCompleted, "b"), (HistoryKind.ElementActivated, "join"),
             (HistoryKind.ElementCompleted, "join"), (HistoryKind.ElementCompleted, "join"),
             (HistoryKind.ElementActivated, "after")],
            History(last));
        Assert.Equal(
            [HistoryKind.ElementActivated, HistoryKind.ElementActivated, HistoryKind.ElementActivated,
             HistoryKind.ElementCompleted, HistoryKind.ElementCompleted],
            h.AllEffects.OfType<HistoryRecorded>().Where(e => e.ElementId == "join").Select(e => e.Kind));
        Assert.Single(h.OpenTasks, t => t.ElementId == "after");
        Assert.Equal(1, h.State.JoinArrivals[JoinKey(h, "join")]["fm"]);
        Assert.False(h.State.JoinArrivals[JoinKey(h, "join")].ContainsKey("fb"));
        Assert.Equal("fm", Assert.Single(h.State.Tokens, t => t.ElementId == "join").ArrivedViaFlowId);
    }

    [Fact]
    public void The_token_whose_arrival_fires_the_join_continues_out()
    {
        var h = EngineHarness.FromProcessBody(ForkJoinBody.Replace(
            """<sequenceFlow id="join_e" sourceRef="join" targetRef="e"/>""",
            """<sequenceFlow id="join_t" sourceRef="join" targetRef="t"/><userTask id="t"/><sequenceFlow id="t_e" sourceRef="t" targetRef="e"/>""",
            StringComparison.Ordinal));
        h.Start();
        var aToken = Assert.Single(h.State.Tokens, t => t.ElementId == "a").Id;
        var bToken = Assert.Single(h.State.Tokens, t => t.ElementId == "b").Id;

        h.CompleteTask("a");
        h.CompleteTask("b");

        var continued = Assert.Single(h.State.Tokens);
        Assert.Equal((bToken, "t", "join_t"), (continued.Id, continued.ElementId, continued.ArrivedViaFlowId));
        Assert.NotEqual(aToken, continued.Id);
        AssertJoinHistoryPairs(h, "join");
    }

    [Fact]
    public void A_join_whose_tokens_are_the_last_in_the_scope_does_not_complete_it_early()
    {
        // Both branches of the fork go straight to the join, so the join runs on the only tokens there are.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/>
            <parallelGateway id="fork"/>
            <sequenceFlow id="f1" sourceRef="fork" targetRef="join"/><sequenceFlow id="f2" sourceRef="fork" targetRef="join"/>
            <parallelGateway id="join"/><sequenceFlow id="f3" sourceRef="join" targetRef="t"/>
            <userTask id="t"/><sequenceFlow id="f4" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);

        var r = h.Start();

        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal<IEnumerable<string>>(["t"], h.ActiveElementIds);
        Assert.Single(h.State.Scopes);
        Assert.Empty(h.State.JoinArrivals);
        Assert.DoesNotContain(r.Effects, e => e is InstanceEnded);
        Assert.Equal(
            [(HistoryKind.InstanceStarted, null), (HistoryKind.ElementActivated, "s"), (HistoryKind.ElementCompleted, "s"),
             (HistoryKind.ElementActivated, "fork"), (HistoryKind.ElementCompleted, "fork"),
             (HistoryKind.ElementActivated, "join"), (HistoryKind.ElementActivated, "join"),
             (HistoryKind.ElementCompleted, "join"), (HistoryKind.ElementCompleted, "join"),
             (HistoryKind.ElementActivated, "t")],
            History(r));
    }

    [Fact]
    public void A_parallel_gateway_with_one_incoming_flow_forks_at_once()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/>
            <parallelGateway id="fork"/>
            <sequenceFlow id="f1" sourceRef="fork" targetRef="e1"/><sequenceFlow id="f2" sourceRef="fork" targetRef="e2"/>
            <sequenceFlow id="f3" sourceRef="fork" targetRef="e3"/>
            <endEvent id="e1"/><endEvent id="e2"/><endEvent id="e3"/>
            """);

        var r = h.Start();

        Assert.Equal(InstanceStatus.Completed, h.Status);
        Assert.Empty(h.State.JoinArrivals);
        Assert.Equal<IEnumerable<string?>>(
            ["s", "fork", "e1", "e2", "e3"],
            r.Effects.OfType<HistoryRecorded>().Where(e => e.Kind == HistoryKind.ElementActivated).Select(e => e.ElementId));
    }

    [Fact]
    public void A_join_in_a_loop_keeps_no_empty_entries()
    {
        // Each round, m -> fork -> (a, b) -> join -> x; x loops back to m while round < 3.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="m"/>
            <exclusiveGateway id="m"/><sequenceFlow id="m_fork" sourceRef="m" targetRef="fork"/>
            <parallelGateway id="fork"/>
            <sequenceFlow id="fork_a" sourceRef="fork" targetRef="a"/><sequenceFlow id="fork_b" sourceRef="fork" targetRef="b"/>
            <userTask id="a"/><userTask id="b"/>
            <sequenceFlow id="a_join" sourceRef="a" targetRef="join"/><sequenceFlow id="b_join" sourceRef="b" targetRef="join"/>
            <parallelGateway id="join"/><sequenceFlow id="join_x" sourceRef="join" targetRef="x"/>
            <exclusiveGateway id="x" default="x_e"/>
            <sequenceFlow id="x_m" sourceRef="x" targetRef="m"><conditionExpression>round &lt; 3</conditionExpression></sequenceFlow>
            <sequenceFlow id="x_e" sourceRef="x" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start(new JsonObject { ["round"] = 1 });

        for (var round = 1; round <= 3; round++)
        {
            h.CompleteTask("a", new() { ["round"] = round });
            Assert.Single(h.State.JoinArrivals);
            h.CompleteTask("b");
            Assert.Empty(h.State.JoinArrivals);
        }

        Assert.Equal(InstanceStatus.Completed, h.Status);
    }

    [Fact]
    public void Cancel_cancels_a_token_waiting_at_a_join()
    {
        var h = EngineHarness.FromProcessBody(ForkJoinBody);
        h.Start();
        h.CompleteTask("a");

        var r = h.Cancel();

        Assert.Contains((HistoryKind.ElementCancelled, "join"), History(r));
        Assert.Empty(h.State.JoinArrivals);
        Assert.Empty(h.State.Tokens);
        Assert.Equal(InstanceStatus.Cancelled, h.Status);
    }

    [Fact]
    public void Cancelling_one_join_token_takes_back_its_arrival()
    {
        var h = EngineHarness.FromProcessBody(JoinBody);
        h.Start();
        h.CompleteTask("a");
        h.CompleteTask("a2");
        var state = h.State.DeepClone();
        var ctx = new RunContext(h.Definition, state, EngineHarness.StartTime, new SequentialIds(100));
        var key = JoinKey(h, "join");

        ctx.CancelToken(state.Tokens.First(t => t.ElementId == "join"));

        Assert.Equal(1, state.JoinArrivals[key]["fm"]);
        ctx.CancelToken(state.Tokens.Single(t => t.ElementId == "join"));
        Assert.False(state.JoinArrivals.ContainsKey(key));
    }

    [Fact]
    public void Loop_without_wait_state_raises_incident()
    {
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
            <exclusiveGateway id="x"/><sequenceFlow id="f1" sourceRef="x" targetRef="x2"/>
            <exclusiveGateway id="x2"/><sequenceFlow id="f2" sourceRef="x2" targetRef="x"/>
            """);

        var r = h.Start();

        Assert.Equal("LoopLimitExceeded", h.OpenIncidents.Single().Code);
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.Equal(
            ProcessExecutor.MaxNodeEntriesPerCommand,
            r.Effects.OfType<HistoryRecorded>().Count(e => e.Kind == HistoryKind.ElementActivated));
        var token = Assert.Single(h.State.Tokens);
        Assert.Equal((WaitKind.Incident, IncidentResume.Enter), (token.Wait, Assert.Single(h.State.Incidents).ResumeAt));
    }

    [Fact]
    public void A_looping_fork_gives_every_queued_token_its_own_incident()
    {
        // Each pass through the fork adds a token; none of them ever waits.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="m"/>
            <exclusiveGateway id="m"/><sequenceFlow id="m_fork" sourceRef="m" targetRef="fork"/>
            <parallelGateway id="fork"/>
            <sequenceFlow id="f1" sourceRef="fork" targetRef="x"/><sequenceFlow id="f2" sourceRef="fork" targetRef="x"/>
            <exclusiveGateway id="x"/><sequenceFlow id="f3" sourceRef="x" targetRef="m"/>
            """);

        h.Start();

        Assert.Equal(h.State.Tokens.Count, h.OpenIncidents.Count);
        Assert.True(h.State.Tokens.Count > 1);
        Assert.All(h.OpenIncidents, i => Assert.Equal(IncidentCodes.LoopLimitExceeded, i.Code));
        Assert.All(h.State.Tokens, t => Assert.Equal(WaitKind.Incident, t.Wait));
        Assert.Equal(InstanceStatus.Active, h.Status);
    }

    // m -> fork; the fork's 499 flows all lead back to m.
    private static string ForkInALoop(int flows) => """
        <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="m"/>
        <exclusiveGateway id="m"/><sequenceFlow id="m_fork" sourceRef="m" targetRef="fork"/>
        <parallelGateway id="fork"/>
        """ + string.Concat(Enumerable.Range(1, flows).Select(i =>
        $"""<sequenceFlow id="back{i}" sourceRef="fork" targetRef="m"/>"""));

    [Fact]
    public void A_fork_in_a_loop_stops_at_the_token_limit()
    {
        var h = EngineHarness.FromProcessBody(ForkInALoop(499));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var r = h.Start();

        var started = clock.Elapsed;
        Assert.True(h.State.Tokens.Count <= ProcessExecutor.MaxTokensPerInstance, $"{h.State.Tokens.Count} tokens");
        Assert.Equal(h.State.Tokens.Count, h.State.Incidents.Count);
        Assert.All(h.State.Tokens, t => Assert.Equal(WaitKind.Incident, t.Wait));
        Assert.Contains(h.State.Incidents, i => i is { Code: IncidentCodes.TokenLimitExceeded, ElementId: "fork", ResumeAt: IncidentResume.Leave });
        Assert.Equal(InstanceStatus.Active, h.Status);
        Assert.True(r.Effects.Count < 10 * ProcessExecutor.MaxTokensPerInstance, $"{r.Effects.Count} effects");

        clock.Restart();
        h.Cancel();

        Assert.Equal(InstanceStatus.Cancelled, h.Status);
        Assert.Empty(h.State.Incidents);
        Assert.True(started < TimeSpan.FromSeconds(2), $"start took {started}");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"cancel took {clock.Elapsed}");
    }

    [Fact]
    public void A_split_that_would_pass_the_token_limit_creates_no_tokens()
    {
        // The fork's split would go past the limit; the token stays on the fork, waiting.
        var h = EngineHarness.FromProcessBody(ForkInALoop(ProcessExecutor.MaxTokensPerInstance + 1));

        var r = h.Start();

        var token = Assert.Single(h.State.Tokens);
        Assert.Equal(("fork", WaitKind.Incident), (token.ElementId, token.Wait));
        var incident = Assert.Single(h.State.Incidents);
        Assert.Equal((IncidentCodes.TokenLimitExceeded, IncidentResume.Leave), (incident.Code, incident.ResumeAt));
        Assert.Contains($"{ProcessExecutor.MaxTokensPerInstance}", incident.Message, StringComparison.Ordinal);
        // The fork was entered but not left.
        Assert.Equal((HistoryKind.ElementActivated, "fork"), History(r)[^1]);

        // Retrying tries the split again, with the same result.
        h.RetryIncident("fork");

        Assert.Single(h.State.Tokens);
        Assert.Equal(IncidentCodes.TokenLimitExceeded, Assert.Single(h.OpenIncidents).Code);
    }
}
