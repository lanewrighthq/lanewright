using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;

namespace Engine.Core.Tests.Execution;

/// <summary>Variables from outside are checked once, at the command boundary, before anything runs.</summary>
public class VariableValidationTests
{
    private const string Body = """
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
        <userTask id="t"/><sequenceFlow id="f2" sourceRef="t" targetRef="svc"/>
        <serviceTask id="svc" ext:type="work"/><sequenceFlow id="f3" sourceRef="svc" targetRef="t2"/>
        <userTask id="t2"/><sequenceFlow id="f4" sourceRef="t2" targetRef="e"/><endEvent id="e"/>
        """;

    // Containers nested this deep in all, the variables object counted.
    private static JsonObject Nested(int depth)
    {
        var root = new JsonObject();
        var current = root;
        for (var level = 2; level <= depth; level++)
        {
            var child = new JsonObject();
            current["n"] = child;
            current = child;
        }

        return root;
    }

    public static TheoryData<string, Func<JsonObject>, string> Invalid => new()
    {
        { "top-level duplicate key", () => JsonNode.Parse("""{"a":1,"a":2}""")!.AsObject(), "$" },
        { "nested duplicate key", () => JsonNode.Parse("""{"o":{"a":1,"a":2}}""")!.AsObject(), "$.o" },
        { "duplicate key in an array item", () => JsonNode.Parse("""{"list":[1,{"k":1,"k":2}]}""")!.AsObject(), "$.list[1]" },
        { "NaN", () => new JsonObject { ["x"] = double.NaN }, "$.x" },
        { "infinity in an array", () => new JsonObject { ["list"] = new JsonArray(1, double.PositiveInfinity) }, "$.list[1]" },
        { "negative infinite float", () => new JsonObject { ["o"] = new JsonObject { ["f"] = float.NegativeInfinity } }, "$.o.f" },
        { "too deep", () => Nested(ProcessExecutor.MaxVariableDepth + 1), "$" + string.Concat(Enumerable.Repeat(".n", ProcessExecutor.MaxVariableDepth)) },
    };

    private static void AssertInvalid(Action run, string path)
    {
        var ex = Assert.Throws<ExecutionException>(run);

        Assert.Equal(ExecutionErrorCode.InvalidVariables, ex.Code);
        Assert.Contains($"'{path}'", ex.Message, StringComparison.Ordinal);
    }

    private static EngineHarness AtTask()
    {
        var h = EngineHarness.FromProcessBody(Body);
        h.Start();
        return h;
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Start_rejects_invalid_variables(string _, Func<JsonObject> variables, string path)
    {
        var h = EngineHarness.FromProcessBody(Body);

        AssertInvalid(() => h.Start(variables()), path);

        Assert.Throws<InvalidOperationException>(() => h.State);
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Completing_a_task_rejects_invalid_variables(string _, Func<JsonObject> variables, string path)
    {
        var h = AtTask();
        var state = h.State;
        var before = InstanceStateSerializer.Serialize(state);

        AssertInvalid(() => h.CompleteTask("t", variables()), path);

        Assert.Same(state, h.State);
        Assert.Equal(before, InstanceStateSerializer.Serialize(state));
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Completing_a_job_rejects_invalid_variables(string _, Func<JsonObject> variables, string path)
    {
        var h = AtTask();
        h.CompleteTask("t");
        var state = h.State;

        AssertInvalid(() => h.CompleteJob("svc", variables()), path);

        Assert.Same(state, h.State);
        Assert.Single(h.OpenJobs);
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Setting_variables_rejects_invalid_variables(string _, Func<JsonObject> variables, string path)
    {
        var h = AtTask();
        var state = h.State;

        AssertInvalid(() => h.SetVariables(variables()), path);

        Assert.Same(state, h.State);
    }

    [Fact]
    public void A_nested_duplicate_key_can_no_longer_strand_an_instance()
    {
        // Leaving t reads o.a. A duplicate inside o used to pass this command and break every later one.
        var h = EngineHarness.FromProcessBody("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
            <userTask id="t"/>
            <sequenceFlow id="f2" sourceRef="t" targetRef="t2"><conditionExpression>o.a == 1</conditionExpression></sequenceFlow>
            <userTask id="t2"/><sequenceFlow id="f3" sourceRef="t2" targetRef="e"/><endEvent id="e"/>
            """);
        h.Start(new JsonObject { ["o"] = new JsonObject { ["a"] = 0 } });
        h.SetVariables(new JsonObject { ["unrelated"] = 1 });

        AssertInvalid(() => h.SetVariables(JsonNode.Parse("""{"o":{"a":1,"a":2}}""")!.AsObject()), "$.o");
        h.CompleteTask("t", new JsonObject { ["o"] = new JsonObject { ["a"] = 1 } });

        Assert.Equal<IEnumerable<string>>(["t2"], h.ActiveElementIds);
        Assert.Empty(h.OpenIncidents);
    }

    [Fact]
    public void After_a_rejected_completion_the_task_can_still_be_completed()
    {
        var h = AtTask();
        AssertInvalid(() => h.CompleteTask("t", JsonNode.Parse("""{"o":{"a":1,"a":2}}""")!.AsObject()), "$.o");

        h.CompleteTask("t", new JsonObject { ["o"] = new JsonObject { ["a"] = 1 } });

        Assert.Equal<IEnumerable<string>>(["svc"], h.ActiveElementIds);
        Assert.Equal(1, h.State.Variables["o"]!["a"]!.GetValue<int>());
    }

    [Fact]
    public void Variables_as_deep_as_the_limit_are_accepted()
    {
        var h = EngineHarness.FromProcessBody(Body);

        h.Start(Nested(ProcessExecutor.MaxVariableDepth));

        Assert.Equal<IEnumerable<string>>(["t"], h.ActiveElementIds);
        InstanceStateSerializer.Deserialize(InstanceStateSerializer.Serialize(h.State));
    }

    [Fact]
    public void Finite_numbers_and_ordinary_values_are_accepted()
    {
        var h = AtTask();

        h.SetVariables(new JsonObject
        {
            ["d"] = 1.5,
            ["f"] = 2.5f,
            ["m"] = 0.1m,
            ["s"] = "NaN",
            ["n"] = null,
            ["list"] = new JsonArray(1, "x", null, new JsonObject { ["k"] = true }),
        });

        Assert.Equal(1.5, h.State.Variables["d"]!.GetValue<double>());
    }

    [Fact]
    public void A_stale_job_command_ignores_its_variables()
    {
        var h = AtTask();
        h.CompleteTask("t");
        var jobId = Assert.Single(h.OpenJobs).JobId;
        h.CompleteJob("svc");
        var state = h.State;

        var r = h.Execute(new CompleteJob(jobId, new JsonObject { ["x"] = double.NaN }));

        Assert.False(r.Changed);
        Assert.Same(state, r.State);
    }

    [Fact]
    public void An_unknown_task_is_reported_before_its_variables()
    {
        var h = AtTask();

        var ex = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(
            new Guid("00000000-0000-0000-0000-00000000dead"), new JsonObject { ["x"] = double.NaN }, "u")));

        Assert.Equal(ExecutionErrorCode.TaskNotFound, ex.Code);
    }
}
