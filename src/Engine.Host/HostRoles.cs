namespace Engine.Host;

/// <summary>What one node of the engine does (K54). Every role prepares the database and serves the health endpoints.</summary>
[Flags]
internal enum HostRoles
{
    None = 0,

    /// <summary>Serves the HTTP API.</summary>
    Api = 1,

    /// <summary>Runs the loops: jobs, the outbox and the maintenance.</summary>
    Worker = 2,
}
