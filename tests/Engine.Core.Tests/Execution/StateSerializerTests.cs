using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Timers;

namespace Engine.Core.Tests.Execution;

public class StateSerializerTests
{
    private static readonly Guid RootScopeId = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid TaskTokenId = new("00000000-0000-0000-0000-000000000002");
    private static readonly Guid ChildScopeId = new("00000000-0000-0000-0000-000000000003");
    private static readonly Guid JobId = new("00000000-0000-0000-0000-000000000004");

    // Every field set, every collection non-empty.
    private static InstanceState Sample() => new()
    {
        InstanceId = new Guid("00000000-0000-0000-0000-0000000000aa"),
        DefinitionKey = "purchase",
        BusinessKey = "order-7",
        Status = InstanceStatus.Active,
        Variables = new JsonObject
        {
            ["rate"] = 0.1m,
            ["amount"] = 1500,
            ["approved"] = true,
            ["note"] = null,
            ["customer"] = new JsonObject { ["name"] = "Ali", ["tags"] = new JsonArray("a", 2, false) },
        },
        Scopes =
        [
            new ScopeInstance { Id = RootScopeId },
            new ScopeInstance { Id = ChildScopeId, ElementId = "sp", ParentTokenId = TaskTokenId },
        ],
        Tokens =
        [
            new Token
            {
                Id = TaskTokenId,
                ElementId = "approve",
                ScopeInstanceId = RootScopeId,
                ArrivedViaFlowId = "f1",
                Wait = WaitKind.UserTask,
                WaitRefId = new Guid("00000000-0000-0000-0000-000000000005"),
                BoundariesScheduled = true,
                Boundaries = [new BoundaryTimerRef(JobId, "remind", 2)
                {
                    DueAt = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.FromHours(3)),
                    Cycle = new TimerCycle(
                        new DateTimeOffset(2025, 1, 31, 0, 0, 0, TimeSpan.FromHours(3)),
                        new IsoDuration(1, 2, 3, TimeSpan.FromMinutes(90)),
                        7),
                },
                    new BoundaryTimerRef(JobId, "expire", null)],
            },
            new Token { Id = Guid.Empty, ElementId = "join", ScopeInstanceId = ChildScopeId, Wait = WaitKind.Join },
        ],
        Incidents = [new IncidentRecord(new Guid("00000000-0000-0000-0000-000000000006"), TaskTokenId, "approve", JobId, "JobFailed", "smtp down", IncidentResume.Leave)],
        JoinArrivals = new() { [$"{ChildScopeId:N}/join"] = new() { ["a"] = 2, ["b"] = 0 } },
    };

    private static JsonNode? Json(byte[] utf8) => JsonNode.Parse(utf8);

    [Fact]
    public void State_roundtrips_through_serializer()
    {
        var bytes = InstanceStateSerializer.Serialize(Sample());

        var back = InstanceStateSerializer.Deserialize(bytes);

        Assert.True(
            JsonNode.DeepEquals(Json(bytes), Json(InstanceStateSerializer.Serialize(back))),
            Encoding.UTF8.GetString(bytes));
        Assert.Equal(0.1m, back.Variables["rate"]!.GetValue<decimal>());
        Assert.True(JsonNode.DeepEquals(Sample().Variables, back.Variables));
        var token = back.Tokens[0];
        Assert.Equal((TaskTokenId, "approve", RootScopeId, "f1", WaitKind.UserTask),
                     (token.Id, token.ElementId, token.ScopeInstanceId, token.ArrivedViaFlowId, token.Wait));
        Assert.Equal(Sample().Tokens[0].WaitRefId, token.WaitRefId);
        Assert.Equal(Sample().Tokens[0].Boundaries, token.Boundaries);
        Assert.True(token.BoundariesScheduled);
        Assert.False(back.Tokens[1].BoundariesScheduled);
        Assert.Equal((ChildScopeId, "sp", TaskTokenId),
                     (back.Scopes[1].Id, back.Scopes[1].ElementId, back.Scopes[1].ParentTokenId));
        Assert.Equal(Sample().Incidents, back.Incidents);
        Assert.Equal(2, back.JoinArrivals[$"{ChildScopeId:N}/join"]["a"]);
        Assert.Equal(("purchase", "order-7", InstanceStatus.Active), (back.DefinitionKey, back.BusinessKey, back.Status));
    }

    [Fact]
    public void Json_is_camel_case_with_enums_as_strings()
    {
        var json = Json(InstanceStateSerializer.Serialize(Sample()))!;

        Assert.Equal("Active", json["status"]!.GetValue<string>());
        Assert.Equal("UserTask", json["tokens"]![0]!["wait"]!.GetValue<string>());
        Assert.Equal("f1", json["tokens"]![0]!["arrivedViaFlowId"]!.GetValue<string>());
        Assert.Equal("Leave", json["incidents"]![0]!["resumeAt"]!.GetValue<string>());
        Assert.Equal("remind", json["tokens"]![0]!["boundaries"]![0]!["boundaryId"]!.GetValue<string>());
        // Keys that are data, not property names, are kept as they are.
        Assert.NotNull(json["joinArrivals"]![$"{ChildScopeId:N}/join"]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"instanceId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"instanceId":"00000000-0000-0000-0000-000000000000","definitionKey":"p","variables":null}""")]
    public void Incomplete_json_is_rejected(string json)
    {
        Assert.Throws<JsonException>(() => InstanceStateSerializer.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void DeepClone_copies_everything()
    {
        var original = Sample();

        var clone = original.DeepClone();

        Assert.True(JsonNode.DeepEquals(
            Json(InstanceStateSerializer.Serialize(original)), Json(InstanceStateSerializer.Serialize(clone))));
    }

    [Fact]
    public void DeepClone_shares_nothing_that_can_change()
    {
        var original = Sample();
        var before = InstanceStateSerializer.Serialize(original);

        var clone = original.DeepClone();
        clone.Status = InstanceStatus.Completed;
        clone.Variables["customer"]!["name"] = "Veli";
        clone.Variables.Remove("rate");
        clone.Tokens[0].ElementId = "elsewhere";
        clone.Tokens[0].Boundaries.Clear();
        clone.Tokens.RemoveAt(1);
        clone.Scopes[1].ParentTokenId = null;
        clone.Scopes.Clear();
        clone.Incidents.Clear();
        clone.JoinArrivals[$"{ChildScopeId:N}/join"]["a"] = 9;
        clone.JoinArrivals.Clear();

        Assert.True(JsonNode.DeepEquals(Json(before), Json(InstanceStateSerializer.Serialize(original))));
    }
}
