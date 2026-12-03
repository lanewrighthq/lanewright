using Dapper;
using Engine.Persistence;
using Npgsql;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>A test with a migrated database of its own.</summary>
public abstract class DatabaseTest(PostgresFixture fixture) : IAsyncLifetime
{
    private TestDatabase? _database;

    static DatabaseTest() => Pg.EnsureDapper();

    protected TestDatabase Database =>
        _database ?? throw new InvalidOperationException("The database is created by InitializeAsync.");

    protected NpgsqlDataSource Db => Database.DataSource;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public virtual async ValueTask InitializeAsync() => _database = await fixture.CreateDatabaseAsync();

    public virtual async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    protected async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var connection = await Db.OpenConnectionAsync(Ct);
        var value = await connection.ExecuteScalarAsync<T>(new CommandDefinition(sql, args, cancellationToken: Ct));
        return value!;
    }

    protected async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? args = null)
    {
        await using var connection = await Db.OpenConnectionAsync(Ct);
        var rows = await connection.QueryAsync<T>(new CommandDefinition(sql, args, cancellationToken: Ct));
        return rows.AsList();
    }
}
