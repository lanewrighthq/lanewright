# Pre-flight consistency scan: Plan 5 (load test and performance tuning)

Plan: `docs/superpowers/plans/2026-12-02-load-test.md` (5 tasks, 833 lines, K103–K127, gates G1–G5, uncommitted). Owner decisions D1–D7 approved on 2026-12-02 as recommended.
Authority: spec `docs/superpowers/specs/2026-11-28-bpmn-engine-design.md` (§2, §5.11, §5.12, §6), roadmap Plan 5, rulings Q0–Q11 and S0–S7, P0–P20 where they apply, the final reviews of Plans 2–4 ("For Plan 5", "For CI"), `docs/superpowers/plans/2026-11-29-plan2-kararlar.md` ("Sonraki planlara devredilenler"), the code in `src/` and `tests/`, `docs/operations/engine-host.md`.
Date: 2026-12-02. Machine: Windows 11, Docker Desktop 29.9.3 (client and server), Docker Compose v5.7.1, PowerShell 7.6.10, .NET SDK 10.0.404. Base `d05e466`. Mode: read-only. I wrote only this file. No tracked file changed.

Method notes:
- I read every name, signature, instrument, table and option the Interfaces blocks assume in the C# source and the migrations (table C). Plan lines are `plan:<n>`.
- **Docker probe:** pulled `postgres:18.7-bookworm` (approved). Ran one container, `bpmn-preflight-pg`, on `127.0.0.1:55439`, with every D3 setting on its command line and the D3 limits (`--cpus 12 --memory 16g --shm-size 1g`), an anonymous volume and a random password kept in a scratchpad file. Probe data stayed under 1.3 GB. At the end: `docker rm -f -v bpmn-preflight-pg`; the volume is gone; the password file is deleted. No other container was touched (SigNoz `col`, `signoz-local`, `clickhouse`, `zookeeper` still up). The image stays (656 MB): the plan uses it.
- **.NET seeding probe** (`plan5-probes/seed`, the repo's `nuget.config` and `global.json`, a project reference to `src/Engine.Host`, no package, built with `--artifacts-path` into the scratchpad so no repo `bin/obj` was written): `EngineHostBuilder.Build` with a no-op `load-service` handler, the two load processes written as plan:364 says, 20 tenants, `IProcessEngine.StartAsync` in `Parallel.ForEachAsync`; then the history drain, the counts, three instances driven through the three routes, and a `MeterListener` on every meter.
- **.NET open-loop probe** (`plan5-probes/openloop`, no package): a slim Kestrel server on `127.0.0.1:51811` with `GET /noop` in one process; in a second process a dedicated pacing thread with a `Stopwatch` (plan:514), work queued to the thread pool, `SocketsHttpHandler` with 256 (and 64) connections, `MaxInFlight` 4096. I stopped the server by its PID.
- I did not run the repo's suites. "OK" means nothing was found for that row; "J*n*" points to a finding.

---

## A. Task pairs that share a file or an interface (20 rows)

| # | Tasks | Earlier task produces → later task consumes | Result |
|---|---|---|---|
| A1 | T1–T2 | `LoadProfile`, `full.json`, `ci.json` (plan:275–304) → `ScenarioCatalog.Apply`, `Workload.RatesFor` | OK |
| A2 | T1–T2 | `Payloads.Variables(plan, route, profile)` (plan:326) ← the route comes from `Workload.RouteFor` (plan:467), which is Task 2's | The seeder (Task 1) needs the route function before it exists, and the rule does not say which route the seeded half gets: J2 |
| A3 | T1–T2 | `Population.PlanFor`, `MembersOf` → `TaskFeed` member rotation | OK. The owner is a member of the plan's group (plan:366) |
| A4 | T1–T2 | `LoadTokens.Issue` → `EngineClient` (one token per user, minted before the warm-up) | OK as an interface. Key source in tests: J18 |
| A5 | T1–T2 | `LoadHost.Build` → metrics endpoints, `HostMetrics` (Task 2 modifies `LoadHost.cs`) | OK. Npgsql pool tag in a shared process: J17 |
| A6 | T1–T2 | `DatasetInfo` + `Used` (plan:351–356, 369) → `run` | The info file is keyed by database name; a clone has none: J19 |
| A7 | T1–T2/T5 | `DatabaseGuard.Require` → every verb | OK. Port rule on a CI server: J21 |
| A8 | T1–T2 | `TasksPath`, `InstancesPath` made `internal` (plan:214, 373) → `EngineClient` | The sub-routes (`/claim`, `/complete`, `/start`, `/cancel`, `/variables`) are inline literals: J9 |
| A9 | T1–T3 | `EngineHostBuilder.Meters` `internal` → `HostMetrics` listens to the whole `Engine.Runtime` meter | OK. `engine.jobs.abandoned` arrives with no tool change (plan:614) |
| A10 | T2–T3 | `RunResult`, `DatabaseStats.Diff`, `MarkdownReport` → baseline report | Three of its numbers are mis-derived as planned: J4, J5, J10 |
| A11 | T2–T3 | Scenario catalog (`slow-handler`, `fairness`, `outage`) → Task 3 order | `hang` never abandons a handler (J7); fairness has no per-tenant number (J8); backlog read from a capped gauge (J6) |
| A12 | T2–T4 | `RunRules.MinEffect`, noise band → round decision rule (plan:662, 670) | OK |
| A13 | T3–T4 | ranked findings → catalog entry conditions (plan:676–691) | OK. `pool` lacks the connection-reset candidate: J10 |
| A14 | T2–T5 | `Validity`, `Verdicts.Spec` → `Verdicts.Regression` | A baseline that lacks a number, or comes from another profile, is not refused: J12 |
| A15 | T1–T5 | `env/load.ps1` (`createdb`, `clone`, `seed`, `host`) → `ci`, `ci-accept` | OK. Template lifecycle: J19 |
| A16 | T5 – integration tests | `Consistency.FindProblemsAsync` ← `ConsistencyChecker.AssertAsync(RuntimeHarness)` delegates; project reference from Task 1 | OK structurally: the Core types it reads are public (`InstanceStateSerializer`, `InstanceState`, `WaitKind`). `AssertAsync` keeps `harness.DispatchAsync()` (ConsistencyChecker.cs:21). Rule wording: J15 |
| A17 | T1–T5 | `SpecTargets.MaxRowsPerStep` → gate verdict 3 (plan:744) | An average, not a per-step check: J5 |
| A18 | T3 – src | `engine.jobs.abandoned` +1 at `Log.JobHandlerAbandoned` (JobExecutor.cs:384), −1 in `EndAbandonedAsync` (:396) | OK |
| A19 | T4 – repo | `0004_…` migrations ← P4 (`*.sql text eol=lf`), the migrator's transaction (plan:694) | OK |
| A20 | T1 seeder – host | `Host:Roles=worker`, parallelism 32 "below the worker pool" (plan:368) ↔ `PoolSizing` | The worker-only pool is 24: J13 |

## B. Each task against itself (5 rows)

| # | Task | Result |
|---|---|---|
| B1 | T1 environment, host, dataset | **Tests:** `Seed_is_the_stationary_half_and_half` does not check routes or the `wait` variable (J2). `Seeded_state_sizes_follow_the_profile` measures `octet_length(state::text)`, which hides compression (J1). `Missing_signing_key_names_the_variable_only` mutates a process-wide variable that other tests read (J18). **Files:** complete. The tool needs no `InternalsVisibleTo` on `Engine.Runtime` or `Engine.Persistence`: `AddServiceTaskHandler`, `OptionChecks`, `IProcessEngine` are public. Probe: both load processes parse and run as written (N9) |
| B2 | T2 driver, workload, result | **Tests:** the driver tests match the rules. `MiniRunTests` checks the mix and the secrets but not the partitioned tables (J4). **Files:** the "one file" of Npgsql and hosting instrument names (plan:520) is not in the File Structure or the DRY map; nor is `RunRules` (J20) |
| B3 | T3 baseline | **Tests:** `An_abandoned_handler_is_counted_until_it_ends` is right for M5, but the `slow-handler` scenario cannot produce an abandoned handler (J7). **Files:** complete. Step 3's "15 %" is a number typed in the plan only (J20) |
| B4 | T4 rounds | **Tests/files:** per round, as the card says. Catalog complete against the roadmap's task 3 (HOT/fillfactor, batched writes → `commit-round-trips`, pool, state format). Missing candidate: J10 |
| B5 | T5 gate | **Tests:** the tolerance, missing-measurement and same-CPU cases are there. Missing: a baseline without a number, a baseline of another profile, scenario or schema version (J12). Step 5's proof (a second `SELECT 1`) is counted by `pg_stat_statements` as a non-utility statement, so it bites if J10's filter keeps non-utility statements. **Files:** complete; the moved checker's SQL contradicts plan:161 (J15) |

## C. Interface blocks checked against the code, the schema and the metrics (18 rows)

| # | Task | Existing names used | Result |
|---|---|---|---|
| C1 | T1 | `EngineHostBuilder.Build(string[] args, Action<WebApplicationBuilder>? configure = null)`, public; `configure` runs before the engine's registrations (EngineHostBuilder.cs:57–60) | OK |
| C2 | T1 | `EngineHostBuilder.Meters`: `private static readonly string[]` of 8 meters (`Engine.Runtime`, `Engine.Api`, Hosting, Kestrel, Authentication, Authorization, `Npgsql`, `System.Runtime`; :32–42) | OK; a modifier change only |
| C3 | T1 | `AddServiceTaskHandler<THandler>(string type)`, public (EngineServiceCollectionExtensions.cs:109); `ServiceTaskContext(TenantId, JobId, InstanceId, ElementId, HandlerType, Variables, Attempt)` (IServiceTaskHandler.cs:12) | OK. The context carries no due time: J8 |
| C4 | T1 | `IProcessEngine.DeployAsync`, `StartAsync(tenant, key, variables, businessKey, idempotencyKey, ct)` (IProcessEngine.cs) | OK (probe) |
| C5 | T1 | `OptionChecks.Require(bool, string owner, string problem)`, public (OptionChecks.cs:32) | OK |
| C6 | T1 | `AuthOptions` claim names `tenant`/`sub`/`groups`/`roles`; `Authority` must be absolute https unless `RequireHttpsMetadata=false` (AuthOptions.cs:45–46); `JwtSetup.Configure` sets `Authority`, `Audience`, claim types and events, never `Configuration` | OK. A load host's earlier `Configure<JwtBearerOptions>` with an `OpenIdConnectConfiguration` survives, as in `EngineApiFactory.cs:93–102`. Probe: an `api` host without `Auth:*` stops at start with `OptionsValidationException`; with `https://load.test` it starts |
| C7 | T1 | `EngineRoles.Admin/Deployer/Service` public constants (EngineRoles.cs:7–13) | OK |
| C8 | T1/T2 | `DefinitionEndpoints.PathPrefix` (internal, :19), `DeploymentEndpoints.Path` (internal, :20), `MeEndpoints.Path` (internal, :13), `TaskFilter.AssigneeName/CandidateGroupName` (public, Tasks.cs:22, 25), `PageQuery.PageName/PageSizeName` (public, IPageQuery.cs:27, 30), `IdempotencyKey.Header` (public, :10), `TasksPath` (private, TaskEndpoints.cs:20), `InstancesPath` (private, InstanceEndpoints.cs:25) | OK for these. Sub-routes are literals at TaskEndpoints.cs:31, 35 and InstanceEndpoints.cs:32, 38, 41, 44: J9. `ApiOptions.MaxPageSize` = 200 (ApiOptions.cs:23): the feed's page |
| C9 | T2/T3 | `engine.commands` (tags `command`, `outcome`: `applied`/`unchanged`/`duplicate`/`rejected`/`cancelled`/`failed`), `engine.command.duration` (s, `command`), `engine.command.conflicts` (`command`), `engine.job.delay` (s, `kind` only), `engine.jobs.acquired`, `engine.jobs.failed` (`final`), `engine.outbox.dispatched`, `engine.outbox.backlog`, `engine.outbox.oldest_age` (EngineMetrics.cs:30–49; CommandTelemetry.cs) | OK as names. No tenant on the job delay (J8). The backlog gauge counts up to 10 000 (OutboxStore.cs:52) and freezes on failure (Plan 2 M7): J6 |
| C10 | T2 | `nameof` of the Core commands: `StartInstance`, `CompleteUserTask`, `CompleteJob`, `FailJob`, `FireTimer`, `RetryIncident`, `SetVariables`, `CancelInstance` (Commands.cs); the tag is `GetType().Name` (CommandProcessor.cs:62) or `nameof(StartInstance)` (:164, TimerStartRunner.cs:47) | OK |
| C11 | T2/T3 | Tables and indexes: `user_task` PK + `user_task_assignee` (partial) + GIN `candidate_groups`; `job` PK + `job_due_service`, `job_due_timer` (0002) + `job_timer_start`; `idempotency_key` PK + BRIN + `fingerprint` (0003); `instance_summary` and `history_event` **partitioned** (0001:34, 107) | OK, except that the plan reads `instance_summary` statistics by the parent's name: J4 |
| C12 | T1/T3 | Rows per step (plan:365) against the write statements (EffectBatchWriter.cs, PostgresInstanceStore.cs:213–261) | OK per command: start 3 at `review` (2 at `approve`), complete `review` 4, complete `approve` 3 (one CTE: delete + summary insert, plus the task), job/timer 3. Non-command writes also land in the tables: the claim (UserTaskStore.cs, `ClaimSql`) and job acquisition (JobStore.cs:41): J5 |
| C13 | T1/T3 | `PoolSizing.For`: api 32, worker `MaxConcurrency` 16 + `TimerConcurrency` 4 + 4 = 24; "Sizing" line in `PoolSizing.cs` XML doc and `engine-host.md:90–91` | OK for Task 3's update. The seeder's parallelism: J13 |
| C14 | T2/D7 | `TelemetryOptions` (`OtlpEndpoint`, `ServiceName`; no sampler option yet), `LogFileOptions` (`logs/engine-.log`, 31 files, 104 857 600 bytes) | OK. D7's M4 arithmetic (100 MiB, 31 files) matches |
| C15 | T5 | `ConsistencyChecker.AssertAsync(RuntimeHarness)`: dispatches first (:21), reads with `TestContext` (:14), fails with `Assert.Fail` (:107) | OK to split as planned |
| C16 | T3 | Abandonment: a handler is abandoned only when it ignores its token (JobExecutor.cs:355, 384) | OK for the instrument; `hang` honours the token: J7 |
| C17 | T2 | The engine's data source is named `engine` (EngineServiceCollectionExtensions.cs:33, 148); Npgsql's default name is the connection string (`engine-host.md:207`) | The tool's own data source needs a name too: J17 |
| C18 | T1 | `InternalsVisibleTo`: Api, Host, Runtime, Persistence → `Engine.Integration.Tests`; Core → `Engine.Core.Tests` | OK. Adding `Engine.LoadTests` to Api and Host is enough |

## N. Infrastructure and library behaviours, probed (17 rows)

| # | Assumption (plan) | Probe result | Result |
|---|---|---|---|
| N1 | Docker works; compose and PowerShell 7 exist (plan:39, 371) | `docker version` 29.9.3/29.9.3; Compose v5.7.1; `pwsh` 7.6.10. No `psql` on the Windows PATH (the plan uses the container's) | OK |
| N2 | `postgres:18.7-bookworm` exists (plan:43, 72) | Pulled; PostgreSQL 18.7 (Debian 18.7-1.pgdg12+5); 656 MB on disk | OK |
| N3 | The image ships `pg_stat_statements` (D3) | `pg_stat_statements.control` + `.so`, extension version 1.12; also `btree_gin` (K78 option ii) and `liblz4` linked (the `toast` round) | OK |
| N4 | The D3 settings are accepted (plan:95–104) | All on the command line with `--cpus 12 --memory 16g --shm-size 1g`: `SHOW` gives `pg_stat_statements`, `fsync on`, `synchronous_commit on`, `full_page_writes on`, `shared_buffers 4GB`, `max_wal_size 16GB`, `track_wal_io_timing on` | OK. Defaults the plan does not name: `data_checksums on`, `io_method worker`, `default_toast_compression pglz`, `wal_compression off`: J16 |
| N5 | The image's data layout | `VOLUME /var/lib/postgresql`, `PGDATA=/var/lib/postgresql/18/docker` (changed in the 18 images) | J16 |
| N6 | `shared_preload_libraries` + `CREATE EXTENSION` give the statements view | `CREATE EXTENSION` works. In a migrated engine database without it: `relation "pg_stat_statements" does not exist`. The rows are cluster-wide (readable from any database that has the extension, filtered by `dbid`) | J3 |
| N7 | The statistics names the plan reads exist in 18 (plan:519–520) | `pg_stat_wal`: `wal_records, wal_fpi, wal_bytes, wal_buffers_full` (no write/sync times in 18). `pg_stat_checkpointer`: `num_timed, num_requested, num_done, write_time, sync_time, buffers_written`. `pg_stat_user_tables`: `n_tup_ins/upd/del, n_tup_hot_upd, n_tup_newpage_upd, n_dead_tup, autovacuum_count, total_autovacuum_time`. `pg_stat_database`: `conflicts, deadlocks, blk_read_time`. `pg_stat_statements`: `calls, rows, total_exec_time, wal_bytes, wal_fpi, toplevel`. `pg_stat_io` has the WAL I/O times | OK; J16 for the WAL times |
| N8 | Table statistics by table name (plan:520) | `instance_summary` and `history_event` show 0 everywhere; the writes are on `instance_summary_y2026m12` and `history_event_y2026m12` | J4 |
| N9 | The load processes parse and run as written (plan:364) | Both deploy with `Success = True` in 20 tenants. Routes: `service` reaches `approve` in 0.26–0.59 s, `timer` (`${wait}` = `PT2S`) in 2.48–2.50 s, `direct` in 0.01 s. A start without `skipReview` goes to `review` (no incident). `${group}` gives a one-element `candidate_groups`. 0 incidents | OK |
| N10 | State sizes (D4: 1.6 KB in the row, 6.8 KB through TOAST) | Text: average 2284 B, large 6806 B. Stored (`pg_column_size`): **the 6806 B states are 667–671 B**; average 1733 B. The payload `new string('x', n)` compresses to nothing under pglz | J1 |
| N11 | Seeding through `IProcessEngine` makes 2 M feasible (D4: 10–20 min) | 1 000 @ P32 worker: 1342/s (cold). **10 000 @ P32, `Host:Roles=worker`: 3527 starts/s**, outbox 4287 at the end, drained 1.3 s later. **20 000 @ P48, `api,worker`: 4449 starts/s**, drained 1.7 s later. 7 history rows per start. At P32 with the worker-only pool (24), `pending_requests` moved 3774 times in 1 000 starts. Extrapolation, linear, no slowdown assumed: 2 M in 7.5–9.5 min; at half the rate 19 min | OK (J13 on the pool) |
| N12 | Disk per instance (D2: template ≈ 7 GB, ≈ 55 GB in all) | 10 000 instances after `VACUUM (ANALYZE)` + `CHECKPOINT`: database 68.9 MB, of which history 28.3 MB (405 B per row with index), `process_instance` 20.4 MB, `outbox` 7.4 MB (empty but not truncated), `user_task` 2.9 MB, `job` 1.1 MB. Per instance about 5.5 KB beyond the fixed part. × 200 → template ≈ 11 GB with compressible payloads, ≈ 13–15 GB with incompressible ones (J1) | J11 |
| N13 | `CREATE DATABASE … TEMPLATE` works with the schema; "about a minute per clone" | `--strategy=file_copy`: 69 MB in 0.57 s; 965 MB in 1.25 s (0.97 s without the 0.28 s `docker exec` overhead, ≈ 1 GB/s). `wal_log`: 965 MB in 2.82 s (and writes the copy to WAL). `dropdb` 0.51 s. The clone has the data, migrations 1–3, the template's `reltuples`, and **fresh** `pg_stat_*` counters (all 0). Extrapolation, linear in bytes: a 13–15 GB template in 15–30 s warm; a cold copy not measured | OK |
| N14 | An in-process open-loop generator holds 4000/s with accurate scheduling (K104, D1 c) | No-op self-check, 4000/s, 20 s: 80 000 sent, schedule lag p50 0.019 ms, p99 0.322 ms, max 1.376 ms. HTTP, 4000/s, 30 s + 5 s warm-up, 256 connections: 120 000 sent, 0 dropped, 0 failed, **achieved 4000.0/s**, lag p99 0.045 ms, latency from due p50 0.126 / p99 0.348 / max 8.3 ms, 2.27 cores. 8000/s: 160 000 sent, 0 dropped, achieved 8000.0/s, latency p99 0.603 ms, 2.87 cores. 4000/s on 64 connections: p99 0.428 ms | OK (J14 on when the self-check runs) |
| N15 | Npgsql 10.0.4 instruments (plan:520 "operation count", "pool use and waits") | `db.client.operation.duration` (its count is the operation count), `db.client.operation.failed`, `db.client.operation.npgsql.bytes_read/bytes_written/executing/prepared_ratio`, `db.client.connection.count`, `db.client.connection.max`, `db.client.connection.npgsql.create_time/pending_requests/timeouts`. No wait-time histogram | J17 |
| N16 | Host instruments | `http.server.request.duration`, `http.server.active_requests`, `kestrel.*` (queued connections and requests) present; the engine's as in C9; no instrument for job slots in use (plan:619) | J17 |
| N17 | Statements per command (plan:520, 722) | Seeding 20 000 starts: `INSERT process_instance` 20 003 calls (WAL 2.0 KB each), history `COPY` 42 calls (2.9 KB WAL per start), outbox 0.78 KB, `user_task` 0.49 KB, `job` 0.30 KB, `SELECT … process_definition … ORDER BY version DESC` 20 003 calls (K25), and **`SET SESSION AUTHORIZATION DEFAULT` 39 788 calls** (Npgsql's reset on pool return, about two per start). WAL ≈ 6.6 KB per start, in line with plan:85's ≈ 6 KB per command | J10 |

## D. Hand-over items into Plan 5 → the task that implements each (27 rows)

| # | Item (source) | Implemented by | Result |
|---|---|---|---|
| D1 | Roadmap task 1: scenarios with the 25/50/20/5 mix, 2 M seeded | T1, T2 (K105: the 20 % from the routes) | OK after J2 |
| D2 | Roadmap task 2: `pg_stat_statements`, WAL, conflict rate, p99 | T2 sampling, T3 report | `pg_stat_statements` needs J3; WAL I/O times J16 |
| D3 | Roadmap task 3: HOT/fillfactor, batched writes, pool, state format | T4 catalog | OK |
| D4 | Roadmap task 4 / spec §6: a short load test in CI | T5 + D6 a (no pipeline, S7) | OK after J12, J21 |
| D5 | Spec §5.12 targets (4000/s, p99 < 50 ms, drift < 2 s, 3–4 rows) | `SpecTargets`, `Verdicts.Spec` | Rows: J5 |
| D6 | Spec §5.11 state ≤ 8 KB typical | D4 state sizes | Compression: J1 |
| D7 | Plan 2 #1: collapse the commit (K18) | T4 `commit-round-trips` | OK |
| D8 | Plan 2 #2: timer lane (I1) and drift with a hung handler | P17 done; T2 `slow-handler` | `hang` honours the token: J7 |
| D9 | Plan 2 #3: fillfactor, autovacuum, lz4, partial outbox index (M11) | T4 `hot-fillfactor`, `autovacuum`, `toast`, `dispatcher` | OK; `toast` needs J1 to have a real entry condition |
| D10 | Plan 2 #4: a key on every command | T2 `keyed`, T4 `idempotency-keys` | OK |
| D11 | Plan 2 #5: fairness across tenants | T2 `fairness` | No per-tenant number: J8 |
| D12 | Plan 2 #6: dispatcher at batch 500; stop measuring the backlog after every batch (M7) | T4 `dispatcher` | Backlog source: J6 |
| D13 | Plan 2 #7: conflict rate with 10 branches | T2 `contention` | OK; mix check: J7 |
| D14 | Plan 2 #8: `FindAsync` on an ended instance probes every partition (K8) | T2 `reads` | Partition count: J22 |
| D15 | Plan 2 #9: M12 crash loops, M5 abandoned handlers | M5: T3 instrument; M12: D7 deferred (owner) | OK for the instrument; exercising it: J7 |
| D16 | Plan 2 #10: watch the real-time tests on CI (M14) | — | J22 |
| D17 | Plan 2 Task 10 M2: run the history fallback once under load | T3 hand measurement (plan:618) | OK |
| D18 | Plan 2 Task 12 M3 / M7: gauges freeze, "Before Plan 5" | K125 moves it to a round | J6 (a deviation the owner should see) |
| D19 | Plan 2 M11: definition cache, outbox index, `HistoryPayload` copy | T4 `definition-cache`, `dispatcher`; the buffer copy is not in the catalog | OK (the copy is small; a round may name it) |
| D20 | plan2-kararlar: migration locks in the deploy runbook | T4 "Migrations and locks" | OK |
| D21 | Plan 3 #1: completion p99 with the API's read and claim | T2 `complete-group`; T4 `completion-path` | OK |
| D22 | Plan 3 #2 / M2 / K78: inbox reads with shared group names | T2 lists, `reads`; D7 | OK |
| D23 | Plan 3 #3: pool timeout; "Sizing" line | T4 `pool`; T3 Step 6 | OK |
| D24 | Plan 3 #4 / M4: database stopped; log volume | T2 `outage`; D7 | OK |
| D25 | Plan 3 #5: 4 MiB deployment, many versions | T2 `deploy`, T4 `definition-cache` | OK |
| D26 | Plan 3 #6 limits; #7 look at one exported trace; final-fix: sampling, `CONNECT` spans | D7 rows; T2 `telemetry`, T4 `telemetry` | #7 is not a step: J22 |
| D27 | Plan 4: real-token smoke; 4 MiB through the real proxy; "For CI" | T1 Step 7; proxy stays with the owner (plan:144); T5 pipeline list | OK |

Rows checked: A 20 + B 5 + C 18 + N 17 + D 27 = **87**.

---

## Findings and proposed rulings

Each ruling is worded to paste into task briefs. "If wrong" is the cost if the ruling is the wrong call.

### High

**J1 — Tasks 1–3 (D4): a payload of one repeated character compresses away, so the large state never takes the TOAST path.**
- Evidence: plan:113 promises 10 % of states at ≈ 6.8 KB "stored through TOAST"; `Payloads.Variables` gives a payload of `PayloadBytes` / `LargePayloadBytes` (plan:284–285, 326) and the test checks only its serialized size (plan:389). The probe used `new string('x', n)`: the 6806-byte states are stored in **667–671 bytes** (`pg_column_size`), inline, compressed by pglz. The 1 KiB states are not compressed (below the 2 KB TOAST threshold).
- Why it matters: `large-state` (plan:533) then measures nothing; the `toast` round's entry condition (plan:680) can never be met; WAL bytes per command, disk (D2) and `walBytesPerCommand` in the gate are all lower than with real data. The test `Seeded_state_sizes_follow_the_profile` (plan:406) uses `octet_length(state::text)`, so it passes either way.

*Ruling:*
- "`Payloads` fills the payload with incompressible text that depends only on the instance index: for example base64 of a SHA-256 chain seeded by the index, cut to the size. No `Random`.
- `Seeded_state_sizes_follow_the_profile` also asserts `pg_column_size(state)` > 0.9 × `LargePayloadBytes` for the large share, and that those rows have TOAST storage in use (`pg_total_relation_size` of the TOAST table > 0).
- `Payload_has_the_profile_size` also asserts that `System.IO.Compression.BrotliEncoder` (or `GZip`) shrinks the payload by less than 10 % (a test-only check; no package)."

*If wrong:* none. Real variables are closer to incompressible than to one repeated character.

**J2 — Tasks 1–2 (K110): the seeded `review` half needs the route and the `wait` variable, with the mix's shares; the route function is Task 2's.**
- Evidence: the route is chosen at the `route` gateway when `review` completes (plan:364), from the instance's own `route` variable. `Payloads.Variables(plan, route, profile)` is Task 1's (plan:326), but the only route function is `Workload.RouteFor` in Task 2 (plan:467), and the Seeder rule (plan:368) does not say which route the seeded half carries. Lists are read oldest first (`ORDER BY created_at, id`, UserTaskStore.cs:53, 61), so the feed hands out seeded tasks first: 1 M seeded `review` tasks at 1000 completions/s last ~17 min, longer than a 10-minute window (`ci`: 10 000 at 100/s = 100 s > 60 s).
- Why it matters: seeded without a route (or all `direct`), no worker command is produced during the window: `MeasuredMix` timer/job ≈ 0 against 20 %, so every run is `invalid` (plan:521). Seeded with `route = timer` but no `wait`, the timer has no duration at the gateway.

*Ruling:*
- "The route sequence moves to Task 1: `Population.PlanFor(i)` returns the route as well (a counter sequence with exact shares from `SpecTargets.Mix` and `ServiceShareOfTimerJob`), and `Workload.RouteFor` calls that same function for new starts. One function, used by both (DRY map row).
- Every seeded instance at `review` carries `route` and `wait` (`TimerDelay`); instances at `approve` carry them too, harmlessly.
- `Seed_is_the_stationary_half_and_half` also asserts the route shares over the `review` half (exact counts) and that every state has `wait`.
- `MiniRunTests` seeds through the same `Seeder`, so it fails if the seeded routes are wrong."

*If wrong:* none.

**J3 — Tasks 1, 2, 5 (D3): no step creates the `pg_stat_statements` extension in the engine databases.**
- Evidence: plan:93–98 and Task 1 Step 5 (plan:422) set only `shared_preload_libraries`. The probe: in a migrated engine database on the preloaded server, `SELECT … FROM pg_stat_statements` fails with `relation "pg_stat_statements" does not exist` until `CREATE EXTENSION`. The guard lets the tool connect only to `engine_load_*` databases (plan:162), so it cannot read the view from `postgres` either.
- Why it matters: plan:519 then makes every statement list empty and every statement verdict "not measured". The baseline report loses its main instrument (roadmap task 2), and the gate fails every run (plan:749), or passes against a baseline that also lacks the number (J12).

*Ruling:*
- "`load.ps1 createdb` runs `CREATE EXTENSION IF NOT EXISTS pg_stat_statements` in the new database through `psql` in the container. A seeded template therefore has it, and its clones inherit it.
- `run` treats a missing extension on a `docker` environment as an invalid run (exit 2, problem "pg_stat_statements is not installed in this database"), not as "not measured".
- Task 1 Step 5 confirms `SELECT count(*) FROM pg_stat_statements` in `engine_load_seed_ci`. The CI list (Task 5) names the step."

*If wrong:* none. The extension adds views and functions only; `SchemaTests` look at the engine's objects.

### Medium

**J4 — Tasks 2, 3, 5: the partitioned tables' statistics are on the partitions, not on the parent.**
- Evidence: `instance_summary` and `history_event` are `PARTITION BY RANGE` (0001:34, 107). Probe: after 10 000 starts and 3 ended instances, `pg_stat_user_tables` shows `instance_summary` and `history_event` with 0 everywhere, and `instance_summary_y2026m12` with 3 inserts, `history_event_y2026m12` with 70 033. Plan:520 counts the rows of `instance_summary` by name.
- Why it matters: `rowsWrittenPerCommand` misses one row for every ended or cancelled instance, so the gate's absolute verdict and the report's table sizes are too low.

*Ruling:* "`StatSql` reads table statistics and sizes for a table and all its partitions (`pg_partition_tree(<table>)` joined to `pg_stat_user_tables` / `pg_total_relation_size`), summed under the parent's name. `MiniRunTests` asserts that the `instance_summary` inserts in the window equal the instances that ended in it (approve completions + cancels)."
*If wrong:* none.

**J5 — Tasks 2, 5: `rows-per-command` is a mix average over every write; spec §5.12 limits each step.**
- Evidence: plan:520 divides all inserts, updates and deletes of six tables by the applied commands; plan:744 compares that to 4. Writes that are not commands land in the same tables: each group completion's claim (`UPDATE user_task`, UserTaskStore.cs `ClaimSql`; 1000/s at full) and each job acquisition (`UPDATE job … locked_by`, JobStore.cs:41; 800/s). By the design counts (plan:365) the mix averages about 3.2 rows per command, about 3.6 with those updates. A step that wrote 6 rows would still pass the average.
- Why it matters: the verdict cannot see the regression it is named for.

*Ruling:*
- "The table-statistics number is reported as `rows-written-per-command-mean` and stays in the result and the gate's regression set (tolerance with the others).
- The spec's per-step limit is a test, not a load verdict: `Load/RowsPerStepTests` (a `DatabaseTest` on the load processes) runs each step of plan:365 alone on a fresh instance (start at `review`, start at `approve`, complete `review` on each route, `CompleteJob`, `FireTimer`, complete `approve`, `SetVariables`, `CancelInstance`) and asserts that the rows the step's commit writes in the six tables are ≤ `SpecTargets.MaxRowsPerStep`. It counts them from the `n_tup_*` deltas (partitions summed, J4) read with `Eventually` outside a transaction, because other sessions flush their statistics about once a second (or from the commit's effects through the harness's `InterceptingInstanceStore`). Gate verdict 3 becomes 'that test is green on the commit'."

*If wrong:* one more integration test class.

**J6 — Tasks 2–3 (and Plan 2 M7): the outbox backlog in the timeline comes from a gauge that stops at 10 000 and freezes on failure.**
- Evidence: plan:519 samples "outbox backlog" from the hosts. `engine.outbox.backlog` counts "up to 10 000" (EngineMetrics.cs:39–42; `BacklogCountLimit = 10_000`, OutboxStore.cs:52), and keeps its last value while dispatching fails (Plan 2 M7, triaged "Before Plan 5"; K125 moves it to a round). The probe's 20 000-start seed ended with 10 000 rows waiting.
- Why it matters: at 4000/s the gauge is full after 2.5 s of lag, so "the outbox backlog grows at the target rate" (`dispatcher` entry condition, plan:685) is not observable; in `outage` the gauge shows the value from before the failure.

*Ruling:*
- "The timeline's backlog is `n_tup_ins − n_tup_del` of `outbox` since the first snapshot, plus `n_live_tup`, from `pg_stat_user_tables` (statistics, so plan:161 holds). The gauge is recorded beside it and labelled 'engine gauge (capped at 10 000, M7)'.
- The baseline report states that M7 was triaged 'Before Plan 5' and that K125 defers it; the owner confirms at G3."

*If wrong:* none.

**J7 — Tasks 2–3: `hang` never produces an abandoned handler, and the catalog does not say which scenarios skip the mix check.**
- Evidence: `hang` "awaits until cancelled" (plan:342, 370). The executor abandons only a handler that ignores its token (JobExecutor.cs:355, 384); one that honours it ends at `HandlerTimeout` (30 s) as a failed attempt. So `slow-handler` (plan:534) leaves `engine.jobs.abandoned` at 0, and the M5 hand-over is not exercised. In `slow-handler` the service lane does 16 jobs per 30 s, so the timer/job share falls toward the timer half; `fairness`, `contention` (only `load-parallel`), `outage`, `telemetry` variants and `deploy` also change the mix or have none. Plan:524 says such a scenario "says so", but no row does.
- Why it matters: the drift verdict of `slow-handler` is never computed (the run is `invalid` by the mix), and the abandoned-handler instrument is never seen under load.

*Ruling:*
- "`LoadHandlerOptions.Mode` gets `ignore`: it awaits `Delay` without the token, so the executor abandons it at the timeout. `slow-handler` uses `ignore` with `Delay` > `HandlerTimeout`; the report shows `engine.jobs.abandoned` rising and returning to 0.
- The catalog gets a column `Mix check` (yes/no). It is 'no' for `contention`, `slow-handler`, `fairness`, `outage`, `deploy`; 'yes' for the others. `Validity` reads that column, and a 'no' scenario still has every other validity rule.
- `Catalog_scenarios_validate` also asserts that every scenario has the column set."

*If wrong:* one more handler mode.

**J8 — Task 2 (Plan 2 #5): the `fairness` scenario has no per-tenant measurement.**
- Evidence: `engine.job.delay` is tagged with `kind` only (EngineMetrics.cs:98–103). `ServiceTaskContext` carries the tenant but no due or creation time (IServiceTaskHandler.cs:12). The plan's answer is "another tenant's job delay" (plan:535).
- Why it matters: the scenario can show that something got slower, not that tenant B waited behind tenant A, which is the question.

*Ruling:*
- "`complete-assigned` sends, as one of its two small variables, the completion's due time (Unix ms). `LoadServiceHandler` records, per tenant, `now − that time` in a `LatencyHistogram` (the handler's own lane delay as a client sees it) and the load host serves it in `GET /load/metrics` beside the meters.
- `fairness` reports that number for `t01` and for the other tenants. No `src/` change; a tenant tag on `engine.job.delay` stays a tuning-round question (cardinality)."

*If wrong:* the number includes the review completion's own commit time (milliseconds), equally for every tenant.

**J9 — Tasks 1–2: the API's sub-routes are inline literals, so the client must type them.**
- Evidence: `TaskPath + "/claim"`, `+ "/complete"` (TaskEndpoints.cs:31, 35); `"/start"`, `"/history"`, `"/cancel"`, `"/variables"` (InstanceEndpoints.cs:32, 38, 41, 44). The plan makes only `TasksPath` and `InstancesPath` internal (plan:214, 373), and its review focus says "no path … typed as a literal" (plan:591).
- Why it matters: the plan's own rule cannot be met as written; a renamed route gives 404s that the client counts as `Failed`.

*Ruling:*
- "`EngineClient` holds the five segments once, as named constants, with a comment that they mirror the API.
- `Load/EngineClientRouteTests` builds the load host, reads its `EndpointDataSource`, and asserts that every route template the client uses exists with its HTTP method.
- No further `Engine.Api` change (S5's limit: modifiers only)."

*If wrong:* none. The alternative (constants in `Engine.Api`) is a small change the owner may prefer; then name them in S5's way.

**J10 — Tasks 2–5: statements per command include Npgsql's pool reset.**
- Evidence: probe, seeding 20 000 starts: `SET SESSION AUTHORIZATION DEFAULT` was called 39 788 times (about two per start, one per pool return). The engine prepares statements (`MaxAutoPrepare` 64, EngineOptions), so Npgsql resets a returned connection with a statement sequence instead of `DISCARD ALL`; `pg_stat_statements.track_utility` is on by default and counts them. Only the first statement of the sequence was in my top-8 list; the rest was not re-probed.
- Why it matters: `statementsPerCommand` (plan:520, 722) mixes engine statements with reset statements, so the report's "statements per command and their mean times" (plan:619) overstates the engine's own count. The reset is also real server work, and the `pool` round (plan:686) does not list `No Reset On Close` as a candidate.

*Ruling:*
- "`DatabaseStats` reports `statementsPerCommand` for the engine's statements and `resetStatementsPerCommand` apart. The reset statements are named by their fixed texts in `StatSql` (one constant list). The gate's tolerance applies to the engine's number.
- The `pool` round's change list adds `No Reset On Close=true` on the engine's data source (a host default; P-rulings on session state must still hold), measured like every other change."

*If wrong:* one constant list to keep in step with Npgsql's reset text, pinned by `MiniRunTests` (the list must match at least one row).

**J11 — D2: the disk estimate is low by about half; the 80 GB ask is likely exceeded.**
- Evidence: probe (N12): 68.9 MB for 10 000 seeded instances after `VACUUM`; history is 7 rows per start at about 405 B per row with its index (plan:79 assumed 5 rows and about 190 B). Projection at 2 M: template 11 GB (compressible payloads) to 13–15 GB (J1); one 30-minute run database ≈ template + 29 M history rows × ~0.4 KB ≈ 11–12 GB + summaries and dead rows ≈ 25–30 GB. Template + two run databases + 16 GB WAL + the image ≈ **80–95 GB**, against ≈ 55 GB estimated and 80 GB asked (plan:86–87).
- Why it matters: G2 (plan:423) will show it, but the owner approved 80 GB. `docker_data.vhdx` on `C:` grows and does not shrink by itself.

*Ruling:* "Task 1 Step 6 (G2) shows the measured projection against the 80 GB ask and stops if it is above it. The plan keeps one run database at a time unless a before/after pair needs two, and the README says how to compact `docker_data.vhdx` after `load.ps1 destroy`."
*If wrong:* none; `C:` has 278 GB free.

**J12 — Task 5: the gate can pass against a baseline that lacks a number or was made differently.**
- Evidence: plan:749 fails a number the run could not measure, but says nothing about a number the baseline lacks (`baseline × (1 + tol)` with a null baseline). `Regression(result, baseline)` (plan:731) does not compare profile, scenario, label, `SchemaVersion` or the PostgreSQL settings. A baseline made without the extension (J3) or on another profile would make verdicts 4–5 meaningless.
- Why it matters: "a gate that cannot pass vacuously" (owner's rule).

*Ruling:*
- "`ci-accept` refuses to write a baseline that has a null in any gated number or fails any `Validity` rule.
- `check --baseline` exits 2 when the baseline file is missing, unreadable, of another `SchemaVersion`, profile, scenario or label, or has a null gated number; or when the D3 settings, `data_checksums` (J16) or the PostgreSQL major version differ from the baseline's.
- `GateTests` add `A_baseline_without_a_number_is_refused` and `A_baseline_of_another_profile_is_refused` (exit 2)."

*If wrong:* none.

### Low

**J13 — Task 1: the seeder's parallelism is above the worker-only pool.**
- plan:368 says parallelism 32 is "below the worker pool". With `Host:Roles=worker` the pool is 16 + 4 + 4 = 24 (PoolSizing.cs; JobExecutorOptions defaults). Probe: at P32 with the worker role, `db.client.connection.npgsql.pending_requests` moved 3774 times in 1 000 starts; 10 000 starts ran at 3527/s. At P48 with `api,worker` (pool 56): 4449/s.

*Ruling:* "The `seed` verb sets `Engine:MaxPoolSize` = parallelism + `PoolSizing.WorkerOverhead` + the two lanes' concurrency, or caps the parallelism at the pool minus those. The seeding report records the rate, the parallelism and the pool."
*If wrong:* a slower seed, nothing else.

**J14 — Task 2: the self-check runs on an idle machine, and the result does not keep the schedule lag.**
- The self-check (plan:514) runs before the hosts are loaded. Probe on an idle machine: no-op lag p99 0.322 ms at 4000/s, which leaves 3× headroom to the 1 ms limit. During a run, PostgreSQL (12 CPUs), two nodes and the generator share 24 cores. Latency from the due time keeps the numbers honest, but a lagging generator is not named.

*Ruling:* "`ActionStats` keeps the send lag (send start − due) p50/p99/max. `Validity` marks a run invalid when the window's send-lag p99 is above `SelfCheckLimit` ('the generator lagged'). The self-check stays as the start gate."
*If wrong:* none.

**J15 — Tasks 1, 5: the tool's SQL scope is wider than plan:161 and K109 allow.**
- plan:161 limits the tool's SQL to statistics in `StatSql.cs`. But the dataset check needs `count(*)` and element counts of `user_task` at `ci` (plan:369), and Task 5 moves the checker's SQL over `process_instance`, `user_task`, `job`, `incident`, `outbox`, `history_event`, `instance_summary` into `Database/Consistency.cs` (plan:204, 752).

*Ruling:* "plan:161 reads: the tool's SQL is constant, parameterized where it has values, and read-only: statistics and the dataset counts in `StatSql.cs`, and the consistency checker in `Consistency.cs`, moved verbatim. Q6 still holds for the engine; these are a test tool's reads (as the integration tests' checker is today)."
*If wrong:* none.

**J16 — PostgreSQL 18 specifics the compose file and the result must carry.**
- The 18 images declare `VOLUME /var/lib/postgresql` with `PGDATA=/var/lib/postgresql/18/docker` (N5); the volume habit from ≤ 17 (`…/data`) does not match.
- `data_checksums` is on by default in 18 (N4), so hint-bit changes write full-page images; `io_method` is `worker`.
- WAL write and sync times are in `pg_stat_io` (object `wal`), not in `pg_stat_wal` (N7); checkpoints are in `pg_stat_checkpointer`.

*Ruling:* "`docker-compose.yml` mounts the named volume at `/var/lib/postgresql`. `EnvironmentInfo` records `data_checksums`, `io_method`, `wal_compression` and `default_toast_compression` with the D3 settings. `StatSql` reads WAL I/O times from `pg_stat_io` and checkpoints from `pg_stat_checkpointer`."
*If wrong:* none.

**J17 — Task 2: Npgsql and host instruments.**
- The tool's own `NpgsqlDataSource` (application name `engine-load-stats`, plan:490) needs a data source `Name` as well: Npgsql's default name is the connection string, which becomes the `db.client.connection.pool.name` tag (`engine-host.md:207`). In a shared process (`MiniRunTests`, the in-process seeder) `HostMetrics` would copy it into the result.
- `dbOperationsPerCommand` (plan:520) is the count of `db.client.operation.duration` (N15); it also counts acquisition, the dispatcher, maintenance and health checks. Npgsql has no pool wait-time histogram: "waits" are `pending_requests` and `timeouts`. No instrument gives "slots in use" (plan:619).

*Ruling:* "Every data source the tool builds sets `Name = "engine-load-stats"`. `HostMetrics` keeps Npgsql measurements only for pool name `engine`. The report labels `dbOperationsPerCommand` as 'all operations of the node per applied command' and takes pool waits from `pending_requests` and `timeouts`; slots in use are not reported (or derived from `engine.jobs.acquired` minus completions, labelled so)."
*If wrong:* none.

**J18 — Tasks 1, 5: how the secrets reach the processes and the tests.**
- `LoadTokens.Key` is a static property read from `ENGINE_LOAD_SIGNING_KEY` (plan:336–338). Tests that set and clear that variable (plan:416) race with the other `Load/` tests in the same process.
- `docker compose` reads `.env` from the compose file's folder (`env/`), not from `artifacts/load/.env` (plan:371).
- `POSTGRES_PASSWORD` is visible in `docker inspect`; acceptable on this machine, but it must not reach `EnvironmentInfo`.

*Ruling:* "`LoadTokens` is built from `IConfiguration` (`Load:SigningKey`, which the environment variable `Load__SigningKey` or `ENGINE_LOAD_SIGNING_KEY` fills); tests pass a key generated per test. `load.ps1` calls `docker compose --env-file artifacts/load/.env`. `A_run_writes_no_secret` also checks the password."
*If wrong:* none.

**J19 — Task 1: the template and clone lifecycle.**
- `CREATE DATABASE … TEMPLATE` fails while any session, including an autovacuum worker, is on the template. After a 2 M seed, autovacuum may visit it.
- `DatasetInfo` lives in `artifacts/load/datasets/<database>.json` (plan:352). A clone has a new name and no file; `run` on the template itself would mark it used and change it.

*Ruling:* "After `VACUUM (ANALYZE)` and `CHECKPOINT`, `load.ps1 seed` sets `ALTER DATABASE … WITH ALLOW_CONNECTIONS false` on the template (and back to true for a re-seed). `load.ps1 clone` copies `<template>.json` to `<clone>.json` with `Used = false`. `run` refuses a database whose name starts `engine_load_seed_`."
*If wrong:* none.

**J20 — DRY map and numbers typed outside their homes.**
- Missing from the map (plan:187–204): `RunRules` (Task 2 → Tasks 2–5), the route sequence (J2), the instrument-name constants file (plan:520), `ScenarioCatalog`, `LoadHandlerOptions`.
- Numbers outside `SpecTargets`, the profiles, `GateTolerances` or `RunRules`: the `rate` floor 99 % (plan:522), the A/A disagreement 15 % (plan:633), five `ci-accept` runs and the "twice the spread" factor (plan:751), the 1 % `reltuples` tolerance (plan:369).

*Ruling:* "Add the five rows to the map. Move the four numbers into `RunRules` (`RateFloor`, `AaDisagreement`, `AcceptRuns`, `ToleranceSpreadFactor`, `EstimateTolerance`). `ci-accept`'s median and spread check is done by a tool verb (`check --accept`), not by the script."
*If wrong:* none.

**J21 — Task 5: the CI list.**
- `DatabaseGuard` refuses port 5432 (plan:330). The list allows "a PostgreSQL 18 with `pg_stat_statements` preloaded" (plan:753), which normally listens on 5432. PostgreSQL also cannot limit a role to database names `engine_load_*`.
- The list does not name `CREATE EXTENSION` (J3), the image pull (656 MB on disk), or Plan 2's M14 (real-time tests on a slower agent).

*Ruling:* "The port rule is 'never this machine's shared server': `load.ps1` and the guard refuse port 5432 on `127.0.0.1`/`localhost` only. The CI list says: a dedicated server or the Docker image, a role with `CREATEDB` on a server with nothing else on it, the extension step, the pull size, and that the integration suite's real-time tests (M14) are watched there."
*If wrong:* none.

**J22 — Hand-over items with no step.**
- Plan 3 #7: "look at one exported trace: no query string, token or variable value". The `telemetry` scenario exports to SigNoz (plan:537) but no step looks.
- Plan 2 #8 (K8): `FindAsync` on an ended instance probes every monthly partition. A clone has the partitions maintenance made (probe: default + 3 months); production after a year has 12 or more.
- Plan 2 #10 (M14): see J21.

*Ruling:* "Task 3 Step 4 adds: in the `telemetry` run, open one trace of a completion in SigNoz and record which tags it has (no query value, token or variable). The `reads` report states the number of `instance_summary` partitions and gives the probe time per partition, so the cost at 12 or 24 months is computed, not guessed."
*If wrong:* none.

---

## Must any approved decision (D1–D7) change?

No option changes. One number needs the owner:
- **D2's disk ask.** The measured projection (J11) is about 80–95 GB for the template, two run databases, WAL and the image, against 80 GB asked. `C:` has 278 GB free. G2 shows the real figure; the owner may want to raise the ask now.
- D1 c holds: the in-process generator kept 4000/s and 8000/s exactly, with lag p99 ≤ 0.6 ms and no package.
- D2 a holds: the image exists, has the extension, and runs every D3 setting.
- D3 holds, plus `CREATE EXTENSION` in each `engine_load_*` database (J3), which stays inside the container.
- D4 holds: seeding reached 3527–4449 starts/s, so 2 M takes about 8–10 minutes if the rate holds. J1 and J2 change only how the payload and the seeded routes are made.
- D5, D6 and D7 hold. D7's fairness item needs J8's measurement; M12 stays deferred.

## Not verified

- **Seeding at 2 M:** measured at 10 000 and 20 000 only; the rate at 2 M (indexes larger than the cache, a 14 M-row history partition) is extrapolated.
- **The engine under HTTP load:** the generator was measured against a trivial endpoint, not the engine.
- **A cold 13–15 GB clone:** measured 1 GB/s on a freshly written 965 MB database; a cold copy through the WSL2 disk may be slower.
- **Npgsql's full reset sequence (J10):** only `SET SESSION AUTHORIZATION DEFAULT` was seen in the top-8 list; the container is removed.
- **K78's group-list cost at 1 M open group tasks:** not built at that size.
- **`docker pause` behaviour (`outage`)** and the compose file itself: the probe used `docker run` with the same settings.
- **The repo's suites:** not run (baseline at `d05e466` per the plan: Core 972, Integration 955).
