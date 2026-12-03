namespace Engine.LoadTests.Database;

/// <summary>
/// Every statement the tool sends to a database (K109, J15): constant text, read-only, with its values as parameters. The tool
/// never builds SQL from text. The statistics are read, never reset, on the server.
/// </summary>
internal static class StatSql
{
    public const string ProcessInstanceTable = "process_instance";
    public const string UserTaskTable = "user_task";
    public const string JobTable = "job";
    public const string OutboxTable = "outbox";
    public const string InstanceSummaryTable = "instance_summary";
    public const string IncidentTable = "incident";
    public const string IdempotencyKeyTable = "idempotency_key";
    public const string HistoryEventTable = "history_event";

    /// <summary>The tables that command writes land in, for rows written per command (not the outbox and the history, which carry the events).</summary>
    public static readonly string[] CommandTables =
        [ProcessInstanceTable, InstanceSummaryTable, UserTaskTable, JobTable, IncidentTable, IdempotencyKeyTable];

    /// <summary>The tables reported with their sizes and statistics.</summary>
    public static readonly string[] ReportedTables = [.. CommandTables, OutboxTable, HistoryEventTable];

    /// <summary>The tables a run updates and deletes in: their dead rows are on the timeline.</summary>
    public static readonly string[] ChurnedTables = [ProcessInstanceTable, UserTaskTable, JobTable, OutboxTable];

    /// <summary>The settings the result records, as the server reports them (D3, J16). One that this server does not have is left out.</summary>
    public static readonly string[] ReportedSettings =
    [
        "server_version", "shared_preload_libraries", "fsync", "synchronous_commit", "full_page_writes", "data_checksums", "io_method",
        "wal_compression", "default_toast_compression", "max_connections", "shared_buffers", "effective_cache_size", "max_wal_size",
        "min_wal_size", "track_io_timing", "track_wal_io_timing", "pg_stat_statements.max", "pg_stat_statements.track",
    ];

    /// <summary>
    /// What Npgsql sends to reset a connection that went back to the pool and had prepared statements (J10): the server counts each as a
    /// statement, but they are the driver's and not the engine's, so they are reported apart.
    /// </summary>
    public static readonly string[] ResetStatementTexts =
    [
        "SET SESSION AUTHORIZATION DEFAULT", "RESET ALL", "CLOSE ALL", "UNLISTEN *", "SELECT pg_advisory_unlock_all()", "DISCARD SEQUENCES", "DISCARD TEMP",
        "DISCARD ALL",
    ];

    public const string InstanceCount = "SELECT count(*) FROM " + ProcessInstanceTable;

    /// <summary>Parameter 1: the element id of the task.</summary>
    public const string TaskCountByElement = "SELECT count(*) FROM " + UserTaskTable + " WHERE element_id = $1";

    public const string OutboxCount = "SELECT count(*) FROM " + OutboxTable;

    /// <summary>Parameter 1: the table name. <c>-1</c> means the table has never been analyzed.</summary>
    public const string EstimatedRows = "SELECT reltuples::bigint FROM pg_class WHERE oid = to_regclass($1)";

    public const string ServerSettings = "SELECT name, setting FROM pg_settings WHERE name = ANY($1::text[])";

    public const string StatementsInstalled = "SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements')";

    /// <summary>The statements of this database, one row for each query; the users and the nesting levels of the server's view are summed.</summary>
    public const string Statements =
        """
        SELECT coalesce(s.queryid, 0), s.query, sum(s.calls)::bigint, sum(s.total_exec_time)::float8, sum(s.rows)::bigint, sum(s.wal_bytes)::float8
        FROM pg_stat_statements s JOIN pg_database d ON d.oid = s.dbid
        WHERE d.datname = current_database()
        GROUP BY coalesce(s.queryid, 0), s.query
        """;

    public const string Wal = "SELECT wal_records, wal_fpi, wal_bytes::float8 FROM pg_stat_wal";

    /// <summary>The write and sync of the write-ahead log are in <c>pg_stat_io</c> since PostgreSQL 18; an older server has no such rows.</summary>
    public const string WalIo =
        """
        SELECT coalesce(sum(writes), 0)::bigint, coalesce(sum(write_time), 0)::float8, coalesce(sum(fsyncs), 0)::bigint, coalesce(sum(fsync_time), 0)::float8
        FROM pg_stat_io WHERE object = 'wal'
        """;

    public const string Checkpoints = "SELECT num_timed, num_requested, write_time, sync_time FROM pg_stat_checkpointer";

    public const string DatabaseCounters =
        """
        SELECT xact_commit, xact_rollback, blks_read, blks_hit, deadlocks, temp_bytes
        FROM pg_stat_database WHERE datname = current_database()
        """;

    /// <summary>
    /// Parameter 1: the table names. The statistics and sizes of a partitioned table are on its partitions (J4): the table and its
    /// partitions are summed under the table's name.
    /// </summary>
    public const string Tables =
        """
        SELECT parent.relname,
               coalesce(sum(s.n_tup_ins), 0)::bigint, coalesce(sum(s.n_tup_upd), 0)::bigint, coalesce(sum(s.n_tup_hot_upd), 0)::bigint,
               coalesce(sum(s.n_tup_del), 0)::bigint, coalesce(sum(s.n_live_tup), 0)::bigint, coalesce(sum(s.n_dead_tup), 0)::bigint,
               coalesce(sum(pg_total_relation_size(r.relid)), 0)::bigint, coalesce(sum(pg_indexes_size(r.relid)), 0)::bigint
        FROM pg_class parent
        CROSS JOIN LATERAL (SELECT parent.oid AS relid UNION ALL SELECT inhrelid FROM pg_inherits WHERE inhparent = parent.oid) r
        LEFT JOIN pg_stat_user_tables s ON s.relid = r.relid
        WHERE parent.oid = ANY (SELECT to_regclass(name) FROM unnest($1::text[]) AS name)
        GROUP BY parent.relname
        """;

    /// <summary>Parameter 1: the churned tables. One cheap row for the timeline of a run.</summary>
    public const string Sample =
        $"""
        SELECT (SELECT wal_bytes::bigint FROM pg_stat_wal),
               (SELECT coalesce(sum(n_dead_tup), 0)::bigint FROM pg_stat_user_tables WHERE relname = ANY($1::text[])),
               coalesce((SELECT n_tup_ins::bigint FROM pg_stat_user_tables WHERE relname = '{OutboxTable}'), 0),
               coalesce((SELECT n_tup_del::bigint FROM pg_stat_user_tables WHERE relname = '{OutboxTable}'), 0),
               coalesce((SELECT n_live_tup::bigint FROM pg_stat_user_tables WHERE relname = '{OutboxTable}'), 0),
               (SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND state = 'active' AND pid <> pg_backend_pid()
                  AND wait_event_type IN ('Lock', 'LWLock', 'IO', 'BufferPin'))::int
        """;

    /// <summary>Every statement above, which the statement report leaves out: the tool's own reads are not the engine's.</summary>
    public static readonly string[] OwnStatements =
    [
        InstanceCount, TaskCountByElement, OutboxCount, EstimatedRows, ServerSettings, StatementsInstalled, Statements, Wal, WalIo,
        Checkpoints, DatabaseCounters, Tables, Sample,
    ];
}
