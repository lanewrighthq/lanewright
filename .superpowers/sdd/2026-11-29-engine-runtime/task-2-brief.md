### Task 2: Şema, migration runner ve Testcontainers altyapısı

**Files:**
- Create: `src/Engine.Persistence/Engine.Persistence.csproj`, `src/Engine.Persistence/Pg.cs`
- Create: `src/Engine.Persistence/Migrations/SchemaMigrator.cs`, `src/Engine.Persistence/Migrations/Scripts/0001_initial.sql`
- Create: `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj`, `tests/Engine.Integration.Tests/Infrastructure/{PostgresFixture,TestDatabase,DatabaseTest,Eventually}.cs`
- Modify: `Directory.Packages.props`, `BpmnEngine.slnx`
- Test: `tests/Engine.Integration.Tests/Persistence/{SchemaTests,MigratorTests}.cs`

**Interfaces:**
- Produces:
  ```csharp
  namespace Engine.Persistence;
  internal static class Pg {
      public static void EnsureDapper();                        // statik kurucuda SqlMapper.AddTypeHandler(UtcDateTimeOffsetHandler); Dapper kullanan her sınıfın statik kurucusu çağırır
      public static DateTimeOffset Utc(DateTimeOffset value);   // value.ToUniversalTime()
  }
  namespace Engine.Persistence.Migrations;
  public sealed class SchemaMigrator(NpgsqlDataSource dataSource, TimeProvider time) {
      public const long AdvisoryLockKey = 724_001;
      public Task<int> MigrateAsync(CancellationToken ct = default);   // bu çağrının uyguladığı betik sayısı
  }
  ```
- Produces (test):
  ```csharp
  public sealed class PostgresFixture : IAsyncLifetime {      // [assembly: AssemblyFixture(typeof(PostgresFixture))]
      public const string Image = "postgres:17-alpine";
      public Task<TestDatabase> CreateDatabaseAsync(bool migrated = true);   // migrated: göç edilmiş şablondan klon; false: boş veritabanı
  }
  public sealed class TestDatabase : IAsyncDisposable { public NpgsqlDataSource DataSource { get; } public string ConnectionString { get; } }
  public abstract class DatabaseTest(PostgresFixture fixture) : IAsyncLifetime {
      protected TestDatabase Database { get; }  protected NpgsqlDataSource Db { get; }       // InitializeAsync'te oluşur
      protected static CancellationToken Ct => TestContext.Current.CancellationToken;
      protected Task<T> ScalarAsync<T>(string sql, object? args = null);
      protected Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? args = null);
  }
  public static class Eventually { public static Task AssertAsync(Func<Task<bool>> condition, TimeSpan? timeout = null); }  // varsayılan 10 sn, 50 ms'de bir yoklar
  ```

**Kurallar:**
- `Engine.Persistence.csproj`: `ProjectReference` Core; `PackageReference` Npgsql, Dapper; `<EmbeddedResource Include="Migrations/Scripts/*.sql" />`; `InternalsVisibleTo("Engine.Integration.Tests")`.
- Migration runner kendi yazılır (DbUp alınmaz; gerekçe kararlar bölümünde). Tek bağlantıda `pg_advisory_lock(AdvisoryLockKey)` alır; `schema_migration (version integer PRIMARY KEY, name text NOT NULL, checksum bytea NOT NULL, applied_at timestamptz NOT NULL)` tablosunu yoksa oluşturur; `NNNN_ad.sql` betiklerini numara sırasıyla, her birini kendi transaction'ında uygular ve satırını yazar. Uygulanmış bir betiğin SHA-256'sı değişmişse `InvalidOperationException`. `schema_migration` runner'ın meta tablosudur; `tenant_id` taşımayan tek tablodur.
- Test konteyneri `fsync=off`, `synchronous_commit=off`, `full_page_writes=off` ile başlar. Fixture bir kez `engine_template` veritabanını göç ettirir; `CreateDatabaseAsync` `CREATE DATABASE "t_<n>" TEMPLATE engine_template` çalıştırır (şablona açık bağlantı kalmamalı). Şablonda yalnızca migration vardır; aylık partition yoktur (testlerde satırlar default partition'a düşer, partition testleri kendi `EnsureAsync`'ini çağırır).
- Test projesi: `OutputType=Exe`; paketler `Engine.Core.Tests` ile aynı (xunit.v3, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk, Microsoft.Extensions.TimeProvider.Testing) + Testcontainers.PostgreSql, Npgsql, Dapper; Core, Expressions, Persistence referansları; `<Compile Include="../Engine.Core.Tests/Harness/BpmnXml.cs" Link="Harness/BpmnXml.cs" />`, aynı şekilde `Harness/Fixtures.cs`; `<None Include="../Engine.Core.Tests/Fixtures/**" Link="Fixtures/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />`.

