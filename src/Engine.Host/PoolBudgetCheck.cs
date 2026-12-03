using Engine.Persistence;
using Engine.Runtime.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Host;

/// <summary>
/// Warns, once at start, when this node's pool is larger than the server allows its ordinary roles (K55). It never
/// keeps the host from starting: a server that cannot be asked is logged, and the node runs on.
/// </summary>
/// <remarks>Registered after the runtime, so that it starts after the database is prepared.</remarks>
internal sealed class PoolBudgetCheck(DatabaseProbe database, IOptions<EngineOptions> engine, ILogger<PoolBudgetCheck> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (engine.Value.MaxPoolSize is not { } poolSize)
        {
            return;
        }

        try
        {
            var limits = await database.GetConnectionLimitsAsync(cancellationToken);
            if (poolSize > limits.Available)
            {
                Log.PoolExceedsServer(logger, poolSize, limits.Available, limits.MaxConnections, limits.ReservedConnections);
            }
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            Log.PoolBudgetUnchecked(logger, failure, poolSize);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
