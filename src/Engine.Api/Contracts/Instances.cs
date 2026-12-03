using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Engine.Api.Http;
using Engine.Core.Execution;

namespace Engine.Api.Contracts;

/// <summary>The body of a start. The instance's id is the server's, so the body has none.</summary>
/// <param name="BusinessKey">What the caller calls the instance by; at most <see cref="EdgeLimits.MaxBusinessKeyLength"/> characters.</param>
/// <param name="Variables">A JSON object; none if omitted.</param>
public sealed record StartRequest([MaxLength(EdgeLimits.MaxBusinessKeyLength)] string? BusinessKey, JsonElement? Variables);

/// <summary>The body of a cancellation.</summary>
/// <param name="Reason">Why the instance is cancelled; kept in its history.</param>
public sealed record CancelRequest([Required, MaxLength(EdgeLimits.MaxReasonLength)] string? Reason);

/// <summary>The answer to a command.</summary>
/// <param name="InstanceId">The instance the command went to.</param>
public sealed record CommandResponse(Guid InstanceId);

/// <summary>A process instance, active or ended.</summary>
/// <param name="Id">The id of the instance.</param>
/// <param name="DefinitionKey">The process key of the version the instance runs.</param>
/// <param name="DefinitionVersion">The version the instance runs.</param>
/// <param name="BusinessKey">The business key it was started with; <c>null</c> if none.</param>
/// <param name="Status">Where the instance stands.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="EndedAt">When it ended; <c>null</c> while it is active.</param>
/// <param name="Variables">A JSON object while the instance is active, with its members in the database's (jsonb) order, not the order they were set in; <c>null</c> once it has ended.</param>
public sealed record InstanceResponse(
    Guid Id,
    string DefinitionKey,
    int DefinitionVersion,
    string? BusinessKey,
    InstanceStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    JsonElement? Variables);

/// <summary>One event of an instance's history.</summary>
/// <param name="InstanceVersion">The version of the instance that the event's command stored.</param>
/// <param name="Ordinal">The place of the event among those of its command, from 0.</param>
/// <param name="Kind">What happened, such as <c>ElementActivated</c> or <c>UserTaskCreated</c>.</param>
/// <param name="ElementId">The element it happened at; <c>null</c> if none.</param>
/// <param name="TokenId">The token it happened to; <c>null</c> if none.</param>
/// <param name="At">When it happened.</param>
/// <param name="Data">Details of the event as a JSON object; <c>null</c> if it has none.</param>
public sealed record HistoryEntryResponse(
    long InstanceVersion,
    int Ordinal,
    string Kind,
    string? ElementId,
    Guid? TokenId,
    DateTimeOffset At,
    JsonElement? Data);
