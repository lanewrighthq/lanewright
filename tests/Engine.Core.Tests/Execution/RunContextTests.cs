using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Model;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Execution;

/// <summary>The hooks behaviors and command handlers build on, run on hand-built states.</summary>
public class RunContextTests
{
    private static readonly Guid RootId = new("00000000-0000-0000-0000-0000000000f1");
    private static readonly Guid TokenId = new("00000000-0000-0000-0000-0000000000f2");
    private static readonly Guid Job1 = new("00000000-0000-0000-0000-0000000000f3");
    private static readonly Guid Job2 = new("00000000-0000-0000-0000-0000000000f4");

    // s -(f: go)-> e
    private static readonly ProcessDefinition Definition = EngineHarness.FromProcessBody("""
        <startEvent id="s"/>
        <sequenceFlow id="f" sourceRef="s" targetRef="e"><conditionExpression>go</conditionExpression></sequenceFlow>
        <endEvent id="e"/>
        """).Definition;

    // One token on s in the root scope.
    private static (RunContext Ctx, Token Token) AtStart(bool go, params BoundaryTimerRef[] boundaries)
    {
        var token = new Token { Id = TokenId, ElementId = "s", ScopeInstanceId = RootId, Boundaries = [.. boundaries] };
        var state = new InstanceState
        {
            DefinitionKey = "p",
            Variables = new JsonObject { ["go"] = go },
            Scopes = [new ScopeInstance { Id = RootId }],
            Tokens = [token],
        };
        return (new RunContext(Definition, state, EngineHarness.StartTime, new SequentialIds()), token);
    }

    private static IReadOnlyList<EngineEffect> Effects(RunContext ctx) => ctx.ToResult().Effects;

    private static Token Token(string elementId) => new() { Id = TokenId, ElementId = elementId, ScopeInstanceId = RootId };

    [Fact]
    public void Leaving_cancels_and_clears_boundary_timers()
    {
        var (ctx, token) = AtStart(true, new BoundaryTimerRef(Job1, "b1", null), new BoundaryTimerRef(Job2, "b2", 2));

        ctx.Leave(token);

        Assert.Equal("e", token.ElementId);
        Assert.Empty(token.Boundaries);
        Assert.Equal<IEnumerable<EngineEffect>>(
            [new JobCancelled(Job1), new JobCancelled(Job2)], Effects(ctx).Where(e => e is JobCancelled));
    }

    [Fact]
    public void Leave_that_raises_an_incident_keeps_boundary_timers()
    {
        var (ctx, token) = AtStart(false, new BoundaryTimerRef(Job1, "b1", null));

        ctx.Leave(token);

        Assert.Equal("s", token.ElementId);
        Assert.Equal([new BoundaryTimerRef(Job1, "b1", null)], token.Boundaries);
        Assert.DoesNotContain(Effects(ctx), e => e is JobCancelled);
        var incident = Assert.Single(ctx.State.Incidents);
        Assert.Equal((IncidentCodes.NoOutgoingFlowTaken, IncidentResume.Leave), (incident.Code, incident.ResumeAt));
    }

    [Fact]
    public void Removing_a_token_does_not_complete_its_scope()
    {
        var (ctx, token) = AtStart(true);

        ctx.RemoveToken(token);

        Assert.Empty(ctx.State.Tokens);
        Assert.Single(ctx.State.Scopes);
        Assert.Equal(InstanceStatus.Active, ctx.State.Status);
        Assert.Empty(Effects(ctx));

        ctx.CompleteScopeIfEmpty(RootId);

        Assert.Empty(ctx.State.Scopes);
        Assert.Equal(InstanceStatus.Completed, ctx.State.Status);
        Assert.Equal(new InstanceEnded(InstanceStatus.Completed, EngineHarness.StartTime), Effects(ctx)[^1]);
    }

    [Fact]
    public void A_scope_with_tokens_does_not_complete()
    {
        var (ctx, _) = AtStart(true);

        ctx.CompleteScopeIfEmpty(RootId);

        Assert.Single(ctx.State.Scopes);
        Assert.Equal(InstanceStatus.Active, ctx.State.Status);
        Assert.Empty(Effects(ctx));
    }

    [Fact]
    public void Completing_an_unknown_scope_is_a_programming_error()
    {
        var (ctx, token) = AtStart(true);
        var unknown = new Guid("00000000-0000-0000-0000-00000000dead");

        var ex = Assert.Throws<InvalidOperationException>(() => ctx.CompleteScopeIfEmpty(unknown));

        Assert.Contains(unknown.ToString(), ex.Message, StringComparison.Ordinal);
        Assert.Single(ctx.State.Scopes);
        Assert.Equal(InstanceStatus.Active, ctx.State.Status);
        Assert.Contains(token, ctx.State.Tokens);
        Assert.Empty(Effects(ctx));
    }

