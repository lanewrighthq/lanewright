using System.Text.Json.Nodes;

namespace Engine.Core.Execution;

/// <summary>Something that asks an instance to move on.</summary>
public abstract record EngineCommand;

/// <param name="StartEventId">The start event to start at; <c>null</c> for the none start event.</param>
public sealed record StartInstance(Guid InstanceId, string? BusinessKey, JsonObject? Variables, string? StartEventId = null)
    : EngineCommand;

public sealed record CompleteUserTask(Guid TaskId, JsonObject? Variables, string CompletedBy) : EngineCommand;

public sealed record CompleteJob(Guid JobId, JsonObject? Variables) : EngineCommand;

/// <summary>Sent by the runtime when a job has used up its retries.</summary>
public sealed record FailJob(Guid JobId, string ErrorMessage) : EngineCommand;

public sealed record FireTimer(Guid JobId) : EngineCommand;

public sealed record RetryIncident(Guid IncidentId) : EngineCommand;

public sealed record SetVariables(JsonObject Variables) : EngineCommand;

public sealed record CancelInstance(string Reason) : EngineCommand;
