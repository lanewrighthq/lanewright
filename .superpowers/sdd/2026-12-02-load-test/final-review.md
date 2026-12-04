# Plan 5 (load test) — final review before merge — 45ae65e..11cf88a

Reviewer: Fable 5.2. Date: 2026-12-03. Scope: Tasks 1–3 and the fix commits (93 files). Tasks 4 and 5 were dropped and are not judged.
Rulings read: T0–T10 (T10: local PostgreSQL on 127.0.0.1:5432, no Docker). Earlier findings (task-1-review, task-2-review) are not repeated.

How I checked: I read every file under `tests/Engine.LoadTests`, the `src/` diff, `docs/performance/README.md` and the load tests that
carry a claim in their name. I ran two things, both without a database: `load.ps1 args ...`, and the real `Join-ToolArguments` function
(taken from the script) on the argument shapes of `seed`. I recomputed the plan formula of `Population.PlanFor` for the full profile.
**Not done:** no build, no test run, no load run, no database command (read-only review; a test run of another session may hold the binaries).

**Counts:** Critical 0, Important 4, Minor 15.

---

## Critical

None. No path in the script or the tool creates, drops or alters a database outside `engine_load_*` by itself, changes a server
setting, or stops a process. The `src/` changes are safe (see "Production code").

---

## Important

### I1. `seed` overrides (commit 11cf88a) go around the disk gate, and the large-state seed cannot be made beside the normal template

`tests/Engine.LoadTests/env/load.ps1:366-383`

- **What is wrong (a): the gate plans with the file, the tool seeds with the override.** Line 374 reads `ActiveInstances` from the
  profile *file* and line 375 plans `instances * $BytesPerInstanceEstimate` (7000 bytes, measured with `LargeShare 0.10`). The overrides
  in `$Rest` reach the tool (line 382) but not the gate. Checked: `Join-ToolArguments` passes `--Load:Name=full` and
  `--Load:ActiveInstances=2000000` through unchanged, and `SeedCommand.cs:30` reads the profile name from the last `--Load:Name`
  (`LoadProfile.cs:105-115` accepts it, because the name then matches the file it opens).
- **Failure scenarios.**
  1. `load.ps1 seed full --Load:LargeShare=1` (the one use the commit names): every instance gets the 6144-byte payload instead of
     10 % of them. That is at least +4.6 KB per instance for one stored copy of the state, so at least +9 GB for 2 M instances that the
     gate does not plan (more if the history keeps a copy). T4/T8 make this gate the owner's protection for drive C:.
  2. `load.ps1 seed ci --Load:ActiveInstances=2000000` or `load.ps1 seed ci --Load:Name=full`: the gate plans 20 000 x 7000 = 140 MB, the
     tool seeds 2 M instances (about 13 GB) into `engine_load_seed_ci`.
- **What is wrong (b): the target name ignores the override.** Line 368 always builds `engine_load_seed_<profile>`, and line 372 refuses
  a database that has a dataset file. So `seed full --Load:LargeShare=1` is refused while the normal 2 M template exists; the only way is
  `dropdb engine_load_seed_full -Force` (hours of seeding lost). task-3-report.md:194-195 expects "a second template"; the script cannot
  make one.
- **Fix.** Ask the tool for the effective profile instead of reading the JSON in the script (for example a `budget`/`seed --dry-run`
  verb that prints instances, large share and both payload sizes), and plan
  `instances * (base + LargeShare-dependent part)` with a second measured constant. Refuse `--Load:Name` in `$Rest`. Give the template a
  suffix for a variant (for example `seed full large --Load:LargeShare=1` -> `engine_load_seed_full_large`). Add a script test that
  `Invoke-Seed` forwards `$Rest` and that the gate sees the same numbers.
- Small, same lines: with no extra argument the tool gets one empty argument (`$Rest` becomes `$null`, and `@(...) + $null` adds an
  element; verified: `[seed] [--Load:Name=ci] []`). The configuration reader ignores it today. Same idiom at lines 398 and 417. Use
  `@(Join-ToolArguments ...)`.

### I2. The end of a window is not fault-tolerant: a slow or dead node, or a slow statistics read, ends the run with no result file

`tests/Engine.LoadTests/Running/RunOrchestrator.cs:262, 292-299, 410` with `Database/StatsDataSource.cs:16` and `Program.cs:42-52`

