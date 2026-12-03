# Task 2 review (f335cd8..5188eed)

The range has two commits: `2d01ba4` (schema, migrator, test infrastructure) and `5188eed` (P3, P4, P5). I read the whole diff and ran no tests.

The report and the controller show `-warnaserror` clean, Core 914/914 and Integration 23/23 under plain `dotnet test`. 23 = the brief's 9 + 2 extra tests (nullable `DateTimeOffset`, `applied_at` from the clock) + 12 `DockerApiVersion` cases.

TDD evidence:
- **RED:** a compile failure; F1's behaviour RED (2 failures, `ArgumentException … Offset=03:00:00`); the Docker 1.44 failure before P3; a stub RED for the version helper.
- **Mutation check:** with the advisory lock replaced, the concurrency test fails with `23505`.

Paths are given as `Persistence/` for `src/Engine.Persistence/` and `Tests/` for `tests/Engine.Integration.Tests/`. Line numbers are file lines.

### Spec Compliance

- ✅ Spec compliant. Every file, interface, rule and test in the brief is present, and so are F1, P3, P4 and P5.
  - **`0001_initial.sql`:** matches the brief. I extracted the plan's block and ran `diff` against `5188eed:…/0001_initial.sql`; the files are identical.
  - **Interfaces:** `Pg.EnsureDapper`/`Utc`, `SchemaMigrator(NpgsqlDataSource, TimeProvider)` with `AdvisoryLockKey = 724_001` and `Task<int> MigrateAsync(ct)`, `PostgresFixture.Image` and `CreateDatabaseAsync(bool migrated = true)`, and the `TestDatabase` members match the brief. So do `DatabaseTest`'s `Database`/`Db`/`Ct`/`ScalarAsync`/`QueryAsync`, and `Eventually.AssertAsync` (10 s by default, polling every 50 ms).
  - **Projects:** the csprojs have the required references, the embedded `Migrations/Scripts/*.sql`, `InternalsVisibleTo`, `OutputType=Exe`, the linked `BpmnXml.cs`/`Fixtures.cs` and the `Fixtures/**` items.
  - **Packages:** Npgsql 10.0.4, Dapper 2.1.100 and Testcontainers.PostgreSql 4.17.0 are pinned centrally.
  - **F1:** `RemoveTypeMap` is called for `DateTimeOffset` and `DateTimeOffset?` before `AddTypeHandler` (`Persistence/Pg.cs:17-19`).
  - **P3:** `Tests/Infrastructure/DockerApiVersion.cs`.
  - **P4:** `.gitattributes`. `git ls-files --eol` shows `i/lf w/lf attr/text eol=lf` for the script.
  - **P5:** the `<remarks>` on `SchemaMigrator` (`Persistence/Migrations/SchemaMigrator.cs:7-11`). Unknown applied rows are ignored because the loop walks only the assembly's own scripts (`:70-87`).
- The extras are both tests the report names, plus the `job_owner` constraint-name assertion. None is unrequested production code.

**Risk checks**

1. **Schema vs spec 5.4 and the plan.** I checked the script against spec 5.4, K8–K15 and the plan's later SQL.
   - **Keys:** every PK and unique key starts with `tenant_id`, including `process_definition_key_version (tenant_id, key, version)`. `outbox` has no unique key, as K10 rules. `SchemaTests.Every_unique_index_starts_with_tenant_id` checks this against `pg_index`, and its `LEFT JOIN` catches expression indexes.
   - **K9:** both partitioned tables have a `DEFAULT` partition (`0001_initial.sql:35, 109`). `History_and_summary_are_range_partitioned` asserts that exactly these two are range-partitioned.
   - **K13:** there is no `REFERENCES` anywhere in the script.
   - **Types:**
     - every time column is `timestamptz`;
     - `state` is `jsonb NOT NULL`;
     - `process_instance.version` is `bigint` and `history_event.instance_version` matches it;
     - `candidate_groups` is `text[] NOT NULL`;
     - the `job_kind`/`job_owner` checks use the C# enum spellings (R17).

     `process_instance` has no `status` column (it holds only active rows), unlike spec 5.4's draft. The plan's column notes rule this, and `instance_summary` carries the status.
   - **Indexes against the plan's queries:**

     | Query | Index that serves it |
     |---|---|
     | `GetLatestAsync` (`tenant_id, key ORDER BY version DESC`) | the `(tenant_id, key, version)` unique |
     | `AcquireAsync` (`due_at <= @now … ORDER BY due_at`, across tenants) | `job_due` |
     | Deleting a definition's TimerStart jobs | the partial `job_timer_start` |
     | Dispatcher (`ORDER BY id`) | `outbox_id` |
     | History reads | `history_event_instance` |
     | Idempotency cleanup by `created_at` | the BRIN index |
     | `FindAsync` on an ended instance | the `instance_summary` PK prefix `(tenant_id, id)` |
     | Every effect `DELETE … WHERE tenant_id AND id` | the PKs |

   - Two consequences are inherent to the plan's design and not findings:
     - The `instance_summary` PK has to include `ended_at`, the partition key, so `(tenant_id, id)` is not enforced unique across partitions.
     - `history_event` has no unique key, so duplicates are excluded only by the dispatcher's transaction (and Task 11's test).
