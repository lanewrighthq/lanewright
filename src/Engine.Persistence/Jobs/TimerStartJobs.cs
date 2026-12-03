using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core.Timers;
using Npgsql;

namespace Engine.Persistence.Jobs;

/// <summary>
/// The cycle of a timer start event, kept in its job so that every firing is counted on the same grid
/// (<see cref="TimerCycle"/>), whenever the firing happens. The next job carries it on unchanged.
/// </summary>
/// <param name="Start">With the offset it was written with: a grid of months or years is counted in that offset.</param>
public sealed record TimerStartPayload(
    DateTimeOffset Start, int Years, int Months, int Days, long TimeTicks, int? Repetitions)
{
    public static TimerStartPayload From(TimerCycle cycle) => new(
        cycle.Start,
        cycle.Interval.Years,
        cycle.Interval.Months,
        cycle.Interval.Days,
        cycle.Interval.Time.Ticks,
        cycle.Repetitions);

    public TimerCycle ToCycle() =>
        new(Start, new IsoDuration(Years, Months, Days, TimeSpan.FromTicks(TimeTicks)), Repetitions);

    public string ToJson() => JsonSerializer.Serialize(this, TimerStartJson.Default.TimerStartPayload);

    /// <exception cref="JsonException">
    /// The text is not such a payload: a member is missing or unknown, or the interval is not positive.
    /// </exception>
    public static TimerStartPayload Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        var payload = JsonSerializer.Deserialize(json, TimerStartJson.Default.TimerStartPayload)
            ?? throw new JsonException("The timer start payload is null.");

        // A grid that does not move would have no next time to find.
        var positive = payload is { Years: >= 0, Months: >= 0, Days: >= 0, TimeTicks: >= 0 }
            && (payload.Years > 0 || payload.Months > 0 || payload.Days > 0 || payload.TimeTicks > 0);
        return positive
            ? payload
            : throw new JsonException("The interval of the timer start payload is not positive.");
    }
}

/// <summary>The job for the next firing of a timer start event.</summary>
/// <param name="PayloadJson">The cycle, as the job that fired held it.</param>
public sealed record NextTimerStart(Guid JobId, DateTimeOffset DueAt, string? PayloadJson);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(TimerStartPayload))]
internal sealed partial class TimerStartJson : JsonSerializerContext;

/// <summary>The statements on the jobs of timer start events, which belong to a definition and not to an instance.</summary>
internal static class TimerStartJobs
{
    private const string DeleteOfProcessSql = """
        DELETE FROM job
        WHERE tenant_id = $1 AND kind = 'TimerStart'
            AND definition_id IN (SELECT id FROM process_definition WHERE tenant_id = $1 AND key = $2)
        """;

    private const string InsertSql = """
        INSERT INTO job (tenant_id, id, kind, definition_id, element_id, due_at, retries, payload)
        VALUES ($1, $2, 'TimerStart', $3, $4, $5, 0, $6)
        """;

    /// <summary>Removes the timer start jobs of every version of the process.</summary>
    public static NpgsqlBatchCommand DeleteOfProcess(string tenantId, string key) =>
        Pg.Command(DeleteOfProcessSql, Pg.Text(tenantId), Pg.Text(key));

    public static NpgsqlBatchCommand Insert(
        string tenantId, Guid jobId, Guid definitionId, string startEventId, DateTimeOffset dueAt, string? payloadJson) =>
        Pg.Command(
            InsertSql,
            Pg.Text(tenantId),
            Pg.Uuid(jobId),
            Pg.Uuid(definitionId),
            Pg.Text(startEventId),
            Pg.Timestamp(dueAt),
            Pg.NullableJsonb(payloadJson));
}