- **What is wrong.**
  1. `ObserveWindowAsync` catches `HttpRequestException or NpgsqlException` only (line 410). A metrics read that hits the client's 15 s
     timeout (`HostMetricsClient.cs:10`) throws `TaskCanceledException`. Lines 200 and 284 catch that type; line 410 does not. The
     observer task faults, `await observer` (line 259) rethrows **after the driver has finished the whole window**, and `Main` does not
     handle it (it handles a cancellation only when Ctrl+C was pressed).
  2. Lines 293, 294 and 299 are outside any `try`: `stats.SnapshotAsync`, the second `hostMetrics.SnapshotsAsync` and the exact count.
     Line 282 (the same node read) is guarded, line 294 is not. If a node is down at the end, the guarded read adds a problem and the
     unguarded one then kills the run. The validity rule "A node's metrics are missing" (`Validity.cs:26-29`) can therefore not be
     reached for a node that died.
  3. `CollectTimeout` is 60 s (line 68) and covers the 3 s settle, the snapshot, the node read and the count. Commit 58d9daa raised the
     command timeout to 300 s because 30 s lost two 30-minute runs; the 60 s token fires first, so the 300 s can never be used here.
     The `OperationCanceledException` is not handled either.
- **Failure scenario.** `ramp` step 5 (1.25 x) or a 30-minute run on the 2 M dataset: the API node needs more than 15 s for
  `/load/metrics`, or the statistics snapshot needs more than 57 s. The run goes on to its end, then the process dies with a stack trace
  and writes no `result.json` — exactly the runs whose numbers are wanted. The class comment (line 52-53) promises the opposite.
- **Fix.** One helper for "read at the end": catch `HttpRequestException`, `TaskCanceledException`/`OperationCanceledException` (not from
  `ct`), `NpgsqlException`; add a problem; always write the (invalid) result with the client numbers. Add `TaskCanceledException` to
  line 410. Make `CollectTimeout` at least the command timeout plus the settle, or drop the command-timeout change. Test: a
  `HostMetricsClient` whose node stops answering in the window still gives a result file with a problem.

### I3. A run does not check what its nodes are: another database, or nodes without the scenario's arguments, give a valid result

`tests/Engine.LoadTests/Running/RunOrchestrator.cs:86-110`, `Results/Validity.cs:20-56`, `Results/Verdicts.cs:60`,
`Profiles/ScenarioCatalog.cs:12-16, 71-97`

- **What is wrong (a): the database.** The run reads the dataset file and the statistics of the database named in *its* connection
  string. The nodes are started by hand (`load.ps1 host ... <database>`) and report counters only (`HostMetrics.cs:14`); nothing says
  which database a node is on.
- **Failure scenario.** Nodes still run on `engine_load_run_ci1`; the operator clones `engine_load_run_ci2` and runs
  `load.ps1 run baseline engine_load_run_ci2`. Dataset check: passes (fresh clone). The nodes apply commands on `ci1`. Statistics of
  `ci2`: zero rows written, so `RowsWrittenPerCommand = 0 / commands = 0.0` (`DatabaseStats.cs:131, 159`) and the verdict
  `rows-per-command` is `AtMost(0.0, 4)` = **pass**; active instances did not move, so "stationary"; statements exist and are empty.
  Result: valid, exit code 0 possible, every database number is zero, the latency numbers are from a used dataset, and `ci2` is marked
  used. (With the full profile the budget allows one run database, and `dropdb` fails while nodes are connected, so this is mostly a
  `ci`-size risk, and a risk when the api node and the worker node are started on different databases.)
- **What is wrong (b): the scenario.** `ScenarioInfo.HostArguments` and `Operator` are declared and never read (grep: only the
  declaration). `run slow-handler`, `fairness` and `telemetry` neither check nor print what the nodes must be started with.
- **Failure scenario.** `load.ps1 run slow-handler <db>` against nodes started without `--Load:Handler:Mode=Ignore`: no handler is
  abandoned, timer drift is fine, the run is valid and the report says the question "does drift hold beside hung handlers" was
  measured.
- **Fix.** Let `/load/metrics` (or a small `/load/info`) return the node's database name, handler mode/delay/tenants and trace ratio;
  refuse the run before the first request when a node's database is not the run's or the scenario's `HostArguments` are not in effect.
  As a second line: a validity rule "commands were applied and the database saw no row written".

### I4. The seeded population ties stage, large state and tenant together; the baseline hardly touches a large state in the review half

`tests/Engine.LoadTests/Populations/Population.cs:70-77`, `Populations/Shares.cs:10-15`, `Workloads/Actions.cs:39-40`,
`Workloads/TaskFeed.cs:92-93`

- **What is wrong.** `tenant = index % Tenants`, `AtApprove = index % 2 == 1`, `Large = Shares.Hit(index, 0.10)` (true exactly when
  `index % 10 == 9`). The periods 2 and 10 divide the tenant counts 20 (`full`) and 4 (`ci`). Recomputed for `full`:
  - t01, t03, ... t19: **every** seeded instance waits at `review`; t02, t04, ... t20: **every** one at `approve`.
  - **All** large instances are in t10 and t20 (100 % of those tenants, 0 % elsewhere), and **all** of them wait at `approve`
    (`index % 10 == 9` is odd). No seeded instance at `review` is large.
  - New starts of a run use the same `PlanFor(index)`, so their large states are also only in t10 and t20.
  This is the bug class that fcbf4c3 fixed for the route (`RouteSequence.ForInstance`, its comment explains it); stage and size still
  have it. The shares are exact only over all tenants together.
