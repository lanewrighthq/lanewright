using Engine.Runtime.Jobs;

namespace Engine.Host;

/// <summary>
/// The size of a node's connection pool when <c>Engine:MaxPoolSize</c> is not set (K55).
/// <code>
/// Per node:  pool = A + W            (Engine:MaxPoolSize, when set, replaces the sum)
///            A = 32                                         if the node has the api role, else 0
///            W = Jobs:MaxConcurrency + Jobs:TimerConcurrency + 4   if it has the worker role, else 0
///                (4 = job acquisition, outbox dispatcher, maintenance, health checks)
/// Cluster:   Σ pool over every node that can run at once (include the rolling-deploy surge)
///              ≤ max_connections − superuser_reserved_connections − reserved_connections − 10
///                (10 = migrations, psql sessions, monitoring, replication)
/// Example:   max_connections 200, 4 api+worker nodes + 1 surge node at the defaults:
///            5 × (32 + 16 + 4 + 4) = 280 > 200 − 3 − 0 − 10 = 187  →  set Engine:MaxPoolSize = 37 (5 × 37 = 185)
/// Sizing:    an api node holds a connection ~2 round trips per command; at 4000 commands/s and ~4 ms held,
///            the cluster needs about 16 busy connections (Little's law), so 32 per api node is headroom, not need.
/// </code>
/// </summary>
internal static class PoolSizing
{
    public const int ApiConnections = 32;

    /// <summary>Job acquisition, the outbox dispatcher, the maintenance and the health checks.</summary>
    public const int WorkerOverhead = 4;

    public static int For(HostRoles roles, JobExecutorOptions jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        var api = roles.HasFlag(HostRoles.Api) ? ApiConnections : 0;
        var worker = roles.HasFlag(HostRoles.Worker) ? jobs.MaxConcurrency + jobs.TimerConcurrency + WorkerOverhead : 0;
        return api + worker;
    }
}
