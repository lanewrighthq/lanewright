using Engine.LoadTests.Hosting;
using Npgsql;

namespace Engine.LoadTests.Database;

/// <summary>The data source of the tool's own reads: guarded, small, and named, so that its connections are told from the engine's (J17).</summary>
internal static class StatsDataSource
{
    public const string Name = "engine-load-stats";

    // The tool reads a few counts at a time.
    private const int MaxPoolSize = 4;

    // The statistics views of a busy 2 M database answer slowly at the end of a long run; Npgsql's 30 s default cost two
    // 30-minute runs their results.
    private const int CommandTimeoutSeconds = 300;

    /// <summary>How long one statement of the tool may take.</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(CommandTimeoutSeconds);

    /// <param name="requireLoadDatabase">False only in tests, whose databases have the names of the test fixture.</param>
    /// <exception cref="InvalidOperationException">The database is not a load database; nothing was opened.</exception>
    public static NpgsqlDataSource Create(string connectionString, bool requireLoadDatabase = true)
    {
        if (requireLoadDatabase)
        {
            DatabaseGuard.Require(connectionString);
        }

        var settings = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = Name, MaxPoolSize = MaxPoolSize, CommandTimeout = CommandTimeoutSeconds };
        return new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = Name }.Build();
    }
}