- **Failure scenario.** The feed visits the users tenant by tenant, and the lists show the seeded tasks first
  (`UserTaskStore.cs:53, 61`: `ORDER BY created_at, id`). `complete-assigned`
  (25 % of the commands) and the timer and job commands that follow it work for minutes on one odd-numbered tenant's seeded review
  instances, none of which is large; only the short visits of t10 and t20 reach a large state. The dataset says "10 % large", the
  review half of the baseline measures close to 0 %: the TOAST path is under-weighted, in the optimistic direction. `fairness` has the
  same skew (its hot tenant t01 has no seeded approval).
- **Why tests did not see it.** `PopulationTests.cs:27-41` asserts the shares over all plans only.
  `WorkloadTests.cs:58-70` ("Every_tenant...") groups the *review* plans by tenant, so it silently checks half of the tenants and does
  not assert the group count.
- **Fix.** Take stage and size from their own digit of the index, as the route does (for example
  `rest = index / Tenants; n = rest / (UsersPerTenant * GroupsPerUser)`; stage from `n % 2`, large from `Shares.Hit(n / 2, share)`), and
  assert per tenant: review share, approve share, large share at each stage. This changes the dataset: **the 2 M template must be
  seeded again** (owner decision). Until then the baseline report should say that large states are not in the review half.

---

## Minor

1. **Server-wide numbers on a shared server.** `Database/StatSql.cs:69, 72-76, 78` read `pg_stat_wal`, `pg_stat_io` (wal) and
   `pg_stat_checkpointer`: all cluster-wide. After T10 the server is shared (T9: the repo suites run on it). WAL bytes, full-page
   images, WAL sync time and checkpoints per command include every other database; the report prints them without a note
   (`Results/MarkdownReport.cs:150-151`), and the comparison calls a 5 % WAL difference a change. An Integration run in parallel creates
   and drops databases and writes much WAL. Fix: label the numbers "server-wide", and add a validity rule or a note from
   `pg_stat_database` (commits/blocks written in other databases during the window).
2. **Read order is not symmetric.** `RunOrchestrator.cs:377-378` reads nodes then database; `:293-294` reads database then nodes. The
   command count is wider than the database span on both sides, so rows, statements and WAL per command are biased low by the time
   of the first snapshot (about 0.5–1 % in a 60 s `ci` window, far less in 10 minutes). Read the nodes after the database both times.
3. **K108 lives only in the script.** `fsync`, `synchronous_commit`, `full_page_writes` and the other D3 settings are checked by
   `load.ps1:137-147`; `Validity.cs:49-52` checks only `pg_stat_statements`. A run started with the tool directly, or with a typed
   `--Load:Server`, is valid with `fsync=off`. The settings are already in the result: add the rule there (`check` then covers stored
   files too).
4. **`load.ps1 psql <db> "<sql>"` is a free superuser SQL channel** (`load.ps1:428-437`): the name is checked, the SQL is not
   (`DROP DATABASE other`, `ALTER SYSTEM` work). The header (lines 7-10) and README:5-6 promise that nothing else is changed. Also
   `CHECKPOINT` (line 387) and `createdb --strategy=file_copy` force server-wide checkpoints (harmless, but it is work on the shared
   server). Fix: say in the header that `psql` is the operator's own hand, or drop the SQL argument; mention the checkpoints.
5. **Loopback check parses the address by hand.** `Hosting/Addresses.cs:12-20` with `Commands/RunCommand.cs:54-61`:
   `http://127.0.0.1:80@example.org` gives host `127.0.0.1` here, while `Uri.Host` is `example.org`; the run would send its tokens
   there. Only a typed address can do this. Fix: `Loopback.IsHost(uri.Host)` (or `uri.IsLoopback`) in `RunCommand.Parse`.
6. **Exit codes overlap.** (a) A `throw` in `load.ps1 run` (settings differ, no database: lines 411-416) ends PowerShell with 1, which
   README:39 defines as "a verdict failed". (b) A ramp cancelled between two steps returns the code of the finished steps, 0 possible
   (`RunOrchestrator.cs:140, 157`). (c) `Program.cs:47-52` reports every `InvalidOperationException` as "refused" (2), also
   `ObjectDisposedException` and the failed seed check (`SeedCommand.cs:76`). Fix: `exit 2` for script refusals of `run`; mark a ramp
   that did not run all steps; throw a tool exception type for rules.
