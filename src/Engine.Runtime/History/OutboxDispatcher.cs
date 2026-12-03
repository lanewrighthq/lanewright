using Engine.Persistence.Outbox;
using Engine.Runtime.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.History;

/// <summary>Moves the history waiting in the outbox into the history table, a batch at a time.</summary>
/// <remarks>Any number of nodes may dispatch at once: each batch takes rows no other holds.</remarks>
internal sealed class OutboxDispatcher
{
    private readonly OutboxStore _outbox;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly EngineMetrics _metrics;
    private readonly ILogger<OutboxDispatcher> _logger;

    /// <exception cref="ArgumentException">An option is out of range.</exception>
    public OutboxDispatcher(
        OutboxStore outbox,
        IOptions<OutboxOptions> options,
        TimeProvider time,
        EngineMetrics metrics,
        ILogger<OutboxDispatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Validated();
        _outbox = outbox;
        _time = time;
        _metrics = metrics;
        _logger = logger;
    }

    /// <summary>
    /// One batch. Rows that cannot be read or that the history refuses are set aside, and logged as errors; the
    /// backlog gauges are then brought up to date. Rows set aside are no part of the backlog (F16).
    /// </summary>
    public async Task<DispatchResult> DispatchOnceAsync(CancellationToken ct = default)
    {
        var result = await _outbox.DispatchHistoryAsync(_options.BatchSize, ct);
        var unreadable = result.SetAside - result.Failed.Count;
        if (unreadable > 0)
        {
            Log.OutboxRowsSetAside(_logger, unreadable, OutboxStore.SetAsideKind);
        }

        foreach (var row in result.Failed)
        {
            Log.OutboxRowFailed(_logger, row.Failure, row.Id, row.TenantId, OutboxStore.FailedKind);
        }

        _metrics.HistoryDispatched(result.Events);
        await MeasureBacklogAsync(ct);
        return result;
    }

    // The batch is stored: a failing measurement must not make the round look as if it had failed.
    private async Task MeasureBacklogAsync(CancellationToken ct)
    {
        try
        {
            _metrics.BacklogMeasured(await _outbox.GetBacklogAsync(_time.GetUtcNow(), ct));
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            Log.OutboxBacklogNotMeasured(_logger, failure);
        }
    }
}
