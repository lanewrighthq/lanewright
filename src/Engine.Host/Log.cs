using Microsoft.Extensions.Logging;

namespace Engine.Host;

/// <summary>Every log message of the host.</summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Warning,
        Message = "The connection pool of this node ({PoolSize}) is larger than the {Available} connections the server leaves "
            + "to ordinary roles ({MaxConnections} allowed, {Reserved} reserved); a cluster of such nodes can exhaust the server. "
            + "Set Engine:MaxPoolSize, see docs/operations/engine-host.md")]
    public static partial void PoolExceedsServer(ILogger logger, int poolSize, int available, int maxConnections, int reserved);

    [LoggerMessage(
        EventId = 2002,
        Level = LogLevel.Warning,
        Message = "The connection pool of this node ({PoolSize}) could not be compared with the server's limits")]
    public static partial void PoolBudgetUnchecked(ILogger logger, Exception exception, int poolSize);
}