7. **Torn read in `InstanceRing`.** `Workloads/TaskFeed.cs:188-203`: a slot is a `InstanceRef?` struct (flag, string, Guid) written
   and read without a lock; a read during a write can pair one tenant with another instance id -> a 404 on `get-instance` -> `Failed`
   -> the `failures` verdict (limit 0) fails. Very rare. Fix: store a reference (a class or a boxed record) so the swap is atomic.
8. **A dropped feed item stays "handed out".** `TaskFeed.cs:102-106, 134-139, 156`: `TryWrite` on a full `DropWrite` channel
   discards the item (and returns true), but its id is already in `_handed`, so the task is not offered again for one to two
   generations. Check the count before `TryAdd`, or use `Wait` mode and look at the result.
9. **`--Load:RunId` goes into `Path.Combine` unchecked** (`RunOrchestrator.cs:334-335`): `..\..\x` or an absolute path writes the
   result outside `artifacts/load`. Check it with a name pattern, as `DatasetFile.PathOf` does.
10. **The name pattern accepts a trailing newline.** `Hosting/DatabaseGuard.cs:19` and `load.ps1:77` end in `$`; in .NET that also
    matches before a final `\n` (checked in PowerShell). Use `\z`.
11. **The node's metric listener allocates on every measurement.** `Hosting/HostMetrics.cs:97-106, 158-173`: `KeyOf` builds and sorts
    strings for each measurement of each instrument (commands, HTTP, every database operation) before the lookup. At 4000 commands/s
    this is garbage in the process under test. Cache the key per instrument and tag set.
12. **DRY and constants** (owner rule; none is a behaviour bug):
    - `load.ps1:443-452` (`Invoke-Token`) repeats the environment handling and the `dotnet` call of `Invoke-Tool` (`:216-234`).
    - `load.ps1:381, 398, 417`: the same `Join-ToolArguments @($Rest | Where-Object { $_ })` three times; `:379, 418`: the commit read twice.
    - `load.ps1:296-298`: the status list repeats the 13 names of `$ServerSettings` (`:53-67`) beside 5 more.
    - `'postgres'` as the maintenance database is typed 11 times (`load.ps1:141, 187, 191, 196, 246, 251, 256, 261, 268, 299, 458`),
      next to a block that says "the only place these are typed".
    - `Client/EngineClient.cs:59` and `Workloads/TaskFeed.cs:48`: the same `PageSize = new ApiOptions().MaxPageSize`.
    - JSON options made five times (`EngineClient.cs:58`, `HostMetricsClient.cs:11`, `DatasetFile.cs:12`, `DeployRunner.cs:55`,
      `RunResult.cs:118`); the last one's comment says it is "the one JSON setting of the tool".
    - `Results/MarkdownReport.cs:56, 150, 221` type `1024.0 * 1024 (* 1024)` beside the helper `Mib` (`:232`) and
      `DiskBudget.BytesPerGb`.
    - `Hosting/DatabaseGuard.cs:13-19`: `Prefix`, `MaxSuffixLength = 40` and the pattern literal `^engine_load_[a-z0-9_]{1,40}$` state
      the same two facts twice.
    - Eighteen `"Load:..."` keys are typed as literals (`Commands/*.cs`, `LoadTokens.cs:17`, `LoadServiceHandler.cs:29`,
      `SettingKeys.cs:25`) although `LoadProfile.Section` exists and `SettingKeys` builds the engine's keys from constants.
13. **Tests whose name says more than they assert.**
    - `WorkloadTests.cs:58` `Every_tenant_and_every_short_stretch_of_starts_take_every_route`: checks only tenants that have a
      review plan (half of them); see I4.
    - `PopulationTests.cs:27` `Plans_are_deterministic_and_hit_the_shares_exactly`: shares over all plans only.
    - `RowsPerStepTests.cs:34` `Every_step_of_the_load_processes_...`: measures `load-main` only; the start of `load-parallel` (one
      instance and ten jobs in one step) is not measured.
    - `LoadEnvironmentTests.cs:64` `..._creates_or_drops_only_load_databases`: asserts that four functions contain the text
      `Assert-LoadName`; not the order, and not `Invoke-Psql`.
    - `LoadEnvironmentTests.cs:99` `..._no_destructive_docker_verb`: cannot fail any more; line 68 already asserts that the script has
      no `docker`.
    - `LoadEnvironmentTests.cs:110` `Arguments_..._reach_the_tool_in_one_piece`: tests the `args` verb; nothing asserts that `seed`,
      `host` and `run` forward `$Rest` (11cf88a has no test).
    - `WorkloadTests.cs:105` `Scenarios_change_what_the_catalog_says_and_nothing_else`: "nothing else" is not asserted.
    - `LoadHandlerTests.cs`: no test of `Ignore`, the mode `slow-handler` and `engine.jobs.abandoned` depend on.
