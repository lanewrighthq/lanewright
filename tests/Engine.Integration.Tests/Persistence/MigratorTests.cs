using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Migrations;
using Npgsql;

namespace Engine.Integration.Tests.Persistence;

public class MigratorTests(PostgresFixture fixture)
{
    // Every script embedded in the persistence assembly.
    private static readonly int ScriptCount = typeof(SchemaMigrator).Assembly.GetManifestResourceNames()
        .Count(name => name.EndsWith(".sql", StringComparison.Ordinal));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SchemaMigrator Migrator(TestDatabase database) => new(database.DataSource, TimeProvider.System);

    [Fact]
    public async Task Migrate_twice_applies_nothing_the_second_time()
    {
        await using var database = await fixture.CreateDatabaseAsync(migrated: false);

        var first = await Migrator(database).MigrateAsync(Ct);
        var second = await Migrator(database).MigrateAsync(Ct);

        Assert.Equal(ScriptCount, first);
        Assert.Equal(0, second);
    }

    [Fact]
    public async Task Concurrent_migrations_apply_each_script_once()
    {
        await using var database = await fixture.CreateDatabaseAsync(migrated: false);

        var applied = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => Task.Run(() => Migrator(database).MigrateAsync(Ct), Ct)));

        Assert.Equal(ScriptCount, applied.Sum());
        await using var command = database.DataSource.CreateCommand("SELECT count(*) FROM schema_migration");
        Assert.Equal((long)ScriptCount, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Changed_script_is_refused()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using (var tamper = database.DataSource.CreateCommand("UPDATE schema_migration SET checksum = '\\x00' WHERE version = 1"))
        {
            Assert.Equal(1, await tamper.ExecuteNonQueryAsync(Ct));
        }

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrator(database).MigrateAsync(Ct));

        Assert.Contains("0001_initial", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_migration_is_recorded_with_the_time_of_the_clock()
    {
        await using var database = await fixture.CreateDatabaseAsync(migrated: false);
        var now = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(3));

        await new SchemaMigrator(database.DataSource, new Microsoft.Extensions.Time.Testing.FakeTimeProvider(now)).MigrateAsync(Ct);

        await using var command = database.DataSource.CreateCommand(
            "SELECT version, name, applied_at FROM schema_migration ORDER BY version");
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal("0001_initial", reader.GetString(1));
        Assert.Equal(now.UtcDateTime, reader.GetDateTime(2));
    }
}
