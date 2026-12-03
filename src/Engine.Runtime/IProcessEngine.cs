using System.Text.Json.Nodes;
using Engine.Persistence.Definitions;

namespace Engine.Runtime;

/// <summary>What became of a client command: the only two answers a client ever gets.</summary>
public enum CommandStatus
{
    /// <summary>The command was carried out and stored.</summary>
    Applied,

    /// <summary>A command with the same idempotency key was applied before; this one changed nothing.</summary>
    Duplicate,
}

/// <param name="InstanceId">The instance the command went to; for a duplicate, the one the first command went to.</param>
public sealed record CommandResult(Guid InstanceId, CommandStatus Status);

/// <summary>What a client of the engine can ask of it. Every call is limited to one tenant.</summary>
/// <remarks>
/// A refusal is an <see cref="EngineException"/> or the core's <c>Engine.Core.Execution.ExecutionException</c>;
/// either way nothing was stored. An idempotency key makes a repeated call return
/// <see cref="CommandStatus.Duplicate"/> instead of running again.
/// </remarks>
public interface IProcessEngine
{
    /// <summary>Stores the document as the next version of its process, unless it is the latest version already.</summary>
    Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default);

    /// <summary>Starts an instance of the latest version of the process.</summary>
    /// <param name="variables">
    /// Built with <see cref="JsonNode.Parse(string, JsonNodeOptions?, System.Text.Json.JsonDocumentOptions)"/> only
    /// (CONTRACT 9): a value made in code that wraps a .NET object is not checked and can fail as it is stored.
    /// </param>
    /// <exception cref="EngineException"><see cref="EngineErrorCode.DefinitionNotFound"/> and the others.</exception>
    Task<CommandResult> StartAsync(
        string tenantId,
        string definitionKey,
        JsonObject? variables = null,
        string? businessKey = null,
        string? idempotencyKey = null,
        CancellationToken ct = default);

    /// <param name="variables">
    /// Built with <see cref="JsonNode.Parse(string, JsonNodeOptions?, System.Text.Json.JsonDocumentOptions)"/> only
    /// (CONTRACT 9).
    /// </param>
    Task<CommandResult> CompleteUserTaskAsync(
        string tenantId,
        Guid taskId,
        JsonObject? variables,
        string completedBy,
        string? idempotencyKey = null,
        CancellationToken ct = default);

    /// <summary>Sets top-level variables of an active instance; each replaces the one of its name.</summary>
    /// <param name="variables">
    /// Built with <see cref="JsonNode.Parse(string, JsonNodeOptions?, System.Text.Json.JsonDocumentOptions)"/> only
    /// (CONTRACT 9).
    /// </param>
    /// <exception cref="EngineException"><see cref="EngineErrorCode.InstanceNotFound"/> and the others.</exception>
    /// <exception cref="Engine.Core.Execution.ExecutionException">The instance has ended, or the variables cannot be stored.</exception>
    Task<CommandResult> SetVariablesAsync(
        string tenantId, Guid instanceId, JsonObject variables, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Ends an active instance as cancelled: its tasks, jobs and incidents go.</summary>
    /// <param name="reason">Kept in the history.</param>
    /// <exception cref="EngineException">
    /// <see cref="EngineErrorCode.InstanceNotFound"/>, or <see cref="EngineErrorCode.InvalidInput"/> for a reason that
    /// cannot be stored.
    /// </exception>
    /// <exception cref="Engine.Core.Execution.ExecutionException">The instance has ended already.</exception>
    Task<CommandResult> CancelAsync(
        string tenantId, Guid instanceId, string reason, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Resolves an incident: its token tries again, and a failed service task gets a new job.</summary>
    /// <exception cref="Engine.Core.Execution.ExecutionException">No open incident has the id.</exception>
    Task<CommandResult> RetryIncidentAsync(
        string tenantId, Guid incidentId, string? idempotencyKey = null, CancellationToken ct = default);
}