14. **Stale text.** `Hosting/LoadTokens.cs:102` tells the operator "load.ps1 up makes one"; there is no `up` verb since T10 (the key
    is made by any verb that needs it). Comments in `MiniRunTests.cs:109` and `DiskBudgetTests.cs:67` still describe the container.
15. **No scope note for `deploy`.** `RunOrchestrator.cs:338-348`: the deploy scenario writes no environment, no validity and no
    label line; its exit code is its own. Fine for now; say it in README:80, or write the label line into `deploy-result.json`.

---

## Checked and found in order

- **Safety on the owner's server (focus 2).** Every `createdb`/`dropdb`/`ALTER DATABASE` sits behind `Assert-LoadName` with an
  anchored, case-sensitive pattern; `dropdb` has no `--force`, so it cannot end sessions; templates need `-Force`; the outage scenario
  is refused twice; no `ALTER SYSTEM`, no service command, no process kill anywhere (grep). The tool's own SQL (`StatSql.cs`) is
  constant, read-only text with `$n` parameters, and statistics are never reset. `DatabaseGuard` runs before any connection in every
  verb (`LoadHost.cs:46-49`, `StatsDataSource.cs:22-25`, `SeedCommand.cs:36`, `RunOrchestrator.cs:75-78`).
- **Secrets (focus 3).** The connection string holds no password (pgpass); the signing key travels as an environment variable of the
  child process and is removed in `finally`; `artifacts/` and `.env` are git-ignored and nothing under `artifacts` is tracked. A result
  holds the bound `LoadProfile` only (not the argument list), the named server settings, normalized statement text and no host or user
  name. `DatabaseGuard.Parse` and `LoadTokens.Decode` do not echo their input. The only printed token is the `token` verb, by design.
  The one soft spot is Minor 5.
- **Production code (focus 4).** `src/` diff: two `private const` -> `internal const` route paths, `EngineHostBuilder.Meters`
  `private` -> `internal`, two `InternalsVisibleTo`, and `engine.jobs.abandoned`. The counter is +1 in the `finally` of
  `JobExecutor` only when the handler still runs (`JobExecutor.cs:385`) and -1 as the first line of the continuation that always
  runs (`:401`), so it is balanced; it costs nothing on the normal path; `TelemetryTests.cs:150-174` pins +1 then -1. No public
  API, behaviour or hot-path change.
- **Measurement maths (focus 1).** Latency from the due time; half-open window `(WarmUp, Total]`; `Sent` equals the sum of the
  outcomes and the abandoned calls; a null or insufficient number never passes; the rate uses the clock read where the nodes' counters
  are read; percentiles are nearest-rank on 2 % buckets. Memory is bounded (series cap, feed queues, `HandedSet`, rings, timeline).
- **Rules (focus 5).** No empty catch without a reason (the ones without a body are cancellation filters; see I2 for the one that is
  too wide/narrow); disposables are in `using`/`await using`; I/O is async except one-time startup reads and the pacing thread, which
  blocks by design.

---

**Verdict: Ready after fixes.** I1–I3 are small code changes in the tool and the script; I4 needs the owner's decision because it
changes the dataset (a new 2 M seed). Nothing in `src/` blocks the merge.

---

## Fix round (2026-12-04)

Commits on `claude/bpmn-project-review-4debd3`, after 11cf88a: 9cf228e, d66f0f9, 75aa39e, 0cdd213, 660beb3, 12ab79f, 13aa27d, e8b2b43.
No change under `src/`. No load run, no seed; only engine_test_<run id>_* databases of the test fixture were created on the server.

### Important

- **I1 fixed (d66f0f9).** New tool verb `budget seed`: it reads the profile with the seed's own arguments and plans
  `instances * 7000 + extra large states * 16000` (`$BytesPerLargeStateEstimate`, an estimate, not measured; replace after a
  `LargeShare=1` seed is measured). `load.ps1 seed <profile> [variant] [--Load:...]`: the gate and the seed get the same arguments;
  `--Load:Name` is refused; a variant gets its own template (`seed full large ...` -> `engine_load_seed_full_large`). One helper
  (`ConvertTo-ToolArguments`) for seed, host and run: no empty argument. The dispatch is a function and the script can be dot-sourced;
  `LoadScriptTests` runs the verbs in PowerShell with the server and the tool replaced. Failed before the fix: 6 of 8 (the gate did not
  see the override, the variant, the empty argument, `--Load:Name`).
