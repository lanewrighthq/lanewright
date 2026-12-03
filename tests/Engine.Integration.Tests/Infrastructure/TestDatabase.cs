using Npgsql;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>The database of one test.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    /// <summary>
    /// The most connections one test keeps open. A test that runs more commands at once waits for a free one, as a
    /// node does at its pool's limit, instead of exhausting the server that every test shares.
    /// </summary>
    public const int MaxPoolSize = 30;

    internal TestDatabase(string connectionString)
    {
        ConnectionString = new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = MaxPoolSize }.ConnectionString;
        DataSource = NpgsqlDataSource.Create(ConnectionString);
    }

    public NpgsqlDataSource DataSource { get; }

    /// <summary>
    /// <see cref="ConnectionString"/> without its pool size: for a host, which sizes its pool by <c>Engine:MaxPoolSize</c>
    /// and refuses a connection string that sets one as well.
    /// </summary>
    public string HostConnectionString
    {
        get
        {
            var settings = new NpgsqlConnectionStringBuilder(ConnectionString);
            settings.Remove("Maximum Pool Size");
            return settings.ConnectionString;
        }
    }

    /// <summary>With the password, which <see cref="NpgsqlDataSource.ConnectionString"/> leaves out.</summary>
    public string ConnectionString { get; }

    /// <summary>Closes the pooled connections. The database itself goes away with the container.</summary>
    public ValueTask DisposeAsync() => DataSource.DisposeAsync();
}
