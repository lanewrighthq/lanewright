using Engine.Persistence.Migrations;
using Engine.Persistence.Partitions;
using Engine.Runtime.Maintenance;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Hosting;

/// <summary>
/// Prepares the database before anything else of the host runs: brings the schema up to date (unless
/// <see cref="EngineOptions.MigrateOnStartup"/> is off) and creates the monthly partitions. Without partitions, the
/// first rows of a month would go to the default partition and keep that month's partition from ever being created.
/// </summary>
/// <remarks>
/// Only a failed migration keeps the host from starting. A failure to prepare the partitions is logged and the host
/// starts: rows then go to the default partitions, which the partition health check reports (F5), and the
/// maintenance tries again. The maintenance options are checked here too, so that a host without the worker role
/// does not prepare too few months unnoticed.
/// </remarks>
/// <exception cref="ArgumentException">A maintenance option is out of range.</exception>
internal sealed class DatabasePreparationService(
    SchemaMigrator migrator,
    PartitionMaintenance partitions,
    TimeProvider time,
    IOptions<EngineOptions> engine,
    IOptions<MaintenanceOptions> maintenance,
    ILogger<DatabasePreparationService> logger) : IHostedService
{
    private readonly MaintenanceOptions _maintenance = maintenance.Value.Validated();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (engine.Value.MigrateOnStartup)
        {
            await migrator.MigrateAsync(cancellationToken);
        }

        try
        {
            await partitions.EnsureAsync(time.GetUtcNow(), _maintenance.MonthsAhead, cancellationToken);
        }
        catch (BlockedPartitionsException blocked)
        {
            Log.PartitionsBlocked(logger, blocked);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            Log.PartitionPreparationFailed(logger, failure);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