- **I2 fixed (75aa39e).** Every read after the window goes through `ReadAtEndAsync` (HttpRequestException, NpgsqlException,
  OperationCanceledException incl. HttpClient's timeout -> a problem); the observer catches timeouts too; `CollectTimeout` = settle +
  2 x command timeout + 2 x node timeout (~633 s). Test `RunEndTests` (a stub node that answers 503 after the reset): failed before with
  the unhandled HttpRequestException, now an invalid result file.
- **I3 fixed (0cdd213).** `/load/metrics` carries `NodeInfo` (database name, roles, handler mode/delay/tenants, trace ratio; kept in
  the result). `NodeCheck` refuses before the first request: a node on another database, a worker whose handler is not the one the
  scenario's host arguments make (Noop for every other scenario), sampled traces outside `telemetry`. Validity: commands applied and no
  row written -> invalid. Tests `NodeCheckTests` and a case in `ResultTests`: both failed before. Consequence: nodes started from a
  build before 0cdd213 report no `NodeInfo` and are refused; restart them after the next `load.ps1` build.
- **I4 fixed (9cf228e).** Stage, owner, group and large state are chosen on the tenant's own count (stage alternates, pairs go owner
  by owner, large = Hit(round + owner)). Per tenant and stage the large share is exact for `ci` and `full`
  (`Every_tenant_has_both_stages_and_the_large_share_at_each_stage`, plus owner test; both failed before; the "Every_tenant" route test
  now asserts all tenants). `DatasetInfo.PopulationLayout` (default 1 for old files) makes `run` refuse a dataset of the old layout, so
  the stale 2 M `engine_load_seed_full` is detected; README says it must be seeded again. Not reseeded.

### Minor

1. Partly fixed (660beb3): WAL and checkpoints labelled server-wide in the report. The rule on other databases' activity: documented
   (Known limits).
2. Fixed (75aa39e): the database is read before the nodes at both edges.
3. Fixed (660beb3): Validity requires fsync, synchronous_commit, full_page_writes = on in every result.
4. Documented (12ab79f header, e8b2b43 Known limits): psql is the operator's own SQL; seed and clone checkpoints.
5. Fixed (660beb3): `RunCommand` uses `Uri.Host` and refuses user info; `Addresses.HostOf` drops user info.
6. (a) fixed (12ab79f): script refusals of `run` exit 2 (test). (b) fixed (660beb3): a ramp cancelled between steps exits 2.
   (c) partly (660beb3): ObjectDisposedException is no longer "refused", a seed that fails its check exits 1; other library
   InvalidOperationExceptions and the outbox stall still exit 2: documented.
7. Fixed (660beb3): `InstanceRef` is a class, slots use Volatile.
8. Fixed (660beb3): channels in Wait mode; a refused write forgets the task (`HandedSet.Forget`), test.
9. Fixed (660beb3): `--Load:RunId` must match a folder-name pattern, test.
10. Fixed (660beb3): `\z` in DatabaseGuard and load.ps1, test.
11. Documented (Known limits): not small; not measured.
12. Fixed (12ab79f, and d66f0f9 for the `Join-ToolArguments` idiom and the commit read): Invoke-Token through Invoke-Tool,
    `$StatusOnlySettings` + `$ServerSettings`, `$MaintenanceDatabase`, `EngineClient.PageSize`, `ToolJson.Web/Files`, MiB/GiB helpers,
    the guard pattern built from its constants, every `Load:` key on `LoadProfile.Section`.
13. Fixed: WorkloadTests every-tenant (9cf228e), PopulationTests renamed `..._over_the_dataset` plus per-tenant test (9cf228e),
    RowsPerStepTests renamed to the main process (13aa27d), LoadEnvironmentTests name-check order incl. Invoke-Psql and the dead docker
    test removed (12ab79f), seed/host/run forwarding (LoadScriptTests, d66f0f9), scenario "nothing else" compares every member
    (13aa27d), LoadHandlerTests `Ignore` (13aa27d).
14. Fixed: LoadTokens message (12ab79f), MiniRunTests comment (75aa39e), DiskBudgetTests comment (13aa27d).
15. Documented (e8b2b43): README deploy row.

Also found: a seeded owner's review instances share one route (route period 5 divides the user count); documented in Known limits,
not fixed (it changes the dataset again and the feed mixes owners).

5fee10f (test): the in-process load runs (LoadBench: MiniRunTests, RunEndTests, NodeCheckTests) connect without the test server's
`synchronous_commit=off` option, which the new K108 rule rightly made invalid.

### Verification

