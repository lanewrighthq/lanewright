using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Engine.Core.Execution;

namespace Engine.Persistence.Outbox;

/// <summary>One event of an instance's history, as the outbox carries it.</summary>
/// <param name="InstanceVersion">The version the command that recorded the event stored.</param>
/// <param name="Ordinal">The place of the event among those of its command, from 0.</param>
/// <param name="Kind">A <see cref="HistoryKind"/>, or one of the runtime's own: <c>UserTaskCreated</c>,
/// <c>UserTaskCompleted</c>, <c>IncidentRaised</c>, <c>IncidentResolved</c>.</param>
/// <param name="At">With offset zero.</param>
/// <param name="DataJson">The details as a JSON object, or <c>null</c> if the event has none.</param>
public sealed record HistoryEntry(
    Guid InstanceId,
    long InstanceVersion,
    int Ordinal,
    string Kind,
    string? ElementId,
    Guid? TokenId,
    DateTimeOffset At,
    string? DataJson);

/// <summary>
/// The history of one command as one outbox row: the <see cref="HistoryRecorded"/> effects, and the task and
/// incident effects whose details (who completed a task, what an incident said) are kept nowhere else.
/// </summary>
/// <remarks>
/// The payload is <c>{"instanceId":…,"version":…,"events":[{"kind":…,"elementId":…,"tokenId":…,"at":…,"data":{…}}]}</c>
/// with the events in the order of the effects. A member whose value is <c>null</c> is left out. Reading ignores
/// members it does not know, so that a node may read what a newer one wrote.
/// </remarks>
public static class HistoryPayload
{
    /// <summary>The <c>kind</c> of the outbox rows that carry history.</summary>
    public const string OutboxKind = "history";

    // The payload goes only to a jsonb column, never into a page, so nothing but what JSON itself requires is
    // escaped: text in any language stays as it is, and the time keeps its "+00:00".
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Long enough for the round-trip ("O") form of any DateTimeOffset, which has 33 characters.
    private const int MaxInstantLength = 40;

    /// <returns>The payload as UTF-8 JSON, or <c>null</c> if no effect records history.</returns>
    public static byte[]? Write(Guid instanceId, long version, IReadOnlyList<EngineEffect> effects, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(effects);

        var buffer = new ArrayBufferWriter<byte>();
        var events = 0;
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("instanceId", instanceId);
            writer.WriteNumber("version", version);
            writer.WriteStartArray("events");
            foreach (var effect in effects)
            {
                if (WriteEvent(writer, effect, now))
                {
                    events++;
                }
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return events == 0 ? null : buffer.WrittenSpan.ToArray();
    }

    /// <summary>The events of a payload <see cref="Write"/> made, in their order.</summary>
    /// <exception cref="JsonException">The content is not such a payload.</exception>
    public static IReadOnlyList<HistoryEntry> Read(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8);
        using var document = JsonDocument.ParseValue(ref reader);
        if (reader.Read())
        {
            throw new JsonException("The history payload holds more than one JSON value.");
        }

        var root = Expect(document.RootElement, JsonValueKind.Object, "the payload");
        var instanceId = GuidOf(Required(root, "instanceId"), "instanceId");
        var version = Expect(Required(root, "version"), JsonValueKind.Number, "version").TryGetInt64(out var number)
            ? number
            : throw new JsonException("The history payload's version is not a whole number.");
        var events = Expect(Required(root, "events"), JsonValueKind.Array, "events");

        var entries = new List<HistoryEntry>(events.GetArrayLength());
        foreach (var item in events.EnumerateArray())
        {
            var entry = Expect(item, JsonValueKind.Object, "an event");
            var at = Expect(Required(entry, "at"), JsonValueKind.String, "at").TryGetDateTimeOffset(out var instant)
                ? instant.ToUniversalTime()
                : throw new JsonException("An event's at is not a date and time.");
            entries.Add(new HistoryEntry(
                instanceId,
                version,
                entries.Count,
                StringOf(Required(entry, "kind"), "kind"),
                Optional(entry, "elementId") is { } elementId ? StringOf(elementId, "elementId") : null,
                Optional(entry, "tokenId") is { } tokenId ? GuidOf(tokenId, "tokenId") : null,
                at,
                Optional(entry, "data") is { } data ? Expect(data, JsonValueKind.Object, "data").GetRawText() : null));
        }

        return entries;
    }


