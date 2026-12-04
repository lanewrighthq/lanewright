# Plan 5, Task 1 — load environment, load host and the seeded dataset: report

Implementer: Sonnet 5.5 / high. Date: 2026-12-02. Branch `claude/bpmn-project-review-4debd3`, base `45ae65e`.

**Commit:** `8214520711ff96d7999217e123c4156ed5c54a6c`
`test(load): load host, profiles, load processes and the seeded dataset` — 50 files, +3014 / −3. Not committed: this report, `.superpowers/` ledgers.

Mode of all numbers below: Windows 11, Docker Desktop (WSL2), the dedicated container `bpmn-load-pg` (PostgreSQL 18.7, `127.0.0.1:55432`). Label: **indicative — one laptop**.

---

## 1. Changes per file group

| Group | Files | What |
|---|---|---|
| `src/` (no behaviour) | `Engine.Api.csproj`, `Engine.Host.csproj` (`InternalsVisibleTo Engine.LoadTests`); `InstanceEndpoints.cs`, `TaskEndpoints.cs` (`InstancesPath`, `TasksPath` private → internal); `EngineHostBuilder.cs` (`Meters` private → internal) | Three modifiers and two `InternalsVisibleTo`, as the plan says |
| Solution and test project | `BpmnEngine.slnx`, `Engine.Integration.Tests.csproj` | New project in the solution; project reference from the integration tests |
| Tool: project and verbs | `tests/Engine.LoadTests/Engine.LoadTests.csproj`, `Program.cs`, `Commands/*` | Console `Exe`, no new package (`Npgsql` already central). Verbs `host`, `seed`, `token`, `budget check`, `budget project`, `dataset clone`. Exit codes 0 done / 1 failed / 2 refused. `dotnet test BpmnEngine.slnx --list-tests` lists only the Core and Integration assemblies (checked) |
| Spec numbers, profiles | `SpecTargets.cs`, `Profiles/{LoadProfile.cs,full.json,ci.json}`, `Results/RunRules.cs` | `full` (20 tenants × 1000 users, 2 M, 4000/s) and `ci` (4 × 50, 20 000, 400/s) as embedded resources; `--Load:Key=Value` overrides; `Validated()` |
| Processes | `Processes/{load-main.bpmn,load-parallel.bpmn,LoadProcesses.cs}` | The two processes of the plan (the probe's files, parsed and run by the real engine); every id, variable and route name is a constant |
| Population | `Populations/{Population,Payloads,Shares,RouteSequence}.cs` | Deterministic, no `Random`; exact shares by a counter; routes in the plan (J2); incompressible payload (J1) |
| Hosting | `Hosting/{LoadHost,LoadTokens,LoadServiceHandler,DatabaseGuard}.cs` | `EngineHostBuilder.Build` + local signing key + one handler + loopback rule; guard before anything opens |
| Seeding, database, disk | `Seeding/{Seeder,DatasetInfo,DatasetFile}.cs`, `Database/{StatSql,StatsDataSource,DatasetReader}.cs`, `Disk/DiskBudget.cs` | In-process seeder through `IProcessEngine` (no SQL, no state format); dataset file and its check; the tool's own constant read-only SQL; disk budget logic |
| Environment | `env/docker-compose.yml`, `env/load.ps1` | D3 settings in the compose file only; script: `up down destroy status footprint createdb dropdb clone seed host psql token` |
| Tests | `tests/Engine.Integration.Tests/Load/*` (9 files, 90 tests) | see §4 |

## 2. How each ruling was applied

| Ruling | Applied |
|---|---|
| T4 (disk 80 GB, 1 % only) | Only the 1 % (`ci`, 20 000) seed was run; measured; projection in §5; **the full seed was not started**. Budget is the single named setting `$DiskBudgetGb = 80` in `load.ps1`; `Assert-DiskBudget` runs before `seed` and before `clone` (and calls the tool's `budget check`, which is unit-tested). A test pins "one setting, checked in both functions". |
| T5 (J3) | `createdb` runs `CREATE EXTENSION IF NOT EXISTS pg_stat_statements` in every new load database. Confirmed: `SELECT count(*) FROM pg_stat_statements` in `engine_load_seed_ci` → 1074 rows; clones inherit it. Never run on 5432. |
| T6 | Port 5432 refused in `load.ps1` (`Assert-Settings`) and in `DatabaseGuard` (on this machine's loopback hosts only, J21). Only `bpmn-load-*` names created/removed, by name. The owner's other containers untouched. Key and password are generated into git-ignored `artifacts/load/.env`; nothing printed (a test scans the script's printing lines). The repo suites used the dedicated container as `ENGINE_TEST_POSTGRES`, not the shared server. |
| J1 | `Payloads.Text`: SHA-256 chain as URL-safe base64, cut to length, seeded by the instance index. Measured: large states stored at 6.9 KB (probe's repeated-`x` payload: 670 B). Tests: `Seeded_state_sizes_follow_the_profile` asserts `pg_column_size(state)` and a non-empty TOAST relation. |
| J2 | `InstancePlan` carries `Route`; `RouteSequence.For(k)` is the one function (the seeder uses `k = index / 2`, so the review half is exact: 40 % service / 40 % timer / 20 % direct). `Workload.RouteFor` (Task 2) must call `RouteSequence.For`. Every seeded state has `route` and `wait`; `Seeded_instances_carry_the_route_and_the_wait_in_the_mix_shares` checks exact counts. |
| J3, J11, J16 | see T5, T4; compose mounts `/var/lib/postgresql` (J16), a test forbids `/var/lib/postgresql/data`. `status` prints `data_checksums`, `io_method`, `wal_compression`, `default_toast_compression`. |
| J13 | `Seeder.PoolSizeFor(p) = p + PoolSizing.For(Worker, defaults)` = 32 + 24 = 56; the `seed` verb sets `Engine:MaxPoolSize` from it and prints parallelism and pool. |
| J17 | `StatsDataSource.Name = "engine-load-stats"` (data source name and application name). |
| J18 | `LoadTokens` is built from `IConfiguration` (`Load:SigningKey`); tests pass a generated key. `load.ps1` uses `--env-file artifacts/load/.env`. Password never in a log, result or message. |
| J19 | `ALTER DATABASE … ALLOW_CONNECTIONS false` after `VACUUM (ANALYZE)` + `CHECKPOINT`; clone sets it `true` on the clone and copies the dataset file with `Used=false` (`dataset clone`); `DatabaseGuard.RequireRunnable` refuses `engine_load_seed_*` (for Task 2's `run`). Measured: template `f`, clone `t`. |
| J15, K109 | The tool's SQL is constant text in `StatSql`, parameters as values; no SQL built from text. |
| J20 | `RunRules.EstimateTolerance` (0.01) is the only number; no other tolerance typed. Task 2 extends `RunRules`. |
| J21 | The guard's port rule is "5432 on this machine's loopback". |

## 3. RED evidence

1. After the tests were written and the project reference added: `dotnet build BpmnEngine.slnx -warnaserror` → `error MSB3202: The project file ...\tests\Engine.LoadTests\Engine.LoadTests.csproj was not found.` (1 error).
2. With a skeleton project (csproj + empty `Main`): 30 errors, all `CS0246`/`CS0234`/`CS0103` for the missing namespaces and types (`Engine.LoadTests.Hosting`, `.Profiles`, `.Populations`, `.Seeding`, `.Disk`, `LoadProfile`, `DiskBudget`, `LoadServiceHandler`, …).
3. Behavioural RED (J1): I replaced `Payloads.Text` with `new string('x', length)` and ran `PopulationTests` + `SeederTests`: **2 of 25 failed** (`Payload_does_not_compress_and_differs_per_instance`, `Seeded_state_sizes_follow_the_profile`). Reverted; both pass.
4. First GREEN run had 2 failures that were test bugs, fixed: a regex that backtracked into the password check, and the J1 compression bound (see deviations).

## 4. Verification

| What | Command / mode | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj` | **972 / 972** |
| Integration, whole | `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3`, `ENGINE_TEST_POSTGRES` = the dedicated container (55432); the process ended by itself | **1045 / 1045**, 0 failed, 71 s (955 baseline + 90 new) |
| New tests alone (after the last script edit) | `-namespace Engine.Integration.Tests.Load` | **90 / 90** (3.8 s) |
| Leftover `engine_test_*` databases afterwards | `pg_database` count in the container | 0 |
| `dotnet test BpmnEngine.slnx --list-tests` | | lists Core and Integration only |
| `load.ps1 up` | | healthy; `SHOW`: `shared_preload_libraries=pg_stat_statements`, `fsync/synchronous_commit/full_page_writes=on`, `data_checksums=on`, `io_method=worker`, `max_connections=200`, `shared_buffers=4GB`, `max_wal_size=16GB`, `track_io_timing`/`track_wal_io_timing=on` |
| `load.ps1 createdb engine_load_seed_ci`, `psql … count(*) FROM pg_stat_statements` | | 1074 |
| `load.ps1 seed ci` | | 20 000 instances, see §5 |
| `load.ps1 clone engine_load_seed_ci engine_load_ci_1` | | clone connectable, dataset file copied, `Used=false`; 5.8 s end to end (script, budget check, tool start, copy of 144 MB) |
| Refusals (script) | `createdb engine`, `createdb postgres`, `dropdb` of a template, `destroy` w/o `-Force`, `clone` from a non-template, clone named like a template, `seed nosuch`, `seed ../ci`, `seed ci` again, `psql template1` | all refused before any docker call that changes anything |
| Refusals (tool) | port 5432 with a password in the string; missing connection string; `budget check` over budget | exit 2, message never holds the password |
| Load host smoke (Step 7, partial) | host `api` on the clone, token from the `token` verb | `/me` with token 200 `{"tenantId":"t01","userId":"u0001","groups":["g01"],"roles":["engine-service"]}`; no token 401; `/health/live` 200; host stopped by PID. The modeler page itself was not driven (optional, with the owner) |

Test list (90): `LoadProcessTests` 4, `PopulationTests` 17, `DatabaseGuardTests` 18, `SeederTests` 8, `LoadHostTests` 10, `LoadHandlerTests` 4, `DiskBudgetTests` 8, `LoadEnvironmentTests` 21 (theory rows counted; sums to 90). `Run_refuses_a_dataset_that_does_not_match`, `A_database_outside_the_prefix_is_refused`, `Load_host_accepts_a_load_token_and_runs_the_load_handler`, `Load_host_refuses_a_non_loopback_address` keep the plan's names.

## 5. G2: footprint measured at 1 %, and the projection (the full seed was NOT started)

### Measured (20 000 instances, profile `ci`, after `VACUUM (ANALYZE)` + `CHECKPOINT`)

| Item | Measured |
|---|---|
| Seeding rate | 3,452 starts/s (5.8 s, parallelism 32, pool 56); a second seed of the same profile into a probe database: 1,517 starts/s (13.2 s). History drained 0.5–1.6 s after the last start. `load.ps1 seed ci` end to end 19.4 s |
| Template `pg_database_size` | **144,012,991 B (137.3 MiB)** |
| An empty migrated database (2 instances; schema, 5 partitions, extension) | 8,910,527 B (fixed part) |
| Per seeded instance, beyond the fixed part | 6,755 B, history included |
| `history_event` (7 rows per start, 140 000 rows) | 71.9 MB = 50 % of the template; 513 B per row with its index |
| `process_instance` (heap 37.0 MB + TOAST 16.7 MB + index 1.3 MB) | 55.0 MB; stored state: min 1,780 B, mean 2,370 B, max 6,896 B (TOAST at 6.8 KB, uncompressed) |
| `user_task` / `job` / `outbox` | 5.4 MB / 2.1 MB / 0.7 MB |
| One clone | 143.9 MB (same bytes); copy 144 MB in well under the 5.8 s end-to-end |
| WAL written by one 20 000-instance seed (LSN difference, migrations included) | 193.6 MB = 9.7 KB per start |
| WAL on disk now | 3.3 GB (the whole integration run, the seeds and the clones; `min_wal_size` 2 GB) |
| Logs / results | 316 bytes (the dataset file). The seed writes no log file |
| Image | 649.7 MB |
| `docker_data.vhdx` | 50.30 GB before; **55.57 GB after** all of Task 1 (the 1 % seed, probes, the full integration run). It does not shrink by itself |
| Free on `C:` | 272.9 GB now (278 before) |

### Projection to 2 000 000 instances (linear in the variable part; `budget project`)

Template: 8.9 MB + 100 × 135.1 MB = **13.52 GB = 12.6 GiB**. Of it: history 7.2 GB, `process_instance` 5.5 GB, `user_task` 0.5 GB, `job` 0.2 GB. This sits at the top of the pre-flight's 11–15 GB. Seeding time at 1.5–3.5 k starts/s: **10–22 minutes**, plus `VACUUM (ANALYZE)`. WAL written by the seed: about 19 GB (on disk capped by `max_wal_size` = 16 GiB). Index and cache effects at 2 M are not measured, so the 100× is a floor for the indexes.

### Against the 80 GB budget (GB = 2^30 B)

Assumption for the run growth (not measured until Task 2's driver exists): 4 history rows per command at the measured 513 B/row, 7.2 M commands in a 30-minute window (29 M rows = 13.9 GiB), instance summaries 0.3 GiB, dead rows before vacuum 2.2 GiB (D2's figure). WAL on disk at its cap (16 GiB), the image 0.6 GiB.

| Configuration | Projected disk | Against 80 |
|---|---|---|
| The full seed itself (template growing, WAL at its cap, image) | 12.6 + 16 + 0.6 = **29 GiB** | fits |
| Template + one clone, before any run (the T4 definition) | 12.6 + 12.6 + 16 + 0.6 = **42 GiB** | fits |
| Template + one 30-minute run database (clone 12.6 + growth 16.4 = 29) | 12.6 + 29 + 16 + 0.6 = **58 GiB** | fits |
| Template + two 30-minute run databases (a before/after pair kept at once) | 12.6 + 58 + 16 + 0.6 = **87 GiB** | **over by 7 GiB** |
| Template + two 10-minute run databases (growth ≈ 5.5 GiB each) | 12.6 + 36 + 16 + 0.6 = **65 GiB** | fits |

**Conclusion for G2:** the 80 GB budget holds for everything the plan needs if one 30-minute run database is kept at a time (58 GiB), or pairs are kept only for the 10-minute windows (65 GiB). Two 30-minute run databases at once (87 GiB) do not fit. Options if the owner wants both: keep only one run database and record its numbers before cloning the next; or raise the budget to ~90 GB (C: has 273 GB free); or cut `max_wal_size` (changes checkpoint behaviour, so it is a measured round). `load.ps1` will refuse a clone that crosses 80 GB.

**Stop for the owner (G2):** the full seed is not started; it needs the owner's OK. `$BytesPerInstanceEstimate` in `load.ps1` is 7000 (the measured 6,755 rounded up).

## 6. What exists now

- Container `bpmn-load-pg` (healthy, `127.0.0.1:55432`), project `bpmn-load`, network `bpmn-load_default`; volume `bpmn-load-pgdata`; image `postgres:18.7-bookworm` (pulled earlier). **Left running and kept for Task 2.**
- Databases: `engine_load_seed_ci` only (frozen: `datallowconn=false`; extension installed; 144.0 MB). **Kept for Task 2.**
- Files (git-ignored): `artifacts/load/.env` (generated password and signing key), `artifacts/load/datasets/engine_load_seed_ci.json` (`commit` reads `45ae65e`: the HEAD when it was seeded, before this commit existed).
- Removed: the clone `engine_load_ci_1`, the probe databases (`engine_load_probe_empty`, `engine_load_probe_wal`), all `engine_test_*` databases. The host smoke process was stopped by PID. Scratchpad probe datasets are outside the repo.
- No process of mine is running.

## 7. Deviations from the plan text

1. **Namespace `Engine.LoadTests.Populations`** (plan: `Population`): a namespace with the same name as its type made `Population` resolve to the namespace in sibling namespaces. Type names are as in the plan.
2. **`InstancePlan(Index, Owner, Group, AtApprove, Large, Route)`** and **`Payloads.Variables(plan, profile)`** (no `route` argument): J2 puts the route in the plan; the index seeds the payload (J1).
3. **`LoadTokens`** is an instance built from the setting `Load:SigningKey` (J18); the `KeyVariable` constant and `ENGINE_LOAD_SIGNING_KEY` are gone, `load.ps1` sets `Load__SigningKey`. Test renamed `Missing_signing_key_names_the_setting_only`.
4. **`LoadHandlerOptions.Mode`** is an enum `LoadHandlerMode {Noop, Slow, Hang}`, `Tenants` an `IReadOnlyList<string>`. The handler takes a `TimeProvider` (so its tests use a fake clock). J7's `ignore` mode and J8's lag histogram are Task 2's and not here.
5. **`LoadProfile`** gets `SeedParallelism` and `ExactDatasetCounts`, and a loader `LoadProfile.Read(name, args)`.
6. **`DatasetCounts`** has an `Estimated` flag (an estimate puts all tasks in `AtReview`, because it cannot tell the two tasks apart; only the sums are compared, within `RunRules.EstimateTolerance`). `Seeder.SeedAsync(parallelism, commit, progress, ct)` takes the commit; the constructor takes an optional `TimeProvider`.
7. **J1's compression test:** the ruling asks that gzip saves less than 10 %. No JSON-safe text can meet that: base64 carries 6 bits per 8-bit character, and a Huffman coder saves 18 % (measured: 1024 → 817 bytes). The unit test bounds the saving at 30 % and has a control (a repeated-character payload saves more than 90 %, so the test can fail). The real check of J1 is the stored size, `pg_column_size`, asserted in `SeederTests` and measured above.
8. **Extra pieces beyond the file list:** verbs `budget` and `dataset clone`, `Disk/DiskBudget.cs`, `Commands/`, `Database/{StatsDataSource,DatasetReader}.cs`, `Results/RunRules.cs` (Task 2 extends it), `Resources/EmbeddedFiles.cs`, test classes `LoadHandlerTests`, `DiskBudgetTests`, `LoadEnvironmentTests`, `LoadFiles`. `StatSql.cs` exists already (Task 2 adds the statistics queries).
9. **Repo suites ran against the dedicated container** as `ENGINE_TEST_POSTGRES` (S6/G8 mode), not the shared server (T6). Two test-only server differences matter: `max_connections` 200 and `fsync=on`; the suite passed.
10. **Step 7:** only the load-host half (token verb, `/me` 200/401, health) was run. The modeler page smoke (deploy 201/200, marker, 403) needs a person at the page.
11. **`load.ps1 seed`** refuses a template that has a dataset file (a re-seed means drop with `-Force` and `createdb` again); `clone` drops its half-made clone if the dataset file cannot be copied; `host` refuses a database that does not exist.

## 8. Notes for Task 2 and the reviewer

- `Workload.RouteFor(k)` must call `RouteSequence.For(k, profile)`. For new starts use `plan with { AtApprove = false }` so `skipReview` is not sent.
- `DatabaseGuard.RequireRunnable` is for `run`; `DatasetInfo.Check` + `DatasetFile` + `DatasetReader.CountsAsync(exact: profile.ExactDatasetCounts, …)` are the dataset check. `run` must set `Used` before its first request (the setter is not written yet: `DatasetFile.WriteAsync(..., info with { Used = true })`).
- `HostMetrics`/the two metrics endpoints are not here (Task 2 modifies `LoadHost.cs`).
- `StatsDataSource` already keeps Npgsql's pool name `engine-load-stats` apart from the engine's `engine` (J17).
- Seed rate varied 3.5 k → 1.5 k starts/s between two identical seeds on this laptop; use a range, not one number, when the full seed time is quoted.
- A full integration run takes 71 s on the dedicated container (the shared server needed ~470 s in earlier reports).
