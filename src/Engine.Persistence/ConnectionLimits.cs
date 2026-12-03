namespace Engine.Persistence;

/// <summary>What the server allows, from its settings (<see cref="DatabaseProbe.GetConnectionLimitsAsync"/>).</summary>
/// <param name="MaxConnections"><c>max_connections</c>.</param>
/// <param name="ReservedConnections">
/// The connections kept back from ordinary roles: <c>superuser_reserved_connections</c> and, from PostgreSQL 16 on,
/// <c>reserved_connections</c>.
/// </param>
public sealed record ConnectionLimits(int MaxConnections, int ReservedConnections)
{
    /// <summary>The connections ordinary roles may hold, all nodes together.</summary>
    public int Available => MaxConnections - ReservedConnections;
}
