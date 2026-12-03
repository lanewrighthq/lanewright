namespace Engine.Runtime.History;

public sealed class OutboxOptions
{
    /// <summary>The most outbox rows one round moves into the history.</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>The wait after a round that found fewer than <see cref="BatchSize"/> rows.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal OutboxOptions Validated()
    {
        OptionChecks.Require(BatchSize >= 1, "outbox", $"BatchSize must be at least 1, not {BatchSize}.");
        OptionChecks.Require(
            OptionChecks.IsDelay(PollInterval), "outbox", $"PollInterval must be a positive delay, not {PollInterval}.");
        return this;
    }
}