- `dotnet build BpmnEngine.slnx -c Debug`: 0 warnings, 0 errors (Release not built: the owner's node runs from bin/Release).
- Core: 972 passed.
- Integration (`-maxThreads 3`, local PostgreSQL, ENGINE_TEST_POSTGRES as given): **1152 passed**, 0 failed, 446 s; no test over 120 s.
  No engine_test_* database left.
- A first full run (before 5fee10f) failed MiniRunTests on the K108 rule and then stopped making progress (0 % CPU, no child process,
  no query on the server) after about 25 minutes; it was my own run, so I stopped it and dropped its 732 engine_test_e7fea4b5_* databases.
  The rerun did not hang and reported no long-running test; the cause of that hang is not known.
- Not verified: no load run, no seed, no `load.ps1` verb against the server (the script tests replace the server and the tool); the
  disk estimate for large states (16000 bytes) is not measured.

---

## Re-review (2026-12-04) — 11cf88a..5fee10f

Reviewer: Fable 5.2. Read-only: no build, no test run, no database command, no load run. I read the diff of the nine commits
(55 files, nothing under `src/`), the whole of `env/load.ps1`, and each new test against its fix.

### Important findings of the first review

| | Status | What I checked |
|---|---|---|
| **I1** | **fixed** | `load.ps1:393-436`: the gate gets `budget seed` with the seed's own arguments (`:416-423`), so size and large share are planned (`BudgetCommand.cs` `SeedBytes`, `DiskBudget.SeedBytes`); `--Load:Name` is refused in every form the configuration reader takes (`:407`, case-insensitive); a variant has its own template, and its name passes `Assert-LoadName` before anything reaches the server (`:410-411`). `LoadScriptTests.cs:12-49`: fails without the fix (the gate's first two arguments would be `budget check`, and the database would not be `..._ci_large`). The 16 000 bytes per large state is an estimate, as the fixer says. |
| **I2** | **fixed** | `RunOrchestrator.cs:303-318, 356-372`: every read after the window goes through `ReadAtEndAsync`; a failure is a problem and the result is still written. The observer catches the HTTP timeout (`:463`). `CollectTimeout` is 633 s (`:77`), above one command timeout. `RunEndTests.cs:22-38`: fails without the fix (the unguarded second node read threw). The timeout path itself has no test (it needs 15 s); the code path is the same catch. |
| **I3** | **fixed** | `NodeInfo` on `/load/metrics` (`LoadHost.cs:82-83`): database name only, no connection string. `NodeCheck.cs:15-51` refuses before the first request and before the dataset is marked used (`RunOrchestrator.cs:116-129`). Second line in `Validity.cs:43-47`. `NodeCheckTests.cs:73-95` and `ResultTests.cs:72`: fail without the fix. |
| **I4** | **fixed** | `Population.cs:83-99`: recomputed for `full` and `ci`: every tenant has 50 % at each stage and exactly 10 % large at each stage. `PopulationTests.cs:43-66` fails on the old layout (a tenant had one stage). `DatasetInfo.PopulationLayout` defaults to 1 for old files, so the stale 2 M template and its clones are refused (`DatasetInfo.cs:66-70`, `SeederTests.cs:114-117`). Not seeded again (owner decision, README says so). The owner-to-route tie that the fixer documents existed before and is small. |

### New findings

**N1 (Important, small). The K108 rule makes `MiniRunTests` fail when the test server itself is not durable — the fixture's own container mode.**
`Results/Validity.cs:62-65` with `tests/Engine.Integration.Tests/Infrastructure/PostgresFixture.cs:39-41, 78-80` and `Load/MiniRunTests.cs:93-94`.
- The rule is right for a real run. But the Integration fixture, when `ENGINE_TEST_POSTGRES` is not set, starts its container with
  `-c fsync=off -c synchronous_commit=off -c full_page_writes=off`. These are server settings, so `pg_settings` reports `off` to the
  run's connection, the mini run gets three problems and no verdicts, and `Assert.True(ExitCode is 0 or 1)` / `Assert.Empty(result.Problems)` fail.
- 5fee10f removes only the connection's `Options` (`LoadBench.cs:101-102`). That covers the owner's `ENGINE_TEST_POSTGRES` string and
  nothing else: `fsync` and `full_page_writes` cannot be set per connection.
- Not run (read-only); it follows from the code. On the owner's server (durable, T9) the suite is green, as the fixer reports.
- Fix: keep the rule, and let only the in-process bench say that its server is a throw-away one — for example a named server kind
  beside `Validity.PreparedServer` that `LoadBench.Inputs` passes instead of `"native"` (`LoadBench.cs:83`) and that the K108 rule
  skips; the report then shows it. Keep the `ResultTests` case for the rule.

**N2 (Minor, safety, latent). The script harness says it never touches a server, but it only replaces what `seed`, `host` and `run` use.**
`tests/Engine.Integration.Tests/Load/LoadScript.cs:40-58`.
- `Remove-LoadDatabase` (`load.ps1:223-226`) and the direct `& $CreateDb` / `& $Psql` calls (`:337, 377, 479`) are not replaced. A later
  test such as `RunVerbAsync("dropdb", "engine_load_run_ci1")` would drop a real database on the owner's server from inside the normal
  Integration suite. No test does this today.
