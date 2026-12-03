using System.Data;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace Engine.Persistence.Migrations;

/// <summary>
/// Brings a database up to the engine's schema by running the SQL scripts embedded in this assembly, in the
/// order of their numbers. Any number of nodes may call it at the same time.
/// </summary>
/// <remarks>
/// A database that holds migrations this assembly does not know is accepted: in a rolling deployment the old
/// nodes keep running against the newer schema. That is safe only while migrations just expand the schema, so
/// that older code still works with it.
/// </remarks>
public sealed class SchemaMigrator(NpgsqlDataSource dataSource, TimeProvider time)
{
    /// <summary>The PostgreSQL advisory lock that one migration at a time holds.</summary>
    public const long AdvisoryLockKey = 724_001;

    private const string ResourcePrefix = "Engine.Persistence.Migrations.Scripts.";
    private const string ResourceSuffix = ".sql";

    // Where an exception carries the one the unlock after it threw.
    private const string UnlockFailureKey = "Engine.UnlockFailure";


    /// <returns>How many scripts this call applied.</returns>
    /// <exception cref="InvalidOperationException">A script that was applied before has changed since.</exception>
    public async Task<int> MigrateAsync(CancellationToken ct = default)
    {
        var scripts = LoadScripts();
        await using var connection = await dataSource.OpenConnectionAsync(ct);

        // No command timeout here or below: another node may hold the lock for a long migration. The token cancels.
        await Pg.ExecuteAsync(connection, new CommandDefinition(
            "SELECT pg_advisory_lock(@key)", new { key = AdvisoryLockKey }, commandTimeout: 0, cancellationToken: ct));
        int applied;
        try
        {
            applied = await ApplyPendingAsync(connection, scripts, ct);
        }
        catch (Exception failure)
        {
            // The failure is what the caller has to see; one from the unlock travels with it.
            try
            {
                await UnlockAsync(connection);
            }
            catch (Exception unlockFailure)
            {
                failure.Data[UnlockFailureKey] = unlockFailure;
            }

            throw;
        }

        await UnlockAsync(connection);
        return applied;
    }

    private static async Task UnlockAsync(NpgsqlConnection connection)
    {
        // A broken connection has lost its session, and the lock with it.
        if (connection.State == ConnectionState.Open)
        {
            await Pg.ExecuteAsync(connection, new CommandDefinition("SELECT pg_advisory_unlock(@key)", new { key = AdvisoryLockKey }));
        }
    }

    private async Task<int> ApplyPendingAsync(NpgsqlConnection connection, IReadOnlyList<Script> scripts, CancellationToken ct)
    {
        // The runner's own table, the only one without a tenant.
        await Pg.ExecuteAsync(connection, new CommandDefinition(
            """
            CREATE TABLE IF NOT EXISTS schema_migration (
                version    integer     PRIMARY KEY,
                name       text        NOT NULL,
                checksum   bytea       NOT NULL,
                applied_at timestamptz NOT NULL
            )
            """,
            cancellationToken: ct));
        var applied = (await Pg.QueryAsync<AppliedScript>(connection, new CommandDefinition(
                "SELECT version AS Version, checksum AS Checksum FROM schema_migration", cancellationToken: ct)))
            .ToDictionary(row => row.Version, row => row.Checksum);

        var count = 0;
        foreach (var script in scripts)
        {
            if (applied.TryGetValue(script.Version, out var checksum))
            {
                if (!checksum.AsSpan().SequenceEqual(script.Checksum))
                {
                    throw new InvalidOperationException(
                        $"The migration script '{script.Name}' has changed since it was applied. "
                        + "An applied script is never edited; add a new one.");
                }

                continue;
            }

            await ApplyAsync(connection, script, ct);
            count++;
        }

        return count;
    }

    // The script and the row that records it commit together.
    private async Task ApplyAsync(NpgsqlConnection connection, Script script, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var command = new NpgsqlCommand(script.Sql, connection, transaction) { CommandTimeout = 0 })
        {
            await command.ExecuteNonQueryAsync(ct);
        }

        await Pg.ExecuteAsync(connection, new CommandDefinition(
            """
            INSERT INTO schema_migration (version, name, checksum, applied_at)
            VALUES (@Version, @Name, @Checksum, @appliedAt)
            """,
            new { script.Version, script.Name, script.Checksum, appliedAt = Pg.Utc(time.GetUtcNow()) },
            transaction,
            cancellationToken: ct));
        await transaction.CommitAsync(ct);
    }

    private static List<Script> LoadScripts()
    {
        var assembly = typeof(SchemaMigrator).Assembly;
        return LoadScripts(assembly.GetManifestResourceNames()
            .Where(resource => resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                && resource.EndsWith(ResourceSuffix, StringComparison.Ordinal))
            .Select(resource => (resource[ResourcePrefix.Length..^ResourceSuffix.Length], ReadResource(assembly, resource))));
    }

    private static byte[] ReadResource(Assembly assembly, string resource)
    {
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>The scripts in the order of their numbers.</summary>
    /// <param name="named">Each script's name, without the extension, and its bytes.</param>
    /// <exception cref="InvalidOperationException">A name is not NNNN_name, or two have the same number.</exception>
    internal static List<Script> LoadScripts(IEnumerable<(string Name, byte[] Content)> named)
    {
        var scripts = new List<Script>();
        foreach (var (name, content) in named)
        {
            using var reader = new StreamReader(new MemoryStream(content));
            scripts.Add(new Script(VersionOf(name), name, reader.ReadToEnd(), SHA256.HashData(content)));
        }

        // By name among equal numbers, so that the message below does not depend on the order of the input.
        scripts.Sort((left, right) => left.Version != right.Version
            ? left.Version.CompareTo(right.Version)
            : string.CompareOrdinal(left.Name, right.Name));
        for (var i = 1; i < scripts.Count; i++)
        {
            if (scripts[i].Version == scripts[i - 1].Version)
            {
                throw new InvalidOperationException(
                    $"The migration scripts '{scripts[i - 1].Name}' and '{scripts[i].Name}' have the same number.");
            }
        }

        return scripts;
    }

    // A script is named NNNN_name.
    private static int VersionOf(string name) =>
        name.Length > 5
        && name[4] == '_'
        && int.TryParse(name.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : throw new InvalidOperationException($"The migration script '{name}' is not named NNNN_name.sql.");

    internal sealed record Script(int Version, string Name, string Sql, byte[] Checksum);

    private sealed record AppliedScript(int Version, byte[] Checksum);
}