    // The one list of the effects that are history: false for any other, which writes nothing.
    private static bool WriteEvent(Utf8JsonWriter writer, EngineEffect effect, DateTimeOffset now)
    {
        switch (effect)
        {
            case HistoryRecorded recorded:
                StartEvent(writer, recorded.Kind.ToString(), recorded.ElementId, recorded.TokenId, recorded.At);
                if (recorded.Data is { } data)
                {
                    writer.WritePropertyName("data");
                    data.WriteTo(writer);
                }

                writer.WriteEndObject();
                return true;
            case UserTaskCreated created:
                StartEvent(writer, nameof(UserTaskCreated), created.ElementId, created.TokenId, created.CreatedAt);
                writer.WriteStartObject("data");
                writer.WriteString("taskId", created.TaskId);
                WriteIfSet(writer, "assignee", created.Assignee);
                writer.WriteStartArray("candidateGroups");
                foreach (var group in created.CandidateGroups)
                {
                    writer.WriteStringValue(group);
                }

                writer.WriteEndArray();
                WriteIfSet(writer, "formKey", created.FormKey);
                EndEvent(writer);
                return true;
            case UserTaskCompleted completed:
                StartEvent(writer, nameof(UserTaskCompleted), null, null, now);
                writer.WriteStartObject("data");
                writer.WriteString("taskId", completed.TaskId);
                writer.WriteString("completedBy", completed.CompletedBy);
                EndEvent(writer);
                return true;
            case IncidentRaised raised:
                StartEvent(writer, nameof(IncidentRaised), raised.ElementId, null, now);
                writer.WriteStartObject("data");
                writer.WriteString("incidentId", raised.IncidentId);
                writer.WriteString("code", raised.Code);
                writer.WriteString("message", raised.Message);
                if (raised.JobId is { } jobId)
                {
                    writer.WriteString("jobId", jobId);
                }

                EndEvent(writer);
                return true;
            case IncidentResolved resolved:
                StartEvent(writer, nameof(IncidentResolved), null, null, now);
                writer.WriteStartObject("data");
                writer.WriteString("incidentId", resolved.IncidentId);
                EndEvent(writer);
                return true;
            default:
                // Not part of the history.
                return false;
        }
    }

    private static void StartEvent(Utf8JsonWriter writer, string kind, string? elementId, Guid? tokenId, DateTimeOffset at)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", kind);
        WriteIfSet(writer, "elementId", elementId);
        if (tokenId is { } token)
        {
            writer.WriteString("tokenId", token);
        }

        // The round-trip form, always with seven fraction digits. The writer's own form drops a zero fraction.
        Span<char> instant = stackalloc char[MaxInstantLength];
        Pg.Utc(at).TryFormat(instant, out var length, "O", CultureInfo.InvariantCulture);
        writer.WriteString("at", instant[..length]);
    }

    // Closes the data object and the event.
    private static void EndEvent(Utf8JsonWriter writer)
    {
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteIfSet(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static JsonElement Required(JsonElement owner, string name) =>
        Optional(owner, name) ?? throw new JsonException($"The history payload has no {name}.");

    // A member that is missing or null.
    private static JsonElement? Optional(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static JsonElement Expect(JsonElement element, JsonValueKind kind, string what) =>
        element.ValueKind == kind
            ? element
            : throw new JsonException($"In the history payload, {what} is {element.ValueKind}, not {kind}.");

    private static Guid GuidOf(JsonElement element, string name) =>
        Expect(element, JsonValueKind.String, name).TryGetGuid(out var id)
            ? id
            : throw new JsonException($"In the history payload, {name} is not a GUID.");

    private static string StringOf(JsonElement element, string name)
    {
        try
        {
            return Expect(element, JsonValueKind.String, name).GetString()!;
        }
        catch (InvalidOperationException invalid)
        {
            // Text that is not valid UTF-16, such as a lone surrogate written as an escape.
            throw new JsonException($"In the history payload, {name} is not valid text.", invalid);
        }
    }
}
