# Task 2: schema, migration runner, Testcontainers infrastructure

Commit: `2d01ba4 feat(persistence): schema, migration runner and test infrastructure`

## Read this first: running the integration tests on this machine
Plain `dotnet test` FAILS here. The Docker daemon is 24.0.6 (max API 1.43), but the client in Testcontainers 4.17.0 asks for 1.44:

    DockerUnavailableException ... "client version 1.44 is too new. Maximum supported API version is 1.43"

All runs below that reached the container therefore used the library's own environment variable:

    DOCKER_API_VERSION=1.43 dotnet test BpmnEngine.slnx

I did not commit this value and did not change Docker or any user configuration. A hard-coded 1.43 would break on
daemons whose minimum API is higher (as far as I know, Docker 29 raised it to 1.44). Choices for the controller or user:
(a) keep passing the variable on this machine (every later task needs it), (b) upgrade Docker Desktop (user's decision),
(c) have the fixture negotiate the version (more code).

A second, one-time problem: the first run hung for more than 10 minutes in `docker-credential-desktop get` while pulling
the images. I stopped that run (only my own processes) and re-ran once with `DOCKER_CONFIG=<scratchpad>/docker-anon`
(`{}`), which pulls the public images anonymously. `postgres:17-alpine` and `testcontainers/ryuk:0.14.0` are now local;
a later run with only `DOCKER_API_VERSION` passed 11/11. A pull on a clean machine, or of a new image, may hang the same way.

## Built
- `src/Engine.Persistence`: csproj (Core; Npgsql, Dapper; embedded `Migrations/Scripts/*.sql`; InternalsVisibleTo the tests).
- `Pg`: static constructor does `RemoveTypeMap(DateTimeOffset)` and `RemoveTypeMap(DateTimeOffset?)`, then
  `AddTypeHandler` (F1). The handler writes UTC and reads Npgsql's UTC DateTime as offset zero; any other value throws
  `DataException`. `EnsureDapper()`, `Utc()`.
- `SchemaMigrator`: one connection, session advisory lock 724_001, creates `schema_migration` if missing, applies
  `NNNN_name.sql` in number order, each script and its row in one transaction. A changed SHA-256 throws
  `InvalidOperationException`. Also refused: a badly named script and two scripts with the same number.
  `applied_at` comes from `TimeProvider`.
  - The lock wait and the scripts use `commandTimeout: 0`: waiting for another node's long migration must not hit
    Npgsql's 30 s default. The cancellation token still cancels.
  - The explicit unlock is skipped on a broken connection, so it cannot hide the original exception.
- `0001_initial.sql`: extracted from the brief by script; a final `diff` against the brief's block is empty.
- Tests: `PostgresFixture` (assembly fixture, one container with fsync/synchronous_commit/full_page_writes off, template
  migrated once over a non-pooled connection), `TestDatabase`, `DatabaseTest`, `Eventually`, `SchemaTests`, `MigratorTests`.

## Package versions pinned (Directory.Packages.props)
Npgsql 10.0.4, Dapper 2.1.100, Testcontainers.PostgreSql 4.17.0. The rest of the test packages are unchanged.

## TDD evidence
RED 1, tests and test infrastructure with an empty Persistence project (`dotnet build BpmnEngine.slnx`), 5 errors:

    DatabaseTest.cs(2,14): error CS0234: ... 'Persistence' does not exist in the namespace 'Engine'
    PostgresFixture.cs(2,14): error CS0234 (same)
    MigratorTests.cs(2,14): error CS0234 (same)
    MigratorTests.cs(11,20): error CS0246: ... 'SchemaMigrator' could not be found
    SchemaTests.cs(2,14): error CS0234 (same)

RED 2, behavioural, with `Pg` written as the plan text says (only `AddTypeHandler`, without F1)
(`DOCKER_CONFIG=... DOCKER_API_VERSION=1.43 dotnet test tests/Engine.Integration.Tests`):

    Failed SchemaTests.Dapper_handles_a_nullable_DateTimeOffset_the_same_way
    Failed SchemaTests.Dapper_reads_and_writes_timestamptz_as_utc_DateTimeOffset
      System.ArgumentException : Cannot write DateTimeOffset with Offset=03:00:00 to PostgreSQL type
      'timestamp with time zone', only offset 0 (UTC) is supported.
    Failed: 2, Passed: 9, Total: 11

GREEN after adding the two `RemoveTypeMap` calls, same command: `Passed: 11, Failed: 0`.

The schema and migrator tests were first run after the implementation existed (their RED is the compile failure), so I
checked the concurrency test by mutation: with the advisory lock replaced by `SELECT @key`,
`Concurrent_migrations_apply_each_script_once` failed with `23505: duplicate key value violates unique constraint
"pg_type_typname_nsp_index"`. The file was restored and verified with `cmp`.

A temporary test (deleted, never committed) showed the container's settings: server 17.12, fsync=off,
synchronous_commit=off, full_page_writes=off.

Final, before the commit:

    dotnet build BpmnEngine.slnx -warnaserror              -> 0 Warning(s), 0 Error(s)
    DOCKER_CONFIG=... DOCKER_API_VERSION=1.43 dotnet test BpmnEngine.slnx
      Passed! - Failed: 0, Passed: 914 - Engine.Core.Tests.dll
      Passed! - Failed: 0, Passed:  11 - Engine.Integration.Tests.dll

## Files
Modified: `BpmnEngine.slnx`, `Directory.Packages.props`.
New: `src/Engine.Persistence/{Engine.Persistence.csproj, Pg.cs, Migrations/SchemaMigrator.cs,
Migrations/Scripts/0001_initial.sql}`; `tests/Engine.Integration.Tests/{Engine.Integration.Tests.csproj,
Infrastructure/{PostgresFixture,TestDatabase,DatabaseTest,Eventually}.cs, Persistence/{SchemaTests,MigratorTests}.cs}`.

## Differences from the brief
- Two extra tests: `Dapper_handles_a_nullable_DateTimeOffset_the_same_way` (guards the second F1 call, including NULL)
  and `The_migration_is_recorded_with_the_time_of_the_clock` (version, name, and `applied_at` from an offset clock).
  So the integration count is 11, not the brief's 9.
- `Job_must_belong_to_an_instance_or_a_definition` also asserts the constraint name `job_owner`.

## Self-review
- Tenant id on all nine data tables, unique indexes starting with it, the two range-partitioned tables, and the
  `job_owner` check are each covered by a test against the real catalog.
- `Eventually` has no caller or test yet; it is part of this task's interface for later tasks.
- Analyzer rules turned off: none. No `[SuppressMessage]`, no `NoWarn`.

## Concerns
1. The `DOCKER_API_VERSION=1.43` requirement and the credential-helper hang described at the top.
2. The checksum is over the script's bytes as embedded. No `.gitattributes` pins `*.sql` to LF, so a checkout with
   CRLF conversion (Git for Windows' default) would build an assembly that refuses a database migrated by a LF build.
   Suggested fix, outside this task's file list: `*.sql text eol=lf`.
3. A database that has a migration this binary does not know (an older node against a newer schema) is accepted
   silently. The brief gives no rule.
4. `Pg` changes Dapper's type map for the whole process, so other Dapper users in the same host get the UTC handler too.
5. Test databases are not dropped one by one; they go with the container. Only their connection pools are closed. With
   many more parallel tests, PostgreSQL's default `max_connections=100` may need raising.

---

## Follow-up: rulings P3, P4, P5

Commit: `5188eed test(persistence): negotiate the Docker API version; pin sql line endings`

This supersedes "Read this first" above and concerns 1, 2 and 3: plain `dotnet test` now passes on this machine.

### What changed
- **P3**, `Infrastructure/DockerApiVersion.cs` (new). `NegotiateAsync` does nothing if `DOCKER_API_VERSION` is set.
  Otherwise it takes the socket from `DOCKER_HOST` (only a `unix://` value), else `~/.docker/run/docker.sock`, else
  `/var/run/docker.sock`; sends `GET /version` over it (`SocketsHttpHandler.ConnectCallback` with a
  `UnixDomainSocketEndPoint`, 5 s timeout); and sets the variable, for this process only, when the daemon's
  `ApiVersion` is below 1.44. Any exception, a non-unix `DOCKER_HOST` or a missing socket leaves it unset.
  The pure helper is `VersionToRequest`.
- `PostgresFixture`: the container was built by a field initializer, which runs in the constructor, so Testcontainers
  was used before `InitializeAsync`. It is now built in `InitializeAsync`, after the negotiation. I did not use a
  module initializer: waiting there on async work risks a deadlock.
- **P4**, `.gitattributes` (new): `*.sql text eol=lf`. `git ls-files --eol` shows `i/lf w/lf attr/text eol=lf` for
  `0001_initial.sql`; its bytes did not change.
- **P5**: XML `<remarks>` on `SchemaMigrator` (unknown applied migrations are accepted for rolling deployments, safe
  only with expand-only migrations) and on `Pg` (the UTC `DateTimeOffset` handler is process-wide for Dapper).
  No behaviour change.
- **Credential helper**: the images are cached here, so nothing changed. On a clean machine the first pull may hang in
  `docker-credential-desktop get`; it may need `docker logout`, or an anonymous `DOCKER_CONFIG` (a directory whose
  `config.json` is `{}`) for that pull.

### TDD evidence
Before the change, `dotnet test tests/Engine.Integration.Tests` with no `DOCKER_*` variable:

    Failed! - Failed: 11, Passed: 0, Total: 11
    DockerApiException ... "client version 1.44 is too new. Maximum supported API version is 1.43"

RED for the helper, with a stub that returns `null`
(`DOCKER_API_VERSION=1.43 dotnet test tests/Engine.Integration.Tests --filter FullyQualifiedName~DockerApiVersionTests`):

    Failed ...A_daemon_older_than_the_client_is_asked_for_in_its_own_version(daemon: "1.9" / "1.41" / "1.43")
      Expected: "1.43"  Actual: null
    Failed: 3, Passed: 9, Total: 12

The 9 other cases expect `null`, so the stub passed them.

GREEN, plain commands; `env | grep ^DOCKER` printed nothing:

    dotnet build BpmnEngine.slnx -warnaserror   -> Build succeeded. 0 Warning(s), 0 Error(s)
    dotnet test BpmnEngine.slnx
      Passed! - Failed: 0, Passed: 914, Total: 914 - Engine.Core.Tests.dll (net9.0)
      Passed! - Failed: 0, Passed:  23, Total:  23 - Engine.Integration.Tests.dll (net9.0)

"A set value stays", checked end to end: `DOCKER_API_VERSION=1.44 dotnet test tests/Engine.Integration.Tests` fails
23/23 with "client version 1.44 is too new", so the fixture did not overwrite it.

### Self-review and notes
- The 12 helper cases need no Docker themselves, but they live in the assembly with the `PostgresFixture` assembly
  fixture. Without a working Docker, xUnit reports them as failed too (seen in the 23/23 run above).
- The failure paths (no socket, non-unix `DOCKER_HOST`, unreadable answer) have no automated test; only the
  version comparison does, as the ruling asked.
- Analyzer rules turned off: none.
