using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.History;

/// <summary>
/// Dispatches while the host runs: a batch that came out full is followed by the next at once, and anything else
/// by a wait of <see cref="OutboxOptions.PollInterval"/>. A failed batch is logged and tried again (F4).
/// </summary>
internal sealed class OutboxDispatcherService(
    OutboxDispatcher dispatcher, TimeProvider time, IOptions<OutboxOptions> options, ILogger<OutboxDispatcherService> logger)
    : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => PollingLoop.RunAsync(
        async ct => (await dispatcher.DispatchOnceAsync(ct)).Rows >= _options.BatchSize,
        _options.PollInterval,
        time,
        failure => Log.OutboxRoundFailed(logger, failure),
        stoppingToken);
}
