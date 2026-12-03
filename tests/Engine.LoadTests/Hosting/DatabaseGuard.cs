using System.Text.RegularExpressions;
using Npgsql;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// The tool connects to load databases only (K109, review focus 3): a database whose name starts with <see cref="Prefix"/>,
/// never the shared server on this machine. Every verb calls this before it opens a connection. The messages name the
/// rule and never the connection string.
/// </summary>
internal static partial class DatabaseGuard
{
    public const string Prefix = "engine_load_";

    /// <summary>The longest part of a name after <see cref="Prefix"/>.</summary>
    public const int MaxSuffixLength = 40;

    /// <summary>The names the guard accepts; <c>env/load.ps1</c> checks the same pattern.</summary>
    public const string NamePattern = "^engine_load_[a-z0-9_]{1,40}$";

    /// <summary>The databases the seeder fills and the runs clone; a run never starts on one (J19).</summary>
    public const string TemplatePrefix = Prefix + "seed_";

    /// <summary>The port of PostgreSQL's default installation: the owner's shared server when the host is this machine (J21).</summary>
    public const int SharedServerPort = 5432;

    /// <exception cref="InvalidOperationException">The database name is outside the prefix, or the server is this machine's shared one.</exception>
    public static void Require(string connectionString)
    {
        var settings = Parse(connectionString);
        if (settings.Database is not { } database || !Name().IsMatch(database))
        {
            throw new InvalidOperationException(
                $"The load tool connects only to a database whose name matches {NamePattern}; this connection string does not name one.");
        }

        if (settings.Port == SharedServerPort && IsThisMachine(settings.Host))
        {
            throw new InvalidOperationException(
                $"The load tool never connects to port {SharedServerPort} of this machine: that is the shared PostgreSQL server.");
        }
    }

    /// <summary>The guard of <see cref="Require"/>, and the database must not be a template.</summary>
    /// <exception cref="InvalidOperationException">The database is outside the prefix, or a seeded template.</exception>
    public static void RequireRunnable(string connectionString)
    {
        Require(connectionString);
        if (Parse(connectionString).Database!.StartsWith(TemplatePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The database is a seeded template (its name starts with {TemplatePrefix}): clone it and run on the clone.");
        }
    }

    /// <exception cref="InvalidOperationException">The name does not match <see cref="NamePattern"/>.</exception>
    public static void RequireName(string database)
    {
        if (!Name().IsMatch(database))
        {
            throw new InvalidOperationException($"A load database name matches {NamePattern}.");
        }
    }

    [GeneratedRegex(NamePattern, RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    // The parser's own message would quote the text it could not read, which may hold the password.
    private static NpgsqlConnectionStringBuilder Parse(string connectionString)
    {
        try
        {
            return new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception failure) when (failure is ArgumentException or FormatException or InvalidCastException)
        {
            throw new InvalidOperationException("The connection string cannot be read; the load tool does not connect with it.");
        }
    }

    // A list of hosts counts as this machine when any of them is: the driver may pick it.
    private static bool IsThisMachine(string? hosts) =>
        string.IsNullOrWhiteSpace(hosts)
        || hosts.Split(',', StringSplitOptions.TrimEntries).Any(host => host.StartsWith('/') || Loopback.IsHost(host));
}
