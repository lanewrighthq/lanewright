using System.Diagnostics.Metrics;
using Engine.Core.Execution;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// The names of the instruments and tags the tool reads, written once (J17). The engine's names are literals in its own code, and
/// Npgsql's and the framework's are theirs: <c>MiniRunTests</c> fails when one of these is not emitted by a node.
/// </summary>
internal static class InstrumentNames
{
    // The engine's meter.
    public const string Commands = "engine.commands";
    public const string CommandDuration = "engine.command.duration";
    public const string CommandConflicts = "engine.command.conflicts";
    public const string JobsAcquired = "engine.jobs.acquired";
    public const string JobDelay = "engine.job.delay";
    public const string OutboxDispatched = "engine.outbox.dispatched";

    // The framework's and the driver's.
    public const string HttpRequestDuration = "http.server.request.duration";
    public const string DbOperationDuration = "db.client.operation.duration";
    public const string DbPendingRequests = "db.client.connection.pending_requests";
    public const string DbTimeouts = "db.client.connection.timeouts";

    // The tool's own meter: the lane delay of the load handler (J8).
    public const string HandlerLag = "load.handler.lag";

    /// <summary>The name Npgsql gives the data source of the engine; the tool's own data source has another name (J17).</summary>
    public const string EnginePool = "engine";

    public static class Tags
    {
        public const string Command = "command";
        public const string Outcome = "outcome";
        public const string Kind = "kind";
        public const string PoolName = "db.client.connection.pool.name";
        public const string Tenant = "tenant";
    }

    /// <summary>The value of the <see cref="Tags.Outcome"/> tag of a command that was carried out and stored.</summary>
    public const string AppliedOutcome = "applied";

    /// <summary>The value of the <see cref="Tags.Kind"/> tag of the jobs of timers (<c>StoredJobKind.Timer</c>).</summary>
    public static readonly string TimerKind = nameof(Engine.Persistence.Jobs.StoredJobKind.Timer);

    // The commands of each share of the mix (spec 5.11); a command in none of the first three is "other".
    public static readonly string[] StartCommands = [nameof(StartInstance)];
    public static readonly string[] CompleteCommands = [nameof(CompleteUserTask)];
    public static readonly string[] TimerJobCommands = [nameof(FireTimer), nameof(CompleteJob), nameof(FailJob)];
}

/// <summary>The instruments the load host itself owns.</summary>
internal static class LoadInstruments
{
    public const string MeterName = "Engine.LoadTests";

    // One meter for the process: the handler records into it, the host's listener reads it.
    private static readonly Meter LoadMeter = new(MeterName);

    /// <summary>How long after a completion was sent its service job reached the handler, by tenant (J8).</summary>
    public static readonly Histogram<double> HandlerLag =
        LoadMeter.CreateHistogram<double>(InstrumentNames.HandlerLag, "s", "From the send of a completion to the start of its service handler.");
}
