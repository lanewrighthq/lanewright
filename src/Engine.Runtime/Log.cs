using Microsoft.Extensions.Logging;

namespace Engine.Runtime;

/// <summary>Every log message of the runtime.</summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Warning,
        Message = "Attempt {Attempt} of job {JobId} ({TenantId}, element {ElementId}) failed: {Failure}")]
    public static partial void JobAttemptFailed(
        ILogger logger, Exception? exception, string tenantId, Guid jobId, string elementId, int attempt, string failure);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Error,
        Message = "Job {JobId} ({TenantId}) failed in the engine; it is tried again at {DueAt} without using up a retry")]
    public static partial void JobEngineFailure(ILogger logger, Exception exception, string tenantId, Guid jobId, DateTimeOffset dueAt);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Warning,
        Message = "Job {JobId} ({TenantId}) could not be given back after a failure; it is taken again when its lease ends at {LockedUntil}")]
    public static partial void JobRescheduleFailed(
        ILogger logger, Exception exception, string tenantId, Guid jobId, DateTimeOffset lockedUntil);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Information,
        Message = "The lease on job {JobId} ({TenantId}) ran out while it ran; nothing was stored, the worker that holds it now decides")]
    public static partial void JobLeaseLost(ILogger logger, string tenantId, Guid jobId);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Error, Message = "A round of the job executor failed; the next one follows")]
    public static partial void JobRoundFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Warning,
        Message = "The handler of job {JobId} ({TenantId}) did not stop when its time was up; the attempt failed and the handler is left to end on its own")]
    public static partial void JobHandlerAbandoned(ILogger logger, string tenantId, Guid jobId);

    [LoggerMessage(
        EventId = 1007,
        Level = LogLevel.Information,
        Message = "The abandoned handler of job {JobId} ({TenantId}) has ended ({Status}); its outcome was not used")]
    public static partial void AbandonedHandlerEnded(ILogger logger, Exception? exception, string tenantId, Guid jobId, TaskStatus status);

    [LoggerMessage(
        EventId = 1008,
        Level = LogLevel.Warning,
        Message = "The timer start cycle of {DefinitionKey} ({TenantId}, element {ElementId}) stops: its next time cannot be computed")]
    public static partial void TimerStartCycleStopped(ILogger logger, string tenantId, string definitionKey, string elementId);

    [LoggerMessage(
        EventId = 1009,
        Level = LogLevel.Information,
        Message = "Timer start job {JobId} ({TenantId}) was gone: another worker fired it, or a new version cancelled it")]
    public static partial void TimerStartJobGone(ILogger logger, string tenantId, Guid jobId);

    [LoggerMessage(
        EventId = 1010,
        Level = LogLevel.Error,
        Message = "{Count} outbox rows could not be read; they were set aside as '{Kind}' and need to be looked at")]
    public static partial void OutboxRowsSetAside(ILogger logger, int count, string kind);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Error, Message = "A round of the outbox dispatcher failed; the next one follows")]
    public static partial void OutboxRoundFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Error, Message = "A round of the maintenance failed; the next one follows")]
    public static partial void MaintenanceRoundFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1013,
        Level = LogLevel.Error,
        Message = "Some partitions could not be created; until they are, their rows go to the default partitions")]
    public static partial void PartitionsBlocked(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Information, Message = "Dropped the expired partitions {Partitions}")]
    public static partial void PartitionsDropped(ILogger logger, IReadOnlyList<string> partitions);

    [LoggerMessage(
        EventId = 1015,
        Level = LogLevel.Error,
        Message = "The history refused outbox row {RowId} ({TenantId}); it was set aside as '{Kind}' and needs to be looked at")]
    public static partial void OutboxRowFailed(ILogger logger, Exception exception, long rowId, string tenantId, string kind);

    [LoggerMessage(
        EventId = 1016,
        Level = LogLevel.Warning,
        Message = "Expired partitions could not be locked to be dropped; a later round tries again")]
    public static partial void PartitionDropDeferred(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1017,
        Level = LogLevel.Error,
        Message = "The partitions could not be prepared at start-up; the host starts, and the maintenance tries again")]
    public static partial void PartitionPreparationFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1018,
        Level = LogLevel.Warning,
        Message = "The outbox backlog could not be measured; the gauges keep their last values")]
    public static partial void OutboxBacklogNotMeasured(ILogger logger, Exception exception);
}
