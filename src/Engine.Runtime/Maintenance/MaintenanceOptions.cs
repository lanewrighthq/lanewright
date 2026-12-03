namespace Engine.Runtime.Maintenance;

public sealed class MaintenanceOptions
{
    /// <summary>How often the maintenance runs.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How many months after the current one have their partitions ready.</summary>
    public int MonthsAhead { get; set; } = 2;

    /// <summary>How many full months before the current one the history and the summaries are kept.</summary>
    public int RetentionMonths { get; set; } = 12;

    /// <summary>How long an idempotency key keeps a repeated command from running again.</summary>
    public TimeSpan IdempotencyRetention { get; set; } = TimeSpan.FromHours(24);

    /// <summary>The most expired idempotency keys one statement deletes.</summary>
    public int DeleteBatchSize { get; set; } = 10_000;

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal MaintenanceOptions Validated()
    {
        const string owner = "maintenance";
        OptionChecks.Require(
            OptionChecks.IsDelay(Interval), owner, $"Interval must be a positive delay, not {Interval}.");
        // The month after this one has to be ready, or the partition health check complains.
        OptionChecks.Require(MonthsAhead >= 1, owner, $"MonthsAhead must be at least 1, not {MonthsAhead}.");
        OptionChecks.Require(
            RetentionMonths >= 1, owner, $"RetentionMonths must be at least 1, not {RetentionMonths}.");
        OptionChecks.Require(
            IdempotencyRetention > TimeSpan.Zero,
            owner,
            $"IdempotencyRetention must be positive, not {IdempotencyRetention}.");
        OptionChecks.Require(
            DeleteBatchSize >= 1, owner, $"DeleteBatchSize must be at least 1, not {DeleteBatchSize}.");
        return this;
    }
}