- `LoadEnvironmentTests.cs:129-132` runs the real script: `run baseline postgres` and `run outage engine_load_run_ci1`. Both are
  refused before the server is asked (`load.ps1:456, 458`); that depends on the order of two lines.
- Fix: after the dot-source set `$Psql`, `$CreateDb`, `$DropDb` and `$PgIsReady` to a path that does not exist, and let `RunVerbAsync`
  take only verbs from a list. Use a database name that cannot exist in the real-script test.

**N3 (Minor). The end of a window can now hold the tool for up to 633 s, and Ctrl+C does not shorten it.**
`RunOrchestrator.cs:77, 288`; `Program.cs:31-35`. The reads use the end's own token (by design), and the key handler always sets
`e.Cancel = true`. With 60 s this was bearable; with 633 s per step an operator on a stuck server can only kill the process and lose
the result. Fix: a second Ctrl+C cancels the collect token (the result is then written with the problems it has).

**N4 (Minor). The K108 rule sees the tool's own session, not the nodes'.** `Validity.cs:62-65`, `EnvironmentProbe.cs:29`. A node started
with `--Engine:ConnectionString=...;Options=-c synchronous_commit=off` is not seen (5fee10f shows this exact shape in the tests). A
database-level or role-level setting is seen, which is better than the script's check. Fix when convenient: let `NodeInfo` report
what `SHOW synchronous_commit` says on the node's own pool, and check it in `NodeCheck`.

**N5 (Minor). `. load.ps1 <verb>` does nothing and ends with 0.** `load.ps1:527`. The dot-source guard is right for the tests; an operator
who dot-sources by habit gets no run and no message, and the script's strict mode and settings stay in the session. Fix: write one
line ("dot-sourced: nothing was run") before the `return`.

**N6 (Minor, left over from I2).** `RunOrchestrator.cs:453-458`: an HTTP timeout of the last node read, when the driver has already
finished, is caught as "the window ended" with no problem; the counters are then read after the drain while the window length is the
earlier one. The rate is slightly high in that case. Give this read to `ReadAtEndAsync` too, or set `state.Problem`.

### Checked and in order

- **Owner's server.** `budget seed` opens no connection. Variant templates keep the `engine_load_seed_` prefix, so `dropdb` still needs
  `-Force`, `run` still refuses them, and the name is checked first. No new SQL in the script; no `ALTER SYSTEM`, no service command.
  The tests of this round create only `engine_test_*` databases through the fixture; the script tests replace the server and the tool
  for the verbs they run. 5fee10f changes a connection string in a test, not a server setting.
- **Secrets.** `NodeInfo` holds the database name, roles, handler and trace ratio; the signing key is now set only for verbs that need
  it (`load.ps1:249-252`), no longer for `budget` and `dataset`. `Invoke-Token` goes through `Invoke-Tool` and prints only the token.
- **Minors, spot-checked:** 2 (read order, `:430-431`), 5 (`RunCommand.cs:59-62`, `Addresses.cs:17`), 7 (`InstanceRef` is a class,
  `Volatile`), 8 (`Wait` mode and `HandedSet.Forget`), 9 (`RequireRunId`, `\z`), 10 (`\z` in both patterns), 6a/6b (exit 2), 12
  (`$MaintenanceDatabase`, `ToolJson`, `EngineClient.PageSize`): as the fix round says. Not re-read: 1, 11, 13–15 beyond the diff.

**Verdict: Not ready — one small fix (N1).** I1–I4 are fixed and their tests would fail without the fixes. N1 is a test-only change of a
few lines. If the owner rules that the Integration suite is supported only with `ENGINE_TEST_POSTGRES` on a durable server (T9), N1 is
Minor and the branch is ready to merge as it is. N2–N6 do not block.

### N1/N6 (2026-12-04)

- **N1 fixed (7350ed2).** `Validity.ThrowAwayServer` ("throw-away-test-server"): `LoadBench.Inputs` passes it, the K108 rule
  skips it, the report's server row says "durability (K108) not checked: a test server". `RunCommand` refuses it from the command line
  (`AddressesTests.A_run_from_the_command_line_cannot_say_its_server_is_a_throw_away_one`). `ResultTests.A_run_with_a_problem_is_invalid_for_each_rule`:
  all three settings off -> no problem with the throw-away kind, three problems with `native`.
- **N6 fixed (same commit).** The last node read of the observer catches a read failure (not the run's cancellation) and records
  "A node's metrics could not be read at the end of the window"; no test (the path needs the 15 s client timeout).
- Verified: Debug build 0 warnings; ResultTests, AddressesTests, MiniRunTests, RunEndTests, NodeCheckTests on the local server: 45 passed,
  0 failed; no engine_test_* database left. Not run on a non-durable container server (no Docker).
