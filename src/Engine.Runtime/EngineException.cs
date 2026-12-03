namespace Engine.Runtime;

/// <summary>Why the runtime refused a call. The core's own refusals come as <c>ExecutionException</c>.</summary>
public enum EngineErrorCode
{
    /// <summary>The tenant has deployed no process with the key.</summary>
    DefinitionNotFound,

    /// <summary>The tenant has no instance with the id, active or ended.</summary>
    InstanceNotFound,

    /// <summary>
    /// The command brings variables that would grow the stored state beyond
    /// <see cref="Commands.CommandProcessorOptions.MaxStateBytes"/>. Nothing was stored.
    /// </summary>
    StateTooLarge,

    /// <summary>
    /// Other commands changed the instance every time this one was about to be stored, more often than
    /// <see cref="Commands.CommandProcessorOptions.MaxConflictRetries"/> allows. Nothing was stored; it may be sent again.
    /// </summary>
    TooManyConflicts,

    /// <summary>
    /// An argument the engine cannot use: an empty tenant, an idempotency key that is empty, too long or not
    /// storable, or text with a character PostgreSQL cannot store (U+0000, or half of a surrogate pair).
    /// </summary>
    InvalidInput,

    /// <summary>
    /// The idempotency key was used before for another request; a key names one command for one target. Nothing was
    /// stored, and the request is not run.
    /// </summary>
    IdempotencyKeyReused,
}

/// <summary>The runtime refused the call; nothing was stored.</summary>
public sealed class EngineException(EngineErrorCode code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public EngineErrorCode Code { get; } = code;
}
