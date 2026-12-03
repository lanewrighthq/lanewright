using Engine.Persistence.Instances;
using Engine.Persistence.Partitions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Maintenance;

/// <summary>
/// The upkeep of the database: the partitions of the coming months are made ready, expired ones are dropped, and old
/// idempotency keys deleted. Any number of nodes may run it at once.
/// </summary>
internal sealed class EngineMaintenance
{
    private readonly PartitionMaintenance _partitions;
    private readonly IdempotencyKeyStore _keys;
    private readonly TimeProvider _time;
    private readonly MaintenanceOptions _options;
    private readonly ILogger<EngineMaintenance> _logger;

    /// <exception cref="ArgumentException">An option is out of range.</exception>
    public EngineMaintenance(
        PartitionMaintenance partitions,
        IdempotencyKeyStore keys,
        TimeProvider time,
        IOptions<MaintenanceOptions> options,
        ILogger<EngineMaintenance> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Validated();
        _partitions = partitions;
        _keys = keys;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// One round. Partitions that cannot be created are logged as an error, and the round goes on (F5): a missing
    /// month only makes the partition health check complain. A drop that cannot lock its table is logged and left
    /// for a later round (K38); the old keys are deleted all the same.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        try
        {
            await _partitions.EnsureAsync(now, _options.MonthsAhead, ct);
        }
        catch (BlockedPartitionsException blocked)
        {
            Log.PartitionsBlocked(_logger, blocked);
        }

        try
        {
            var dropped = await _partitions.DropExpiredAsync(now, _options.RetentionMonths, ct);
            if (dropped.Count > 0)
            {
                Log.PartitionsDropped(_logger, dropped);
            }
        }
        catch (BlockedPartitionsException locked)
        {
            Log.PartitionDropDeferred(_logger, locked);
        }

        var cutoff = now - _options.IdempotencyRetention;
        while (await _keys.DeleteOlderThanAsync(cutoff, _options.DeleteBatchSize, ct) > 0)
        {
            // A batch at a time, so that no statement holds many locks for long.
        }
    }
}