    [Theory]
    [InlineData(WaitKind.UserTask)]
    [InlineData(WaitKind.Incident)]
    [InlineData(WaitKind.Join)]
    public void Entering_again_a_token_that_waits_is_a_programming_error(WaitKind wait)
    {
        var (ctx, token) = AtStart(true);
        RunContext.WaitFor(token, wait, wait == WaitKind.Join ? null : Job1);

        var ex = Assert.Throws<InvalidOperationException>(() => ctx.EnterAgain(token, entered: true));

        Assert.Contains(token.Id.ToString(), ex.Message, StringComparison.Ordinal);
        ctx.Run();
        Assert.Empty(Effects(ctx));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_token_that_waits_for_nothing_enters_again(bool entered)
    {
        var (ctx, token) = AtStart(true);

        ctx.EnterAgain(token, entered);
        ctx.Run();

        // Only a token that never entered gets an activation; either way the node runs and the token leaves it.
        var history = Effects(ctx).OfType<HistoryRecorded>().Select(h => (h.Kind, h.ElementId, h.TokenId)).ToList();
        Assert.Equal(!entered, history.Contains((HistoryKind.ElementActivated, "s", TokenId)));
        Assert.Contains((HistoryKind.ElementCompleted, "s", TokenId), history);
        Assert.Empty(ctx.State.Tokens);
    }

    [Fact]
    public void Completing_a_child_scope_nobody_waits_for_is_a_programming_error()
    {
        var (ctx, _) = AtStart(true);
        var child = new ScopeInstance { Id = Job1, ElementId = "sp", ParentTokenId = Job2 };
        ctx.State.Scopes.Add(child);

        var ex = Assert.Throws<InvalidOperationException>(() => ctx.CompleteScopeIfEmpty(child.Id));

        Assert.Contains(child.Id.ToString(), ex.Message, StringComparison.Ordinal);
        Assert.Equal(InstanceStatus.Active, ctx.State.Status);
    }

    [Theory]
    [InlineData(ProcessExecutor.MaxTokensPerInstance - 1, false)] // the split ends exactly at the limit
    [InlineData(ProcessExecutor.MaxTokensPerInstance, true)]
    public void A_split_may_not_pass_the_token_limit(int tokens, bool refused)
    {
        // s -> e1, s -> e2: leaving s adds one token.
        var definition = EngineHarness.FromProcessBody("""
            <startEvent id="s"/>
            <sequenceFlow id="f1" sourceRef="s" targetRef="e1"/><sequenceFlow id="f2" sourceRef="s" targetRef="e2"/>
            <endEvent id="e1"/><endEvent id="e2"/>
            """).Definition;
        var token = new Token { Id = TokenId, ElementId = "s", ScopeInstanceId = RootId };
        var state = new InstanceState { DefinitionKey = "p", Scopes = [new ScopeInstance { Id = RootId }], Tokens = [token] };
        for (var i = 1; i < tokens; i++)
        {
            state.Tokens.Add(new Token { Id = Guid.NewGuid(), ElementId = "e1", ScopeInstanceId = RootId, Wait = WaitKind.Job });
        }

        var ctx = new RunContext(definition, state, EngineHarness.StartTime, new SequentialIds(5000));

        ctx.Leave(token);

        Assert.Equal(refused ? tokens : tokens + 1, state.Tokens.Count);
        Assert.Equal(refused ? "s" : "e1", token.ElementId);
        Assert.Equal(refused, state.Incidents.Any(i => i.Code == IncidentCodes.TokenLimitExceeded));
    }

    [Fact]
    public void A_removed_token_that_is_queued_does_not_enter_its_node()
    {
        var (ctx, _) = AtStart(true);
        var queued = ctx.AddToken("e", RootId, "f");

        ctx.RemoveToken(queued);
        ctx.Run();

        Assert.Empty(Effects(ctx));
        Assert.Equal(["s"], ctx.State.Tokens.Select(t => t.ElementId));
    }

    [Fact]
    public void Merging_variables_overwrites_top_level_keys_with_copies()
    {
        var (ctx, _) = AtStart(true);
        ctx.State.Variables["kept"] = 1;
        var incoming = new JsonObject { ["go"] = false, ["order"] = new JsonObject { ["id"] = 7 } };

        ctx.MergeVariables(incoming, Token("t"));

        Assert.True(JsonNode.DeepEquals(
            new JsonObject { ["go"] = false, ["kept"] = 1, ["order"] = new JsonObject { ["id"] = 7 } },
            ctx.State.Variables));
        Assert.NotSame(incoming["order"], ctx.State.Variables["order"]);
        Assert.Same(incoming, incoming["order"]!.Parent);
        var history = Assert.IsType<HistoryRecorded>(Assert.Single(Effects(ctx)));
        Assert.Equal((HistoryKind.VariablesChanged, "t", (Guid?)TokenId), (history.Kind, history.ElementId, history.TokenId));
        Assert.True(JsonNode.DeepEquals(incoming, history.Data));
        Assert.NotSame(incoming, history.Data);
        Assert.Null(history.Data!.Parent);
    }

    [Fact]
    public void Merging_nothing_records_nothing()
    {
        var (ctx, _) = AtStart(true);

        ctx.MergeVariables(null, Token("t"));
        ctx.MergeVariables([], Token("t"));

        Assert.Empty(Effects(ctx));
        Assert.Equal(["go"], ctx.State.Variables.Select(v => v.Key));
    }

    [Fact]
    public void Conditions_see_the_current_variables()
    {
        var (ctx, token) = AtStart(false);

        ctx.MergeVariables(new JsonObject { ["go"] = true }, null);
        ctx.Leave(token);

        Assert.Equal("e", token.ElementId);
    }

    [Fact]
    public void Evaluation_follows_a_replaced_variables_object()
    {
        var (ctx, _) = AtStart(false);
        _ = ctx.Evaluation;

        ctx.State.Variables = new JsonObject { ["go"] = true };

        Assert.Same(ctx.State.Variables, ctx.Evaluation.Variables);
        Assert.Equal(EngineHarness.StartTime, ctx.Evaluation.Now);
    }
}
