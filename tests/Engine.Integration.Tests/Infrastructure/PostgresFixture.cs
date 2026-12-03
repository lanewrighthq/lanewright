using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>
/// One PostgreSQL server for the whole test assembly: a container, or the running server that
/// <see cref="ServerVariable"/> names. A template database is migrated once; each test gets a database of its own,
/// cloned from it.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:17-alpine";

    /// <summary>
    /// A connection string to a running server, used instead of a container; its role needs CREATEDB. That server may
    /// hold other databases, so a run gives its own a prefix of their own and drops them at the end.
    /// </summary>
    public const string ServerVariable = "ENGINE_TEST_POSTGRES";

    // Unique per run, so that two runs on one server never share a database.
    private readonly string _prefix = $"engine_test_{Guid.NewGuid():N}"[..20];

    private PostgreSqlContainer? _container;
    private string? _server;
    private int _databaseCount;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Server => _server ?? throw new InvalidOperationException("The server is chosen by InitializeAsync.");

    private string Template => $"{_prefix}_template";

    public async ValueTask InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(ServerVariable) is { Length: > 0 } server
            ? server
            : await StartContainerAsync();
        await ExecuteAdminAsync($"CREATE DATABASE {Template} TEMPLATE template0", Ct);

        // A database with an open connection cannot be cloned, so this one is not pooled.
        var template = new NpgsqlConnectionStringBuilder(ConnectionStringFor(Template)) { Pooling = false };
        await using var dataSource = NpgsqlDataSource.Create(template.ConnectionString);
        await new SchemaMigrator(dataSource, TimeProvider.System).MigrateAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
        else if (_server is not null)
        {
            await DropDatabasesAsync();
        }
    }

    /// <param name="migrated">A clone of the migrated template; otherwise an empty database.</param>
    public async Task<TestDatabase> CreateDatabaseAsync(bool migrated = true)
    {
        var name = DatabaseName(Interlocked.Increment(ref _databaseCount));
        await ExecuteAdminAsync($"""CREATE DATABASE "{name}" TEMPLATE {(migrated ? Template : "template0")}""", Ct);
        return new TestDatabase(ConnectionStringFor(name));
    }

    private async Task<string> StartContainerAsync()
    {
        // First: building a container already makes Testcontainers read its Docker settings.
        await DockerApiVersion.NegotiateAsync(Ct);

        // Durability is worth nothing in a throw-away database. The test classes run at the same time, each with a pool
        // of its own (TestDatabase.MaxPoolSize), so the server takes more connections than its default of 100.
        // A password of its own: the builder's default is "postgres", a word the tests that search an output for the
        // password (MiniRunTests.A_run_writes_no_secret) also find in ordinary text such as "postgresVersion".
        _container = new PostgreSqlBuilder(Image)
            .WithPassword($"pw-{Guid.NewGuid():N}")
            .WithCommand(
                "-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off", "-c", "max_connections=500")
            .Build();
        await _container.StartAsync(Ct);
        return _container.GetConnectionString();
    }

    /// <summary>
    /// A server of its own outlives the run, so the run drops what it made: the clones, then their template. FORCE
    /// ends the connections a test left open. No cancellation token: a cancelled run still cleans up. A drop waits
    /// for the server to release the files (most of a second on Windows), so several run at once.
    /// </summary>
    private async Task DropDatabasesAsync()
    {
        await Parallel.ForEachAsync(
            Enumerable.Range(1, _databaseCount),
            new ParallelOptions { MaxDegreeOfParallelism = 8 },
            async (number, _) => await ExecuteAdminAsync(
                $"""DROP DATABASE IF EXISTS "{DatabaseName(number)}" WITH (FORCE)""", CancellationToken.None));

        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS {Template} WITH (FORCE)", CancellationToken.None);
    }

    private string DatabaseName(int number) => $"{_prefix}_{number}";

    private string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(Server) { Database = database }.ConnectionString;

    private async Task ExecuteAdminAsync(string sql, CancellationToken ct)
    {
        // The server's own database, which no test uses.
        await using var connection = new NpgsqlConnection(Server);
        await connection.OpenAsync(ct);
        // Creating and dropping databases is server work that can outlast the default 30 s on a busy server.
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(ct);
    }
}
