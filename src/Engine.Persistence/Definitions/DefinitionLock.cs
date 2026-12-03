namespace Engine.Persistence.Definitions;

/// <summary>
/// The advisory lock on the versions of one process of one tenant, held to the end of the transaction. A
/// deployment takes it exclusively; firing a timer start event takes it shared. The parameters are
/// positional: <c>$1</c> is the tenant, <c>$2</c> the process key.
/// </summary>
internal static class DefinitionLock
{
    public const string Exclusive = "SELECT pg_advisory_xact_lock(hashtextextended('def:' || $1 || chr(31) || $2, 0))";
    public const string Shared = "SELECT pg_advisory_xact_lock_shared(hashtextextended('def:' || $1 || chr(31) || $2, 0))";
}
