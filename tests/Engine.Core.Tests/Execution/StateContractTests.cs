using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Parsing;
using Engine.Core.Tests.Harness;
using Engine.Expressions;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Core.Tests.Execution;

/// <summary>What the runtime relies on in the state and the effects: pairing, format, start history, limits.</summary>
public class StateContractTests
{
    private const string Body = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        <userTask id="t"/><sequenceFlow id="f2" sourceRef="t" targetRef="svc"/>
        <serviceTask id="svc" ext:type="work"/><sequenceFlow id="f3" sourceRef="svc" targetRef="e"/><endEvent id="e"/>
        """;

    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    [Fact]
    public void A_token_on_an_element_the_definition_lacks_is_refused()
    {
        // The same process id, another version without the task the token waits on.
        var h = EngineHarness.FromProcessBody(Body);
        h.Start();
        var other = Parser.Parse(BpmnXml.Wrap(
            """<startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="e"/><endEvent id="e"/>""")).Definition!;
        var executor = new ProcessExecutor(new FakeTimeProvider(EngineHarness.StartTime), new SequentialIds(100));

        var ex = Assert.Throws<ArgumentException>(() => executor.Execute(other, h.State, new SetVariables(new() { ["a"] = 1 })));

        Assert.Equal("state", ex.ParamName);
        Assert.Contains("'t'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_state_has_a_schema_version()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start();

        var json = JsonNode.Parse(InstanceStateSerializer.Serialize(h.State))!;

        Assert.Equal(InstanceState.CurrentSchemaVersion, h.State.SchemaVersion);
        Assert.Equal(1, json["schemaVersion"]!.GetValue<int>());
    }

    [Fact]
    public void A_state_without_a_schema_version_is_version_one()
    {
        var state = InstanceStateSerializer.Deserialize("""{"instanceId":"00000000-0000-0000-0000-000000000000","definitionKey":"p"}"""u8);

        Assert.Equal(1, state.SchemaVersion);
    }

    [Theory]
    // A newer node may have added a member this one does not know: writing the state back would drop it.
    [InlineData("""{"instanceId":"00000000-0000-0000-0000-000000000000","definitionKey":"p","priority":3}""")]
    [InlineData("""{"instanceId":"00000000-0000-0000-0000-000000000000","definitionKey":"p","tokens":[{"id":"00000000-0000-0000-0000-000000000000","elementId":"s","lane":"x"}]}""")]
    [InlineData("""{"schemaVersion":2,"instanceId":"00000000-0000-0000-0000-000000000000","definitionKey":"p"}""")]
    public void A_state_this_version_cannot_fully_read_is_refused(string json) =>
        Assert.Throws<JsonException>(() => InstanceStateSerializer.Deserialize(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Variables_may_hold_any_member_names()
    {
        var state = InstanceStateSerializer.Deserialize(
            """{"instanceId":"00000000-0000-0000-0000-000000000000","definitionKey":"p","variables":{"priority":{"lane":1}}}"""u8);

        Assert.Equal(1, state.Variables["priority"]!["lane"]!.GetValue<int>());
    }

    [Fact]
    public void Instance_started_history_has_the_business_key_start_event_and_variables()
    {
        var h = EngineHarness.FromProcessBody(Body);
        var variables = new JsonObject { ["amount"] = 5, ["order"] = new JsonObject { ["id"] = 7 } };

        var r = h.Execute(new StartInstance(EngineHarness.InstanceId, "order-7", variables));

        var started = Assert.IsType<HistoryRecorded>(r.Effects[0]);
        Assert.Equal(HistoryKind.InstanceStarted, started.Kind);
        Assert.True(JsonNode.DeepEquals(
            new JsonObject { ["businessKey"] = "order-7", ["startEventId"] = "s", ["variables"] = variables.DeepClone() },
            started.Data));
        // The entry owns its copy.
        Assert.NotSame(variables, started.Data!["variables"]);
        Assert.NotSame(h.State.Variables, started.Data["variables"]);
        Assert.Null(variables.Parent);
    }

    [Fact]
    public void Instance_started_history_without_business_key_or_variables()
    {
        var h = EngineHarness.FromProcessBody(Body);

        var r = h.Start();

        Assert.True(JsonNode.DeepEquals(
            new JsonObject { ["businessKey"] = null, ["startEventId"] = "s", ["variables"] = new JsonObject() },
            ((HistoryRecorded)r.Effects[0]).Data));
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(ProcessExecutor.MaxErrorMessageLength, ProcessExecutor.MaxErrorMessageLength)]
    [InlineData(ProcessExecutor.MaxErrorMessageLength + 1, ProcessExecutor.MaxErrorMessageLength)]
    [InlineData(100_000, ProcessExecutor.MaxErrorMessageLength)]
    public void A_job_error_message_is_cut_to_the_limit(int length, int kept)
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start();
        h.CompleteTask("t");

        h.FailJob("svc", new string('x', length));

        var message = Assert.Single(h.State.Incidents).Message;
        Assert.Equal(kept, message.Length);
        Assert.Equal(message, h.OpenIncidents.Single().Message);
        Assert.Equal(length > kept, message.EndsWith('…'));
    }

    [Fact]
    public void Cutting_a_job_error_message_keeps_surrogate_pairs_whole()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start();
        h.CompleteTask("t");
        // The cut falls inside an emoji.
        var text = new string('x', ProcessExecutor.MaxErrorMessageLength - 2) + "😀😀";

        h.FailJob("svc", text);

        var message = Assert.Single(h.State.Incidents).Message;
        Assert.Equal(ProcessExecutor.MaxErrorMessageLength - 1, message.Length);
        Assert.False(char.IsHighSurrogate(message[^2]));
        // A lone surrogate anywhere would not survive UTF-8.
        Assert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(message)), message);
        InstanceStateSerializer.Serialize(h.State);
    }

    [Fact]
    public void The_harness_keeps_the_state_as_the_runtime_stores_it()
    {
        var h = EngineHarness.FromProcessBody(Body);

        var r = h.Start(new JsonObject { ["amount"] = 0.1m });

        Assert.True(h.RoundTripsState);
        Assert.NotSame(r.State, h.State);
        Assert.Equal(InstanceStateSerializer.Serialize(r.State), InstanceStateSerializer.Serialize(h.State));
        Assert.Equal(0.1m, h.State.Variables["amount"]!.GetValue<decimal>());
    }

    [Fact]
    public void A_stale_command_keeps_the_harness_state()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start();
        var state = h.State;

        var r = h.Execute(new FireTimer(new Guid("00000000-0000-0000-0000-00000000beef")));

        Assert.Same(state, r.State);
        Assert.Same(state, h.State);
    }

    [Fact]
    public void The_round_trip_can_be_turned_off()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.RoundTripsState = false;

        var r = h.Start();

        Assert.Same(r.State, h.State);
    }
}