2. **Migrator safety.**
   - **Lock:** one connection takes `pg_advisory_lock(724001)` (`SchemaMigrator.cs:36-37`) before `CREATE TABLE IF NOT EXISTS` and before reading the applied rows, so nodes are serialized. Advisory locks are per database, so test databases do not contend.
   - **Script and row together:** each script and its `INSERT INTO schema_migration` run in one transaction, committed together (`:92-109`). A failed script rolls back with its row through `await using`.
   - **Checksum:** a changed SHA-256 throws `InvalidOperationException` before anything is applied (`:72-79`). `Changed_script_is_refused` covers it. The hash is over the embedded bytes, and P4 keeps those LF.
   - **Cleanup:** the connection is always disposed (`await using`, `:33`). The unlock runs in `finally` while the connection is open (`:42-49`). On a broken connection the session, and so the lock, is gone with it.
   - **Timeouts:** the lock wait and the scripts use `commandTimeout: 0`, and the token still cancels.
   - **Errors before the lock:** bad names and duplicate numbers are refused in `LoadScripts` before a connection is opened (`:111-151`).
   - **Tests:** `Concurrent_migrations_apply_each_script_once` (4 parallel calls, sum 1, one row) is mutation-proven. Leftovers are in Minor 3 and 4.
3. **F1.**
   - **Type map removed:** without the `RemoveTypeMap` calls Dapper never asks the handler. The report's RED 2 shows Npgsql's `Offset=03:00:00` refusal, and GREEN follows the change (`Pg.cs:17-19`).
   - **Write and read:** `SetValue` writes `ToUniversalTime()` (`:36`). `Parse` accepts Npgsql's UTC `DateTime` or a `DateTimeOffset` and refuses anything else with `DataException` (`:38-43`), so a `timestamp without time zone` cannot slip in as local time.
   - **Test:** `Dapper_reads_and_writes_timestamptz_as_utc_DateTimeOffset` (`Tests/Persistence/SchemaTests.cs:79-88`) sends `+03:00` as a Dapper parameter, reads it back through `ExecuteScalarAsync<DateTimeOffset>`, and asserts both the same instant and offset zero. The nullable test covers `DateTimeOffset?` and NULL in record mapping. The migrator's own `applied_at` write goes through the handler too, and `The_migration_is_recorded_with_the_time_of_the_clock` uses a `+03:00` clock.
