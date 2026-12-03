namespace Engine.Runtime.Commands;

public sealed class CommandProcessorOptions
{
    /// <summary>The longest idempotency key, in UTF-16 code units.</summary>
    public const int MaxIdempotencyKeyLength = 128;

    /// <summary>
    /// The largest state, in bytes of its stored JSON, that a command bringing variables may grow it to. Other
    /// commands are never refused for size, and one that makes an oversized state smaller is accepted.
    /// </summary>
    public int MaxStateBytes { get; set; } = 262_144;

    /// <summary>How often a command is run again because another one changed the instance first.</summary>
    public int MaxConflictRetries { get; set; } = 10;

    /// <summary>The wait before the first retry; it doubles with each further one, up to <see cref="ConflictBackoffMax"/>.</summary>
    /// <remarks>The wait is a random part of this (full jitter), so that colliding commands drift apart.</remarks>
    public TimeSpan ConflictBackoffBase { get; set; } = TimeSpan.FromMilliseconds(5);

    public TimeSpan ConflictBackoffMax { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal CommandProcessorOptions Validated()
    {
        Require(MaxStateBytes >= 1, $"MaxStateBytes must be at least 1, not {MaxStateBytes}.");
        Require(MaxConflictRetries >= 0, $"MaxConflictRetries must not be negative, not {MaxConflictRetries}.");
        Require(ConflictBackoffBase >= TimeSpan.Zero, $"ConflictBackoffBase must not be negative, not {ConflictBackoffBase}.");
        Require(
            ConflictBackoffMax >= ConflictBackoffBase,
            $"ConflictBackoffMax ({ConflictBackoffMax}) must not be below ConflictBackoffBase ({ConflictBackoffBase}).");
        return this;

        static void Require(bool valid, string problem) => OptionChecks.Require(valid, "command processor", problem);
    }
}
