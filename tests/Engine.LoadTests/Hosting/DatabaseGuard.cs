using System.Text.RegularExpressions;
using Npgsql;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// The tool connects to load databases only (K109, review focus 3): a database whose name starts with <see cref="Prefix"/>.
/// The server is this machine's shared PostgreSQL service (T10), so the name is the rule: nothing outside the prefix is opened.
/// Every verb calls this before it opens a connection. The messages name the rule and never the connection string.
/// </summary>
internal static partial class DatabaseGuard
{
    public const string Prefix = "engine_load_";

    // The longest part of a name after the prefix, as text: a constant pattern is built from constant strings only.
    private const string MaxSuffixText = "40";

    /// <summary>The longest part of a name after <see cref="Prefix"/>.</summary>
    public static readonly int MaxSuffixLength = int.Parse(MaxSuffixText, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The names the guard accepts; <c>env/load.ps1</c> checks the same pattern. <c>\z</c>, not <c>$</c>, which also matches before a final newline.</summary>
    public const string NamePattern = "^" + Prefix + "[a-z0-9_]{1," + MaxSuffixText + "}\\z";

    /// <summary>The databases the seeder fills and the runs clone; a run never starts on one (J19).</summary>
    public const string TemplatePrefix = Prefix + "seed_";

    /// <exception cref="InvalidOperationException">The database name is outside the prefix.</exception>
    public static void Require(string connectionString)
    {
        var settings = Parse(connectionString);
        if (settings.Database is not { } database || !Name().IsMatch(database))
        {
            throw new InvalidOperationException(
                $"The load tool connects only to a database whose name matches {NamePattern}; this connection string does not name one.");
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
}
