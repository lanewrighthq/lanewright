using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence;
using Npgsql;

namespace Engine.Integration.Tests.Persistence;

public class SchemaTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    [Fact]
    public async Task Migrate_creates_every_table()
    {
        var tables = await QueryAsync<string>("SELECT tablename FROM pg_tables WHERE schemaname = 'public'");

        Assert.Equal(
            ["history_event", "history_event_default", "idempotency_key", "incident", "instance_summary", "instance_summary_default",
             "job", "outbox", "process_definition", "process_instance", "schema_migration", "user_task"],
            tables.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_data_table_has_a_not_null_tenant_id()
    {
        // schema_migration is the runner's own table; a default partition has its parent's columns.
        var tables = await QueryAsync<string>("""
            SELECT table_name FROM information_schema.columns
            WHERE table_schema = 'public' AND column_name = 'tenant_id' AND is_nullable = 'NO'
              AND table_name NOT LIKE '%\_default'
            """);

        Assert.Equal(
            ["history_event", "idempotency_key", "incident", "instance_summary", "job", "outbox", "process_definition",
             "process_instance", "user_task"],
            tables.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_unique_index_starts_with_tenant_id()
    {
        // The first column of each unique index; null for an index that starts with an expression.
        var indexes = await QueryAsync<(string Index, string? FirstColumn)>("""
            SELECT i.relname::text, a.attname::text
            FROM pg_index x
            JOIN pg_class i ON i.oid = x.indexrelid
            JOIN pg_class t ON t.oid = x.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            LEFT JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = x.indkey[0]
            WHERE n.nspname = 'public' AND x.indisunique AND t.relname <> 'schema_migration'
            """);

        Assert.True(indexes.Count >= 7, $"Only {indexes.Count} unique indexes were found.");
        Assert.All(indexes, index => Assert.Equal((index.Index, "tenant_id"), (index.Index, index.FirstColumn)));
    }

    [Fact]
    public async Task History_and_summary_are_range_partitioned()
    {
        var partitioned = await QueryAsync<string>("""
            SELECT c.relname || ':' || p.partstrat::text
            FROM pg_partitioned_table p
            JOIN pg_class c ON c.oid = p.partrelid
            """);

        Assert.Equal(["history_event:r", "instance_summary:r"], partitioned.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Job_must_belong_to_an_instance_or_a_definition()
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<int>("""
            INSERT INTO job (tenant_id, id, kind, instance_id, element_id, due_at, retries)
            VALUES ('t1', gen_random_uuid(), 'Service', NULL, 'task', @at, 3)
            """, new { at = DateTimeOffset.UnixEpoch }));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState); // 23514
        Assert.Equal("job_owner", exception.ConstraintName);
    }

    [Fact]
    public async Task Dapper_reads_and_writes_timestamptz_as_utc_DateTimeOffset()
    {
        Pg.EnsureDapper();
        var written = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(3));

        var read = await ScalarAsync<DateTimeOffset>("SELECT @at::timestamptz", new { at = written });

        Assert.Equal(written, read);
        Assert.Equal(TimeSpan.Zero, read.Offset);
    }

    [Fact]
    public async Task Dapper_handles_a_nullable_DateTimeOffset_the_same_way()
    {
        DateTimeOffset? written = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(3));

        var rows = await QueryAsync<Times>(
            "SELECT @written::timestamptz AS Present, @missing::timestamptz AS Missing",
            new { written, missing = (DateTimeOffset?)null });

        var row = Assert.Single(rows);
        Assert.Equal(written, row.Present);
        Assert.Equal(TimeSpan.Zero, row.Present!.Value.Offset);
        Assert.Null(row.Missing);
    }

    private sealed record Times(DateTimeOffset? Present, DateTimeOffset? Missing);
}
