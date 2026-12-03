namespace Engine.Api.Http;

/// <summary>
/// The idempotency key of a command: the header that carries it and the one that marks a replay. The API passes the key
/// through unchanged; the runtime checks and applies it (K71).
/// </summary>
public static class IdempotencyKey
{
    /// <summary>The request header that carries the key.</summary>
    public const string Header = "Idempotency-Key";

    /// <summary>The response header, <c>true</c>, of an answer that repeats the first request's.</summary>
    public const string ReplayedHeader = "Idempotent-Replayed";

    /// <summary>What a client is told of the key; the API description of the header and the operations guide say the same.</summary>
    internal const string Description =
        "Optional, 1 to 128 characters. A key names one command on one target, for the whole tenant, for at least 24 hours "
        + "(the default of `Engine:Maintenance:IdempotencyRetention`). A request whose key was applied before is not run "
        + "again: it gets the first request's status and body, with the header `Idempotent-Replayed: true`. A key is "
        + "matched on the command and its target — the process key for a start; the instance, task or incident id "
        + "otherwise — and never on the body: the same key on the same target with other variables, another business key "
        + "or another reason is a replay of the first request, and its body is ignored. The same key on another command "
        + "or target is refused with 422 `idempotency-key-reused`. After that time the key is forgotten when the "
        + "maintenance runs, and may be used again.";
}