**`0001_initial.sql` (tamamı):**

```sql
CREATE TABLE process_definition (
    tenant_id   text        NOT NULL,
    id          uuid        NOT NULL,
    key         text        NOT NULL,
    version     integer     NOT NULL,
    name        text,
    xml         text        NOT NULL,
    hash        bytea       NOT NULL,
    deployed_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id),
    CONSTRAINT process_definition_key_version UNIQUE (tenant_id, key, version)
);

CREATE TABLE process_instance (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    definition_id uuid        NOT NULL,
    business_key  text,
    state         jsonb       NOT NULL,
    version       bigint      NOT NULL,
    started_at    timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);

CREATE TABLE instance_summary (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    definition_id uuid        NOT NULL,
    business_key  text,
    status        text        NOT NULL,
    started_at    timestamptz NOT NULL,
    ended_at      timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id, ended_at)
) PARTITION BY RANGE (ended_at);
CREATE TABLE instance_summary_default PARTITION OF instance_summary DEFAULT;

CREATE TABLE user_task (
    tenant_id        text        NOT NULL,
    id               uuid        NOT NULL,
    instance_id      uuid        NOT NULL,
    element_id       text        NOT NULL,
    assignee         text,
    candidate_groups text[]      NOT NULL,
    form_key         text,
    due_at           timestamptz,
    created_at       timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX user_task_assignee ON user_task (tenant_id, assignee, created_at, id) WHERE assignee IS NOT NULL;
CREATE INDEX user_task_candidate_groups ON user_task USING gin (candidate_groups);

CREATE TABLE job (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    kind          text        NOT NULL,
    instance_id   uuid,
    definition_id uuid,
    element_id    text        NOT NULL,
    handler_type  text,
    due_at        timestamptz NOT NULL,
    retries       integer     NOT NULL,
    attempts      integer     NOT NULL DEFAULT 0,
    locked_by     text,
    locked_until  timestamptz,
    payload       jsonb,
    PRIMARY KEY (tenant_id, id),
    CONSTRAINT job_kind CHECK (kind IN ('Service', 'Timer', 'TimerStart')),
    CONSTRAINT job_owner CHECK (
        (kind = 'TimerStart' AND instance_id IS NULL AND definition_id IS NOT NULL)
        OR (kind <> 'TimerStart' AND instance_id IS NOT NULL AND definition_id IS NULL))
);
CREATE INDEX job_due ON job (due_at);
CREATE INDEX job_timer_start ON job (tenant_id, definition_id) WHERE kind = 'TimerStart';

CREATE TABLE incident (
    tenant_id   text        NOT NULL,
    id          uuid        NOT NULL,
    instance_id uuid        NOT NULL,
    element_id  text        NOT NULL,
    job_id      uuid,
    code        text        NOT NULL,
    message     text        NOT NULL,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX incident_created ON incident (tenant_id, created_at, id);

CREATE TABLE outbox (
    id         bigint      GENERATED ALWAYS AS IDENTITY,
    tenant_id  text        NOT NULL,
    kind       text        NOT NULL,
    payload    jsonb       NOT NULL,
    created_at timestamptz NOT NULL
);
CREATE INDEX outbox_id ON outbox (id);

CREATE TABLE history_event (
    tenant_id        text        NOT NULL,
    instance_id      uuid        NOT NULL,
    instance_version bigint      NOT NULL,
    ordinal          integer     NOT NULL,
    kind             text        NOT NULL,
    element_id       text,
    token_id         uuid,
    at               timestamptz NOT NULL,
    data             jsonb
) PARTITION BY RANGE (at);
CREATE INDEX history_event_instance ON history_event (tenant_id, instance_id, instance_version, ordinal);
CREATE TABLE history_event_default PARTITION OF history_event DEFAULT;

CREATE TABLE idempotency_key (
    tenant_id   text        NOT NULL,
    key         text        NOT NULL,
    instance_id uuid        NOT NULL,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, key)
);
CREATE INDEX idempotency_key_created ON idempotency_key USING brin (created_at);
```

