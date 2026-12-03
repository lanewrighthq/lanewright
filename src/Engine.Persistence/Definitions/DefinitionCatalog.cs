using Dapper;
using Npgsql;

namespace Engine.Persistence.Definitions;

/// <summary>One deployed version of a process, as the API lists it.</summary>
public sealed record DefinitionSummary(Guid Id, string Key, int Version, string? Name, DateTimeOffset DeployedAt);

/// <summary>
/// Reads the deployed definitions as they are stored: the summary and the document, without parsing it. Where
/// <see cref="DefinitionStore"/> serves the engine, this serves the API's reads.
/// </summary>
public sealed class DefinitionCatalog(NpgsqlDataSource dataSource)
{
    // One query for both reads; a version of null means the latest.
    private const string LatestOrGiven =
        """
        FROM process_definition
        WHERE tenant_id = @tenantId AND key = @key AND (@version::int IS NULL OR version = @version)
        ORDER BY version DESC
        LIMIT 1
        """;

    private const string SummarySql = "SELECT id AS Id, key AS Key, version AS Version, name AS Name, deployed_at AS DeployedAt " + LatestOrGiven;

    private const string XmlSql = "SELECT xml " + LatestOrGiven;

    /// <param name="version">The version to read; <c>null</c> for the latest.</param>
    /// <returns>The version, or <c>null</c> if the tenant has no such process or version.</returns>
    public Task<DefinitionSummary?> FindAsync(string tenantId, string key, int? version, CancellationToken ct = default) =>
        QueryAsync<DefinitionSummary>(SummarySql, tenantId, key, version, ct);

    /// <param name="version">The version to read; <c>null</c> for the latest.</param>
    /// <returns>The document exactly as it was deployed, or <c>null</c> if the tenant has no such process or version.</returns>
    public Task<string?> FindXmlAsync(string tenantId, string key, int? version, CancellationToken ct = default) =>
        QueryAsync<string>(XmlSql, tenantId, key, version, ct);

    private async Task<T?> QueryAsync<T>(string sql, string tenantId, string key, int? version, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(tenantId);
        ArgumentNullException.ThrowIfNull(key);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await Pg.QuerySingleOrDefaultAsync<T>(connection, new CommandDefinition(
            sql, new { tenantId, key, version }, cancellationToken: ct));
    }
}
