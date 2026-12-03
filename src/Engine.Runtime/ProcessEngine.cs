using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Persistence.Definitions;
using Engine.Persistence.Instances;
using Engine.Runtime.Commands;

namespace Engine.Runtime;

/// <summary>The engine for clients, on the stores and the command processor.</summary>
internal sealed class ProcessEngine(DefinitionStore definitions, CommandProcessor commands, IIdGenerator ids) : IProcessEngine
{
    public Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default)
    {
        CommandProcessor.EnsureInput(tenantId, null);
        return definitions.DeployAsync(tenantId, xml, ct);
    }

    public async Task<CommandResult> StartAsync(
        string tenantId,
        string definitionKey,
        JsonObject? variables = null,
        string? businessKey = null,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(definitionKey);
        CommandProcessor.EnsureInput(tenantId, idempotencyKey);

        // No process can have a key that cannot be stored (process ids are xsd:ID), so none is looked up.
        var definition = StorableText.IsStorable(definitionKey)
            ? await definitions.GetLatestAsync(tenantId, definitionKey, ct)
            : null;
        if (definition is null)
        {
            throw new EngineException(
                EngineErrorCode.DefinitionNotFound, $"The tenant has deployed no process with the key '{definitionKey}'.");
        }

        var started = await commands.StartAsync(
            definition, new StartInstance(ids.NewId(), businessKey, variables), idempotencyKey, ct);
        return started.ToClientResult();
    }

    public Task<CommandResult> CompleteUserTaskAsync(
        string tenantId,
        Guid taskId,
        JsonObject? variables,
        string completedBy,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(completedBy);

        // The processor refuses a completedBy it cannot store.
        return ExecuteAsync(
            tenantId, InstanceTarget.UserTask(taskId), new CompleteUserTask(taskId, variables, completedBy), idempotencyKey, ct);
    }

    public Task<CommandResult> SetVariablesAsync(
        string tenantId, Guid instanceId, JsonObject variables, string? idempotencyKey = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return ExecuteAsync(tenantId, InstanceTarget.Instance(instanceId), new SetVariables(variables), idempotencyKey, ct);
    }

    public Task<CommandResult> CancelAsync(
        string tenantId, Guid instanceId, string reason, string? idempotencyKey = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reason);

        // The processor refuses a reason it cannot store.
        return ExecuteAsync(tenantId, InstanceTarget.Instance(instanceId), new CancelInstance(reason), idempotencyKey, ct);
    }

    public Task<CommandResult> RetryIncidentAsync(
        string tenantId, Guid incidentId, string? idempotencyKey = null, CancellationToken ct = default) =>
        ExecuteAsync(tenantId, InstanceTarget.Incident(incidentId), new RetryIncident(incidentId), idempotencyKey, ct);

    private async Task<CommandResult> ExecuteAsync(
        string tenantId, InstanceTarget target, EngineCommand command, string? idempotencyKey, CancellationToken ct)
    {
        var processed = await commands.ExecuteAsync(
            new CommandRequest(tenantId, target, command) { IdempotencyKey = idempotencyKey }, ct);
        return processed.ToClientResult();
    }
}
