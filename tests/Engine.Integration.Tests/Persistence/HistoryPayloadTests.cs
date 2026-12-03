using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Persistence.Outbox;

namespace Engine.Integration.Tests.Persistence;

public class HistoryPayloadTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Payload_round_trips()
    {
        var instanceId = Guid.NewGuid();
        var (token, task, incident, job) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var activatedAt = new DateTimeOffset(2026, 1, 1, 14, 30, 0, TimeSpan.FromHours(3));
        EngineEffect[] effects =
        [
            new HistoryRecorded(HistoryKind.InstanceStarted, null, null, Now, null),
            new HistoryRecorded(HistoryKind.ElementActivated, "t", token, activatedAt, null),
            new JobScheduled(job, JobKind.Timer, "t", Now, null, 0),
            new UserTaskCreated(task, token, "t", "ali", ["hr", "it"], null, Now),
            new HistoryRecorded(HistoryKind.VariablesChanged, null, null, Now, new JsonObject { ["a"] = 1, ["n"] = null }),
            new UserTaskCompleted(task, "veli"),
            new IncidentRaised(incident, "x", null, "NoMatchingCondition", "no flow"),
            new IncidentResolved(incident),
            new InstanceEnded(InstanceStatus.Completed, Now),
        ];

        var entries = HistoryPayload.Read(HistoryPayload.Write(instanceId, 2, effects, Now.AddSeconds(1))!);

        Assert.All(entries, entry => Assert.Equal((instanceId, 2L), (entry.InstanceId, entry.InstanceVersion)));
        Assert.Equal(Enumerable.Range(0, 7), entries.Select(entry => entry.Ordinal));
        var later = Now.AddSeconds(1);
        Assert.Equal(
            [
                ("InstanceStarted", null, null, Now),
                ("ElementActivated", "t", token, activatedAt),
                ("UserTaskCreated", "t", token, Now),
                ("VariablesChanged", null, null, Now),
                ("UserTaskCompleted", null, null, later),
                ("IncidentRaised", "x", null, later),
                ("IncidentResolved", null, null, later),
            ],
            entries.Select(entry => (entry.Kind, entry.ElementId, entry.TokenId, entry.At)));
        Assert.All(entries, entry => Assert.Equal(TimeSpan.Zero, entry.At.Offset));
        Assert.Equal(
            [
                null,
                null,
                $$"""{"taskId":"{{task}}","assignee":"ali","candidateGroups":["hr","it"]}""",
                """{"a":1,"n":null}""",
                $$"""{"taskId":"{{task}}","completedBy":"veli"}""",
                $$"""{"incidentId":"{{incident}}","code":"NoMatchingCondition","message":"no flow"}""",
                $$"""{"incidentId":"{{incident}}"}""",
            ],
            entries.Select(entry => entry.DataJson is null ? null : JsonNode.Parse(entry.DataJson)!.ToJsonString()));
    }

    [Fact]
    public void Payload_has_the_documented_shape()
    {
        var instanceId = Guid.NewGuid();
        var token = Guid.NewGuid();

        var payload = HistoryPayload.Write(
            instanceId,
            2,
            [new HistoryRecorded(HistoryKind.ElementCompleted, "t", token, Now.ToOffset(TimeSpan.FromHours(3)), [])],
            Now);

        Assert.Equal(
            $$$"""{"instanceId":"{{{instanceId}}}","version":2,"events":[{"kind":"ElementCompleted","elementId":"t","tokenId":"{{{token}}}","at":"2026-01-01T12:00:00.0000000+00:00","data":{}}]}""",
            Encoding.UTF8.GetString(payload!));
    }

    [Fact]
    public void Effects_without_history_give_no_payload() =>
        Assert.Null(HistoryPayload.Write(Guid.NewGuid(), 2, [new JobCancelled(Guid.NewGuid())], default));

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"version":1,"events":[]}""")]
    [InlineData("""{"instanceId":"not-a-guid","version":1,"events":[]}""")]
    [InlineData("""{"instanceId":1,"version":1,"events":[]}""")]
    [InlineData("""{"instanceId":"0198c000-0000-7000-8000-000000000001","version":"1","events":[]}""")]
    [InlineData("""{"instanceId":"0198c000-0000-7000-8000-000000000001","version":1,"events":{}}""")]
    [InlineData("""{"instanceId":"0198c000-0000-7000-8000-000000000001","version":1,"events":[{"at":"2026-01-01T00:00:00Z"}]}""")]
    [InlineData("""{"instanceId":"0198c000-0000-7000-8000-000000000001","version":1,"events":[{"kind":"X","at":"yesterday"}]}""")]
    [InlineData("""{"instanceId":"0198c000-0000-7000-8000-000000000001","version":1,"events":[{"kind":"X","at":"2026-01-01T00:00:00Z","tokenId":"t"}]}""")]
    [InlineData("""{"instanceId":"0198c000-0000-7000-8000-000000000001","version":1,"events":[{"kind":"X","at":"2026-01-01T00:00:00Z","data":[]}]}""")]
    public void Unreadable_payload_is_refused(string payload)
    {
        var exception = Record.Exception(() => HistoryPayload.Read(Encoding.UTF8.GetBytes(payload)));

        Assert.True(exception is JsonException or FormatException, $"Unexpected: {exception}");
    }
}
