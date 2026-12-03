using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Maintenance;

/// <summary>
/// Runs the maintenance when the host starts, then every <see cref="MaintenanceOptions.Interval"/>. A failed round is
/// logged, and the next one follows (F4).
/// </summary>
internal sealed class MaintenanceService(
    EngineMaintenance maintenance, TimeProvider time, IOptions<MaintenanceOptions> options, ILogger<MaintenanceService> logger)
    : BackgroundService
{
    private readonly MaintenanceOptions _options = options.Value;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => PollingLoop.RunAsync(
        async ct =>
        {
            await maintenance.RunOnceAsync(ct);
            return false;
        },
        _options.Interval,
        time,
        failure => Log.MaintenanceRoundFailed(logger, failure),
        stoppingToken);
}
