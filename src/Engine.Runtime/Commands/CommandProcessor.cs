using System.Security.Cryptography;
using System.Text;
using Engine.Core.Execution;
using Engine.Persistence.Definitions;
using Engine.Persistence.Instances;
using Engine.Runtime.Telemetry;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Commands;

/// <summary>
/// Runs commands against stored instances: load, execute, store, all or nothing. When another command changed the
/// instance in the meantime, the command is run again from a fresh load and the earlier result is thrown away
/// (CONTRACT 3).
/// </summary>
/// <remarks>
/// A commit that fails with an exception (the database went away, even during <c>COMMIT</c>) is never sent
/// again: the exception reaches the caller, whose retry loads and runs the command anew. Sent again, a commit that
/// did go through the first time would collide with its own rows; run again, the command finds the instance moved
/// on, and an idempotency key makes the repeat a <see cref="CommandOutcome.Duplicate"/>.
/// </remarks>
internal sealed class CommandProcessor(
    IInstanceStore instances,
    DefinitionStore definitions,
    ProcessExecutor executor,
    TimeProvider time,
    IOptions<CommandProcessorOptions> options,
    EngineMetrics metrics)
{
    private readonly CommandProcessorOptions _options = options.Value.Validated();

    /// <summary>Runs the command on the instance the request names and stores the outcome.</summary>
    /// <returns>
    /// <see cref="CommandOutcome.Applied"/>; <see cref="CommandOutcome.Unchanged"/> for a stale job or timer command, whose
    /// job is consumed all the same (CONTRACT 5), and for a command that asked for nothing (an empty variables patch: a client
    /// is told it was applied, and a key it carried is not stored, so its replay is applied too, not a duplicate);
    /// <see cref="CommandOutcome.Duplicate"/> when the key was applied before;
    /// <see cref="CommandOutcome.JobGone"/> when the lease of a job command no longer holds the job.
    /// </returns>
    /// <exception cref="ExecutionException">The core refused the command; nothing was stored.</exception>
    /// <exception cref="EngineException">
    /// <see cref="EngineErrorCode.InvalidInput"/>, <see cref="EngineErrorCode.IdempotencyKeyReused"/>,
    /// <see cref="EngineErrorCode.InstanceNotFound"/>, <see cref="EngineErrorCode.StateTooLarge"/> or
    /// <see cref="EngineErrorCode.TooManyConflicts"/>; nothing was stored.
    /// </exception>
    /// <exception cref="System.Text.Json.JsonException">
    /// The stored state is of a schema this node does not know (CONTRACT 8); it is left as it is.
    /// </exception>
    public async Task<ProcessedCommand> ExecuteAsync(CommandRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Command is StartInstance)
        {
            throw new ArgumentException("A start goes through StartAsync, not to an instance that exists.", nameof(request));
        }

        if (request.ConsumedJobLease is not null && CommandShape.ConsumedJobOf(request.Command) is null)
        {
            throw new ArgumentException("A job lease goes only with a command that consumes a job.", nameof(request));
        }

        var name = request.Command.GetType().Name;
        return await metrics.TrackAsync(
            request.TenantId,
            name,
            async telemetry =>
            {
                if (request.Target.Kind == InstanceTargetKind.Instance)
                {
                    telemetry.SetInstance(request.Target.Id);
                }

                var result = await ExecuteWithRetriesAsync(request, name, telemetry, ct);
                telemetry.SetInstance(result.InstanceId);
                return result;
            },
            result => result.Outcome);
    }

    private async Task<ProcessedCommand> ExecuteWithRetriesAsync(
        CommandRequest request, string name, CommandTelemetry telemetry, CancellationToken ct)
    {
        EnsureInput(request.TenantId, request.IdempotencyKey);
        EnsureCallerText(request.Command);

        for (var attempt = 1; ; attempt++)
        {
            telemetry.SetAttempts(attempt);
            var outcome = await RunOnceAsync(request, telemetry, ct);
            if (outcome.Result is { } result)
            {
                return result;
            }

            metrics.ConflictOccurred(name);

            if (attempt > _options.MaxConflictRetries)
            {
                throw new EngineException(
                    EngineErrorCode.TooManyConflicts,
                    $"The instance {outcome.InstanceId} changed under the command {attempt} times; nothing was stored.");
            }

            // Full jitter, so that commands that collided once spread out.
            var wait = Backoff.Exponential(_options.ConflictBackoffBase, _options.ConflictBackoffMax, attempt)
                * Random.Shared.NextDouble();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time, ct);
            }
        }
    }

    /// <summary>
    /// Runs a start without storing it: the checks, the run and the size rule. The commit it returns stores the new
    /// instance at version 1 (or straight into the summary, if it has already ended).
    /// </summary>
    /// <exception cref="ExecutionException">The core refused the start, or its variables cannot be stored.</exception>
    /// <exception cref="EngineException">
    /// <see cref="EngineErrorCode.InvalidInput"/> or <see cref="EngineErrorCode.StateTooLarge"/>.
    /// </exception>
    public InstanceCommit PrepareStart(DeployedDefinition definition, StartInstance command, string? idempotencyKey = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(command);
        EnsureInput(definition.TenantId, idempotencyKey);
        if (command.BusinessKey is { } businessKey && !StorableText.IsStorable(businessKey))
        {
            throw Unstorable("business key");
        }

        EnsureVariables(command, fromHandler: false);

        // Before the run, so that the instance starts no later than the run's own times.
        var now = time.GetUtcNow();
        var result = executor.Execute(definition.Definition, null, command);
        return Commit(definition.TenantId, definition.Id, command.InstanceId, 0, result, static () => 0, command, now) with
        {
            IdempotencyKey = idempotencyKey,
            IdempotencyFingerprint = idempotencyKey is null ? null : StartFingerprint(definition),
        };
    }

    /// <summary><see cref="PrepareStart"/>, then stores the commit.</summary>
    /// <returns>
    /// <see cref="CommandOutcome.Applied"/>, or <see cref="CommandOutcome.Duplicate"/> with the instance the key started.
    /// </returns>
    /// <exception cref="ExecutionException">
    /// <see cref="ExecutionErrorCode.InstanceAlreadyStarted"/> when the instance id is in use already, besides the
    /// refusals of <see cref="PrepareStart"/>.
    /// </exception>
    /// <exception cref="EngineException">
    /// <see cref="EngineErrorCode.IdempotencyKeyReused"/> when the key was used for another request, besides the
    /// refusals of <see cref="PrepareStart"/>.
    /// </exception>
    public async Task<ProcessedCommand> StartAsync(
        DeployedDefinition definition, StartInstance command, string? idempotencyKey = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(command);

        return await metrics.TrackAsync(
            definition.TenantId,
            nameof(StartInstance),
            async telemetry =>
            {
                telemetry.SetInstance(command.InstanceId);
                telemetry.SetAttempts(1);
                var result = await StartOnceAsync(definition, command, idempotencyKey, ct);
                telemetry.SetInstance(result.InstanceId);
                return result;
            },
            result => result.Outcome);
    }

    private async Task<ProcessedCommand> StartOnceAsync(
        DeployedDefinition definition, StartInstance command, string? idempotencyKey, CancellationToken ct)
    {
        var commit = PrepareStart(definition, command, idempotencyKey);
        var fingerprint = commit.IdempotencyFingerprint;

        // Not at version 0 (a conflict): an instance with this id is there already. A repeated start, such as a retry
        // after a lost reply, is a duplicate when its key was applied, and never a database error to the caller (P8).
        return await CommitAsync(commit, ct)
            ?? (await AppliedKeyAsync(definition.TenantId, idempotencyKey, fingerprint, ct) is { } applied
                ? new ProcessedCommand(applied, CommandOutcome.Duplicate)
                : throw AlreadyStarted(command.InstanceId));
    }

    /// <summary>The checks of every call: a tenant and a key that can be stored.</summary>
    internal static void EnsureInput(string tenantId, string? idempotencyKey)
    {
        if (string.IsNullOrEmpty(tenantId))
        {
            throw new EngineException(EngineErrorCode.InvalidInput, "A tenant is required.");
        }

        if (!StorableText.IsStorable(tenantId))
        {
            throw Unstorable("tenant");
        }

        if (idempotencyKey is null)
        {
            return;
        }

        if (idempotencyKey.Length is 0 or > CommandProcessorOptions.MaxIdempotencyKeyLength)
        {
            throw new EngineException(
                EngineErrorCode.InvalidInput,
                $"An idempotency key has 1 to {CommandProcessorOptions.MaxIdempotencyKeyLength} characters, not {idempotencyKey.Length}.");
        }

        if (!StorableText.IsStorable(idempotencyKey))
        {
            throw Unstorable("idempotency key");
        }
    }

    // The text a caller brings, which is stored as it is: checked once, before anything runs.
    private static void EnsureCallerText(EngineCommand command)
    {
        switch (command)
        {
            case CompleteUserTask complete when !StorableText.IsStorable(complete.CompletedBy):
                throw Unstorable("name of who completed the task");
            case CancelInstance cancel when !StorableText.IsStorable(cancel.Reason):
                throw Unstorable("reason");
        }

        EnsureVariables(command, fromHandler: false);
    }

    // A caller's variables before the run, a handler's after it (F2); see CommandVariables.
    private static void EnsureVariables(EngineCommand command, bool fromHandler)
    {
        if (CommandShape.VariablesOf(command) is { } variables && variables.FromHandler == fromHandler)
        {
            StorableText.EnsureVariables(variables.Variables);
        }
    }

    // One load, run and commit. No result means a conflict: the instance changed, and the command runs again.
    private async Task<(ProcessedCommand? Result, Guid InstanceId)> RunOnceAsync(
        CommandRequest request, CommandTelemetry telemetry, CancellationToken ct)
    {
        var stored = await instances.LoadAsync(request.TenantId, request.Target, ct);
        if (stored is null)
        {
            return (await MissingInstanceAsync(request, ct), request.Target.Id);
        }

        telemetry.SetInstance(stored.InstanceId);
        var definition = await definitions.GetAsync(request.TenantId, stored.DefinitionId, ct)
            ?? throw new InvalidOperationException(
                $"The instance {stored.InstanceId} started on the definition {stored.DefinitionId}, which the tenant does not have.");
        var state = InstanceStateSerializer.Deserialize(stored.StateJson);

        // Before the run, so that what the commit records happens no earlier than the run's own times.
        var now = time.GetUtcNow();
        ExecutionResult result;
        try
        {
            result = executor.Execute(definition.Definition, state, request.Command);
        }
        catch (ExecutionException)
        {
            // Refused now because it was applied before: the instance moved on with that command.
            if (await AppliedKeyAsync(request.TenantId, request.IdempotencyKey, Fingerprint(request), ct) is { } applied)
            {
                return (new ProcessedCommand(applied, CommandOutcome.Duplicate), stored.InstanceId);
            }

            throw;
        }

        if (!result.Changed)
        {
            await ConsumeAsync(request, ct);
            return (new ProcessedCommand(stored.InstanceId, CommandOutcome.Unchanged), stored.InstanceId);
        }

        EnsureVariables(request.Command, fromHandler: true);
        var commit = Commit(
            request.TenantId, stored.DefinitionId, stored.InstanceId, stored.Version, result,
            previousSize: () => InstanceStateSerializer.Serialize(state).Length, request.Command, now) with
        {
            ConsumedJobId = CommandShape.ConsumedJobOf(request.Command),
            ConsumedJobLease = request.ConsumedJobLease,
            IdempotencyKey = request.IdempotencyKey,
            IdempotencyFingerprint = request.IdempotencyKey is null ? null : Fingerprint(request),
        };

        // No result is a conflict: run again on what the other command stored.
        return (await CommitAsync(commit, ct), stored.InstanceId);
    }

    /// <summary>Stores a commit and counts what it stored; <c>null</c> for a conflict.</summary>
    private async Task<ProcessedCommand?> CommitAsync(InstanceCommit commit, CancellationToken ct)
    {
        var outcome = await instances.CommitAsync(commit, ct);
        if (outcome == CommitOutcome.Committed)
        {
            metrics.IncidentsStored(commit.Effects);
        }

        return outcome switch
        {
            CommitOutcome.Committed => new ProcessedCommand(commit.InstanceId, CommandOutcome.Applied),
            // The key's row is gone again (deleted as expired since): nothing is known to have been applied (M10).
            CommitOutcome.DuplicateKey => new ProcessedCommand(
                await AppliedKeyAsync(commit.TenantId, commit.IdempotencyKey, commit.IdempotencyFingerprint, ct)
                    ?? throw new EngineException(
                        EngineErrorCode.TooManyConflicts,
                        "The idempotency key was taken and then gone while the command ran; nothing was stored."),
                CommandOutcome.Duplicate),
            CommitOutcome.Conflict => null,
            // Not run again: the job is another worker's to decide now.
            CommitOutcome.JobGone => new ProcessedCommand(commit.InstanceId, CommandOutcome.JobGone),
            _ => throw Unexpected(outcome),
        };
    }

    // The target has no active row: it ended, or never was (Review Focus 3, K22).
    private async Task<ProcessedCommand> MissingInstanceAsync(CommandRequest request, CancellationToken ct)
    {
        if (await AppliedKeyAsync(request.TenantId, request.IdempotencyKey, Fingerprint(request), ct) is { } applied)
        {
            return new ProcessedCommand(applied, CommandOutcome.Duplicate);
        }

        var target = request.Target;
        switch (target.Kind)
        {
            case InstanceTargetKind.UserTask:
                throw new ExecutionException(ExecutionErrorCode.TaskNotFound, $"No open user task has the id {target.Id}.");
            case InstanceTargetKind.Incident:
                throw new ExecutionException(ExecutionErrorCode.IncidentNotFound, $"No open incident has the id {target.Id}.");
        }

        // A late job or timer of an instance that has gone: no error, and its job is consumed (CONTRACT 5).
        if (CommandShape.ConsumedJobOf(request.Command) is not null)
        {
            await ConsumeAsync(request, ct);
            return new ProcessedCommand(target.Id, CommandOutcome.Unchanged);
        }

        if (await instances.FindAsync(request.TenantId, target.Id, ct) is { } ended)
        {
            throw new ExecutionException(
                ExecutionErrorCode.InstanceNotActive, $"The instance {target.Id} has ended ({ended.Status}).");
        }

        throw new EngineException(EngineErrorCode.InstanceNotFound, $"The tenant has no instance with the id {target.Id}.");
    }

    private Task ConsumeAsync(CommandRequest request, CancellationToken ct) =>
        CommandShape.ConsumedJobOf(request.Command) is { } jobId
            ? instances.ConsumeJobAsync(request.TenantId, jobId, ct)
            : Task.CompletedTask;

    /// <summary>The instance a key was applied to, or <c>null</c> if the tenant has not used it.</summary>
    /// <exception cref="EngineException">
    /// <see cref="EngineErrorCode.IdempotencyKeyReused"/>: the key was used for another request (M10), which is not run again.
    /// </exception>
    private async Task<Guid?> AppliedKeyAsync(
        string tenantId, string? idempotencyKey, byte[]? fingerprint, CancellationToken ct)
    {
        if (idempotencyKey is null || await instances.FindAppliedKeyAsync(tenantId, idempotencyKey, ct) is not { } applied)
        {
            return null;
        }

        // A key stored without a fingerprint is from before they were kept, and taken at its word.
        if (applied.Fingerprint is { } stored && fingerprint is not null && !stored.AsSpan().SequenceEqual(fingerprint))
        {
            throw new EngineException(
                EngineErrorCode.IdempotencyKeyReused,
                "The idempotency key was used for another request; a key names one command for one target.");
        }

        return applied.InstanceId;
    }

    // What a keyed request is: its command and what it is aimed at, not its variables, which a retry may build anew.
    private static byte[] Fingerprint(CommandRequest request) =>
        Hash($"{request.Command.GetType().Name}\n{request.Target.Kind}:{request.Target.Id:N}");

    private static byte[] StartFingerprint(DeployedDefinition definition) =>
        Hash($"{nameof(StartInstance)}\nprocess:{definition.Key}");

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    // The size rule needs the size of the state before the command only when the new one is over the cap.
    private InstanceCommit Commit(
        string tenantId,
        Guid definitionId,
        Guid instanceId,
        long expectedVersion,
        ExecutionResult result,
        Func<int> previousSize,
        EngineCommand command,
        DateTimeOffset now)
    {
        // An ended instance keeps no state, so there is nothing to measure.
        var stateJson = result.State.Status == InstanceStatus.Active
            ? InstanceStateSerializer.Serialize(result.State)
            : [];
        if (CommandShape.VariablesOf(command) is not null
            && stateJson.Length > _options.MaxStateBytes
            && stateJson.Length > previousSize())
        {
            throw new EngineException(
                EngineErrorCode.StateTooLarge,
                $"The command would grow the state of the instance {instanceId} to {stateJson.Length} bytes; "
                + $"at most {_options.MaxStateBytes} are allowed.");
        }

        return new InstanceCommit
        {
            TenantId = tenantId,
            InstanceId = instanceId,
            DefinitionId = definitionId,
            ExpectedVersion = expectedVersion,
            State = result.State,
            StateJson = stateJson,
            Effects = result.Effects,
            Now = now,
        };
    }

    private static EngineException Unstorable(string what) => new(
        EngineErrorCode.InvalidInput,
        $"The {what} holds a character that cannot be stored (U+0000 or half of a surrogate pair).");

    private static ExecutionException AlreadyStarted(Guid instanceId) => new(
        ExecutionErrorCode.InstanceAlreadyStarted, $"The instance {instanceId} has been started already.");

    private static InvalidOperationException Unexpected(CommitOutcome outcome) =>
        new($"The instance store answered a commit with {outcome}, which an instance commit never gets.");
}
