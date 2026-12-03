using Engine.LoadTests.Hosting;
using Npgsql;

namespace Engine.LoadTests.Database;

/// <summary>The data source of the tool's own reads: guarded, small, and named, so that its connections are told from the engine's (J17).</summary>
internal static class StatsDataSource
{
    public const string Name = "engine-load-stats";

    // The tool reads a few counts at a time.
    private const int MaxPoolSize = 4;

    /// <param name="requireLoadDatabase">False only in tests, whose databases have the names of the test fixture.</param>
    /// <exception cref="InvalidOperationException">The database is not a load database; nothing was opened.</exception>
    public static NpgsqlDataSource Create(string connectionString, bool requireLoadDatabase = true)
    {
        if (requireLoadDatabase)
        {
            DatabaseGuard.Require(connectionString);
        }

        var settings = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = Name, MaxPoolSize = MaxPoolSize };
        return new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = Name }.Build();
    }
}