4. **Test infrastructure.**
   - **Per-test databases:** each test gets its own `t_<n>`, cloned with `TEMPLATE engine_template` (`Tests/Infrastructure/PostgresFixture.cs:47-53`).
   - **Template connections:** the template is migrated once over a `Pooling = false` data source that is disposed at the end of `InitializeAsync`, so no connection is left open on it (`:38-41`). `migrated: false` gives an empty database from `template1`.
   - **Durability off:** the container starts with `fsync`, `synchronous_commit` and `full_page_writes` off.
   - **P3 never overrides an explicit value:** `NegotiateAsync` returns at once if `DOCKER_API_VERSION` is set (`DockerApiVersion.cs:25-28`). The report's end-to-end check with `=1.44` confirms this.
   - **P3 negotiation:** the variable is set only for a parseable daemon version below 1.44 (`VersionToRequest`, `:47-48`). The 12 cases include `1.9` and `1.100`, which would compare wrongly as text.
   - **P3 failure handling:** every failure leaves the variable unset, and the `/version` call times out after 5 s.
   - **P3 timing:** the container is built after the negotiation, in `InitializeAsync` (`:29-35`), because the builder reads the Docker settings.
   - **Disposal:**
     - `PostgresFixture.DisposeAsync` disposes the container;
     - `DatabaseTest.DisposeAsync` and `MigratorTests`' `await using` dispose each `TestDatabase`'s data source (`TestDatabase.cs:20`);
     - the admin connections are `await using`.

     Test databases are not dropped. They go with the container, which is acceptable for throw-away databases.

### Strengths

- The F1 RED was produced from the plan's own text, so the test is shown to catch the exact bug the pre-flight predicted.
- The migrator checks everything that can be checked without the database first (names, duplicate numbers), and is careful with timeouts and broken connections.
- The schema tests query the real catalogs instead of restating the DDL. For example, the tenant test asserts the exact set of nine tables, so a missing `tenant_id` shows up as a missing name.
- P3 is narrow: a pure helper, unit-tested at the boundaries where the comparison is easy to get wrong.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **`NegotiateAsync` swallows every exception silently** (`Tests/Infrastructure/DockerApiVersion.cs:37-40`). F11 rules "No empty catch anywhere". The catch here has only a comment. If the negotiation fails for an unexpected reason, such as the 5 s timeout or an unexpected JSON shape, the developer sees only Testcontainers' "client version 1.44 is too new", with no hint that negotiation was tried. Fix: keep the best effort, but write the exception to `Console.Error`, or send it as a diagnostic message, before falling through.
2. **The socket lookup is not Testcontainers' own** (`DockerApiVersion.cs:51-61`). It reads only `DOCKER_HOST` and two fixed paths. Testcontainers also honours `~/.testcontainers.properties` (`docker.host`) and the current Docker context, as used by Colima, OrbStack and Rancher Desktop. With those, the helper can query a different daemon than the one Testcontainers uses, or none. Querying none is harmless. Querying a different, older daemon could pin a version the real daemon refuses. Fix: document the limitation in the summary, or skip negotiation when a `docker.host` property or a non-default context is configured.
3. **The unlock in `finally` can replace the original exception** (`Persistence/Migrations/SchemaMigrator.cs:42-49`). If a script fails and the unlock also throws on a still-open connection, for example because of a cancellation that arrives during the unlock round trip, the caller sees the unlock error instead of the script's. The broken-connection case is already handled. Fix: run the unlock in a `try/catch` that rethrows only when no exception is already in flight, or catch and attach the unlock error to the original one.
4. **The two name checks in `LoadScripts` have no test** (`SchemaMigrator.cs:133-140, 146-151`): refusing duplicate numbers and refusing a script not named `NNNN_name.sql`. They read the assembly's own resources, so a test would need the script source passed in, for example an internal `LoadScripts(Assembly)` overload or a list of named byte arrays. Coverage only.
5. **The fixture's async calls pass no cancellation token** (`Tests/Infrastructure/PostgresFixture.cs:35, 41, 62, 64`). This covers `StartAsync`, `MigrateAsync()`, `OpenAsync()` and `ExecuteNonQueryAsync()`. The global test rule gives every call that accepts a token `TestContext.Current.CancellationToken`. xUnit1051 does not flag fixtures, but without the token an aborted run waits for a slow image pull or `CREATE DATABASE`. Fix: pass `TestContext.Current.CancellationToken` in the fixture too.

### Assessment

**Task quality:** Approved

**Reasoning:** The schema matches the brief byte for byte and meets spec 5.4, K9, K10, K13 and K15. The migrator is serialized, transactional per script, refuses changed scripts and leaks no lock or connection. F1 is proven with a `+03:00` round trip, and the test fixture gives each test its own migrated clone with P3 and P4 in place. The Minors concern diagnostics, an edge in exception masking, and test coverage.