Sütun notları: `process_instance`'ta `status` yoktur (satır yalnızca aktifken var). `user_task.due_at` spec tablosundadır, 1. aşamada hep `NULL` kalır. `job.retries` kalan deneme sayısıdır; `attempts` ertelemelerin sayısıdır (backoff için). `job.locked_*` sütunları index'te değildir (lease alımı HOT update kalsın). `outbox`'ta unique key yoktur: kimlik sütunu zaten tekildir ve dağıtıcı tenant'lar arası `ORDER BY id` tarar.

- [ ] **Step 1: Failing testler** (`SchemaTests : DatabaseTest`, `MigratorTests(PostgresFixture)`)

```csharp
[Fact] public async Task Migrate_creates_every_table() {
    var tables = await QueryAsync<string>("SELECT tablename FROM pg_tables WHERE schemaname = 'public'");
    Assert.Equal(
        ["history_event", "history_event_default", "idempotency_key", "incident", "instance_summary", "instance_summary_default",
         "job", "outbox", "process_definition", "process_instance", "schema_migration", "user_task"],
        tables.Order(StringComparer.Ordinal));
}
[Fact] public async Task Every_data_table_has_a_not_null_tenant_id() { /* information_schema.columns: schema_migration ve *_default dışındaki 9 tablonun hepsinde tenant_id, is_nullable = 'NO' */ }
[Fact] public async Task Every_unique_index_starts_with_tenant_id() { /* pg_index.indisunique olan, schema_migration dışındaki her index'in ilk sütunu tenant_id; en az 7 index bulunur */ }
[Fact] public async Task History_and_summary_are_range_partitioned() { /* pg_partitioned_table.partstrat = 'r': tam olarak history_event ve instance_summary */ }
[Fact] public async Task Job_must_belong_to_an_instance_or_a_definition() { /* kind='Service', instance_id NULL insert → PostgresException SqlState 23514 */ }
[Fact] public async Task Dapper_reads_and_writes_timestamptz_as_utc_DateTimeOffset() {
    Pg.EnsureDapper();
    var written = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(3));
    var read = await ScalarAsync<DateTimeOffset>("SELECT @at::timestamptz", new { at = written });
    Assert.Equal(written, read); Assert.Equal(TimeSpan.Zero, read.Offset);
}

[Fact] public async Task Migrate_twice_applies_nothing_the_second_time() { /* boş veritabanı (migrated: false): ilk çağrı 1, ikinci 0 döner */ }
[Fact] public async Task Concurrent_migrations_apply_each_script_once() { /* boş veritabanında 4 paralel MigrateAsync → dönüşlerin toplamı 1, istisna yok */ }
[Fact] public async Task Changed_script_is_refused() { /* UPDATE schema_migration SET checksum = '\x00' → MigrateAsync InvalidOperationException fırlatır */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests` → FAIL (projeler/tipler yok).
- [ ] **Step 3:** Paket sürümlerini `Directory.Packages.props`'a ekle, projeleri oluştur ve `BpmnEngine.slnx`'e ekle, `Pg`, `SchemaMigrator`, SQL betiği ve test altyapısını yaz.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 uyarı; Core testleri ve yeni testler PASS.
- [ ] **Step 5:** Commit: `feat(persistence): schema, migration runner and test infrastructure`

---


---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").

## Task 2 notes from the controller
- Pre-flight ruling **F1** applies here: `Pg`'s static constructor calls `SqlMapper.RemoveTypeMap(typeof(DateTimeOffset))` and `SqlMapper.RemoveTypeMap(typeof(DateTimeOffset?))` before `SqlMapper.AddTypeHandler(new UtcDateTimeOffsetHandler())`.
- Docker Desktop is running (24.0.6) for Testcontainers; the first image pull of `postgres:17-alpine` may take a minute — wait for it in the same turn.
- This is the first task that adds NuGet packages for Persistence/tests; pin them in `Directory.Packages.props` with the versions the plan names.
