using System.Collections.Concurrent;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Engine.Core.Execution;
using Engine.Core.Expressions;
using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Core.Timers;
using Engine.Persistence.Jobs;
using Npgsql;

namespace Engine.Persistence.Definitions;

/// <summary>The deployed process definitions, versioned per tenant and process key.</summary>
/// <remarks>
/// A deployment is compared only with the latest version of its key: deploying that document again changes
/// nothing, while going back to an older document makes a new version, which is then the latest. This is how
/// the engine reads section 5.4 of its specification, so that the latest version is always the document that
/// was deployed last.
/// <para>
/// A new version also replaces the jobs of the process's timer start events: the jobs of the older versions go and
/// those of the new one come, in the same transaction.
/// </para>
/// </remarks>
public sealed class DefinitionStore(NpgsqlDataSource dataSource, BpmnParser parser, IIdGenerator ids, TimeProvider time)
{
    // A stored definition never changes, so it is kept for good. Only what was found and could be parsed stays.
    private readonly ConcurrentDictionary<(string TenantId, Guid Id), Lazy<Task<DeployedDefinition?>>> _cache = new();


    /// <summary>
    /// Stores the document as the next version of its process, unless it is the latest version already, and
    /// schedules the new version's timer start events. A document with errors is not stored; the result lists them.
    /// A timer start event whose first firing cannot be computed is such an error.
    /// </summary>
    public async Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);
        ArgumentNullException.ThrowIfNull(xml);

        var parsed = parser.Parse(xml);
        if (parsed.Definition is not { } definition)
        {
            return new DeploymentResult(null, false, parsed.Errors);
        }

        // Computed outside the transaction; used only if the document turns out to be a new version.
        var (timerStarts, timerErrors) = PlanTimerStarts(definition, time.GetUtcNow());
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(xml));
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        // Read committed, and it must stay so: after waiting for the lock, the statements below have to see what a
        // firing of a timer start event committed while it held it, the job it inserted among them.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // Held until the commit, so deployments of this key take their version numbers one after another.
        await LockAsync(connection, transaction, tenantId, definition.Key, ct);
        var latest = await Pg.QuerySingleOrDefaultAsync<LatestVersion>(connection, new CommandDefinition(
            """
            SELECT id AS Id, version AS Version, hash AS Hash FROM process_definition
            WHERE tenant_id = @tenantId AND key = @key
            ORDER BY version DESC
            LIMIT 1
            """,
            new { tenantId, key = definition.Key },
            transaction,
            cancellationToken: ct));
        if (latest is not null && latest.Hash.AsSpan().SequenceEqual(hash))
        {
            return Deployed(latest.Id, latest.Version, isNewVersion: false);
        }

        if (timerErrors.Count > 0)
        {
            return new DeploymentResult(null, false, timerErrors);
        }

        var id = ids.NewId();
        var version = (latest?.Version ?? 0) + 1;
        await Pg.ExecuteAsync(connection, new CommandDefinition(
            """
            INSERT INTO process_definition (tenant_id, id, key, version, name, xml, hash, deployed_at)
            VALUES (@tenantId, @id, @key, @version, @name, @xml, @hash, @deployedAt)
            """,
            new
            {
                tenantId,
                id,
                key = definition.Key,
                version,
                name = definition.Name,
                xml,
                hash,
                deployedAt = Pg.Utc(time.GetUtcNow()),
            },
            transaction,
            cancellationToken: ct));
        await ReplaceTimerStartJobsAsync(connection, transaction, tenantId, definition.Key, id, timerStarts, ct);
        await transaction.CommitAsync(ct);
        return Deployed(id, version, isNewVersion: true) with
        {
            TimerStarts = [.. timerStarts.Select(planned => planned.Start)],
        };

        DeploymentResult Deployed(Guid deployedId, int deployedVersion, bool isNewVersion) => new(
            new DeployedDefinition(deployedId, tenantId, definition.Key, deployedVersion, definition),
            isNewVersion,
            []);
    }

    /// <summary>
    /// The definition with the id, or <c>null</c> if the tenant has none. It is read and parsed once, then
    /// answered from memory.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stored document cannot be parsed (any longer).</exception>
    public ValueTask<DeployedDefinition?> GetAsync(string tenantId, Guid definitionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);

        var key = (tenantId, definitionId);
        if (!_cache.TryGetValue(key, out var entry))
        {
            Lazy<Task<DeployedDefinition?>>? created = null;
            created = new Lazy<Task<DeployedDefinition?>>(() => LoadAndKeepAsync(key, created!));
            entry = _cache.GetOrAdd(key, created);
        }

        var load = entry.Value;
        return load.IsCompletedSuccessfully
            ? ValueTask.FromResult(load.Result)
            : new ValueTask<DeployedDefinition?>(load.WaitAsync(ct));
    }

    /// <summary>
    /// The newest version of the process, or <c>null</c> if the tenant has deployed none. The database is asked
    /// every time, so a version another node has just deployed is seen at once.
    /// </summary>
    public async Task<DeployedDefinition?> GetLatestAsync(string tenantId, string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);
        ArgumentNullException.ThrowIfNull(key);

        Guid? id;
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        {
            id = await Pg.QuerySingleOrDefaultAsync<Guid?>(connection, new CommandDefinition(
                "SELECT id FROM process_definition WHERE tenant_id = @tenantId AND key = @key ORDER BY version DESC LIMIT 1",
                new { tenantId, key },
                cancellationToken: ct));
        }

        return id is { } latest ? await GetAsync(tenantId, latest, ct) : null;
    }

    // The first firing of each timer start event, counted from now. A cycle with nothing left to fire, and a date
    // that has passed, get no job: a firing that was missed is not made up later (R47).
    private static (List<PlannedTimerStart> Planned, List<ParseError> Errors) PlanTimerStarts(
        ProcessDefinition definition, DateTimeOffset now)
    {
        var planned = new List<PlannedTimerStart>();
        var errors = new List<ParseError>();
        foreach (var start in definition.TimerStartEvents)
        {
            TimerOccurrence? first;
            try
            {
                first = start.Timer!.ResolveFirst(new EvaluationContext([], now));
            }
            catch (ExpressionEvaluationException failure)
            {
                errors.Add(new ParseError(start.Id, ParseErrorCodes.InvalidTimer, failure.Message));
                continue;
            }

            if (first is not { } occurrence || (occurrence.Cycle is null && occurrence.DueAt < now))
            {
                continue;
            }

            planned.Add(new PlannedTimerStart(
                new ScheduledTimerStart(start.Id, Pg.Utc(occurrence.DueAt)),
                occurrence.Cycle is { } cycle ? TimerStartPayload.From(cycle).ToJson() : null));
        }

        return (planned, errors);
    }

    private async Task ReplaceTimerStartJobsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string key,
        Guid definitionId,
        List<PlannedTimerStart> planned,
        CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(TimerStartJobs.DeleteOfProcess(tenantId, key));
        foreach (var (start, payload) in planned)
        {
            batch.BatchCommands.Add(
                TimerStartJobs.Insert(tenantId, ids.NewId(), definitionId, start.StartEventId, start.DueAt, payload));
        }

        await batch.ExecuteNonQueryAsync(ct);
    }

    private static async Task LockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string key, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(DefinitionLock.Exclusive, connection, transaction)
        {
            Parameters = { new() { Value = tenantId }, new() { Value = key } },
        };
        await command.ExecuteNonQueryAsync(ct);
    }

    // The load is shared by everyone who asks while it runs, so no caller's token cancels it. It removes its own
    // entry, and no other, when there is nothing to keep.
    private async Task<DeployedDefinition?> LoadAndKeepAsync(
        (string TenantId, Guid Id) key, Lazy<Task<DeployedDefinition?>> entry)
    {
        var keep = false;
        try
        {
            var loaded = await LoadAsync(key.TenantId, key.Id);
            keep = loaded is not null;
            return loaded;
        }
        finally
        {
            if (!keep)
            {
                _cache.TryRemove(KeyValuePair.Create(key, entry));
            }
        }
    }

    private async Task<DeployedDefinition?> LoadAsync(string tenantId, Guid definitionId)
    {
        StoredDefinition? row;
        await using (var connection = await dataSource.OpenConnectionAsync())
        {
            row = await Pg.QuerySingleOrDefaultAsync<StoredDefinition>(connection, new CommandDefinition(
                """
                SELECT key AS Key, version AS Version, xml AS Xml FROM process_definition
                WHERE tenant_id = @tenantId AND id = @definitionId
                """,
                new { tenantId, definitionId }));
        }

        if (row is null)
        {
            return null;
        }

        var parsed = parser.Parse(row.Xml);
        var definition = parsed.Definition ?? throw new InvalidOperationException(
            $"The stored definition {definitionId} ('{row.Key}' version {row.Version}) cannot be parsed: "
            + string.Join("; ", parsed.Errors.Select(error => $"{error.Code} ({error.ElementId}): {error.Message}")));
        return new DeployedDefinition(definitionId, tenantId, row.Key, row.Version, definition);
    }

    private sealed record PlannedTimerStart(ScheduledTimerStart Start, string? PayloadJson);

    private sealed record LatestVersion(Guid Id, int Version, byte[] Hash);

    private sealed record StoredDefinition(string Key, int Version, string Xml);
}
