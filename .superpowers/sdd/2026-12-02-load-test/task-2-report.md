# Plan 5, Task 2 — open-loop driver, workload, scenario catalog, result file: report

Implementer: Sonnet 5.5 / high. Date: 2026-12-02. Branch `claude/bpmn-project-review-4debd3`, base `263ce1e`.
**Commit:** `82f97a12209b88122f479b9577a67892f6b29215`, `test(load): open-loop driver, the command mix, scenarios and the result file`. Not committed: this report, the `.superpowers/` ledgers, `artifacts/`.

Label of every number below: **indicative, one laptop** (Intel Core Ultra 9 275HX, 24 logical cores, 63 GB; PostgreSQL 18.7 in Docker on `127.0.0.1:55432`; api node, worker node, generator and the repo tools on the same machine; Release build for the real runs).

---

## 1. What was built

| Group | Files (all under `tests/Engine.LoadTests/` unless said) | What |
|---|---|---|
| Driver | `Driving/{LatencyHistogram,ActionStats,OpenLoopDriver}.cs` | Bucket histogram (1.02 growth, 10 µs to 60 s, lock-free); the plan records; `Schedule`; the open-loop driver on one pacing thread (`Stopwatch`, `Thread.Yield`), latency from the due time, drop at `MaxInFlight`, warm-up not recorded, timeline, drain, self-check |
| Client | `Client/{EngineClient,TokenBook,HostMetricsClient}.cs` | One `SocketsHttpHandler`; URLs from the API's constants (five sub-route segments typed once, J9); outcome mapping; tokens minted once per user, plus an admin and a service token per tenant; the two loopback metrics routes |
| Workload | `Workloads/{Workload,TaskFeed,Actions}.cs` | `RatesFor` (the only mix arithmetic), `RouteFor` (calls `RouteSequence.For`, J2), `PlansFor`; the feed (one cursor per user and per (tenant, group), a task goes to one user once, bounded queues); the eight actions |
| Host | `Hosting/{HostMetrics,InstrumentNames}.cs`, `LoadHost.cs`, `LoadServiceHandler.cs`, `SettingKeys.cs` | A `MeterListener` on `EngineHostBuilder.Meters`; `GET /load/metrics`, `POST /load/metrics/reset` (loopback host only); handler mode `ignore` (J7) and the lane delay per tenant (J8) as a meter of its own; `Load:TraceSampleRatio` parent-based sampler |
| Database | `Database/{StatSql,DatabaseStats,StatQuery,QueryText}.cs` | The statistics SQL (constant text, `$n` parameters), snapshots, `Diff`; partitions summed under their table (J4); Npgsql's reset statements apart from the engine's (J10); one shared query helper for `DatasetReader` and `DatabaseStats` |
| Results | `Results/{RunResult,Validity,Verdicts,HostNumbers,MarkdownReport,EnvironmentProbe,RunRules}.cs` | Result file (schema 1), validity rules, six spec verdicts, the report (label first, optional comparison with `MinEffect`), environment (no host name, user, address or connection string) |
| Scenarios and verbs | `Profiles/ScenarioCatalog.cs`, `Running/RunOrchestrator.cs`, `Commands/{RunCommand,CheckCommand}.cs`, `Program.cs` | 11 scenarios with the `Mix check` column (J7); `run <scenario>` (guard, dataset check, node check, self-check, tokens, warm-up, window, snapshots, validity, verdicts, files, exit 0/1/2); `check --Load:Result=<file>` |
| Environment | `env/load.ps1`, `docs/performance/README.md` | `run <scenario> <database>`, `outage pause\|stop <seconds>`, worker port 5081, `Join-ToolArguments` (see 7.14); the README |
| Tests | `tests/Engine.Integration.Tests/Load/*` | 44 new tests, see 3 |

`src/` is untouched. No package added. No schema, index, migration or tuning change.

## 2. How the rulings were applied

| Ruling | Applied |
|---|---|
| T1, T6, T7 | No NBomber; hand-written parameterized read-only SQL in `StatSql.cs`; the shared server and the owner's containers untouched (only `bpmn-load-pg` was used; the outage verbs name `$ContainerName` only, and a test pins that); results in git-ignored `artifacts/load/`; every report is labelled |
| J2 | `Workload.RouteFor(k, profile)` is `RouteSequence.For`; the run's MiniRun seeds through the same `Seeder`, so a wrong seeded route breaks the mix there |
| J3 | `Validity`: no `pg_stat_statements` on a `docker` server is invalid; on `native` it is not measured |
| J4 | `StatSql.Tables` sums the table and its partitions; `MiniRunTests` asserts `instance_summary` inserts equal the instances the run ended (±20 %: the node window and the generator window differ by a moment). Mutation: summing only the parent made that test fail |
| J6 | The timeline's backlog is `live rows at the first sample + inserts - deletes` of `outbox` from `pg_stat_user_tables` |
| J7 | `LoadHandlerMode.Ignore`; the catalog's `Mix check` column (no for contention, slow-handler, fairness, outage, deploy); `Validity` reads it; a test pins the list |
| J8 | `complete-assigned` sends `dueMs` (the time of the call); the handler records `now - dueMs` per tenant in a meter of its own (`load.handler.lag`), which the node serves with the other meters. Seen in the real run (per-tenant p50 and p99 in the report) |
| J9 | `EngineClient.Routes` lists method and template of every route it uses; `EngineClientRouteTests` starts the host and finds each in the `EndpointDataSource` |
| J10 | `StatSql.ResetStatementTexts`; the report shows engine statements and reset statements per command apart. Real run: 7.9 engine statements and 20.7 reset statements per command |
| J14 | The send lag is kept per action and, as the rule, **one p99 over every call of the window** (`GeneratorSendLagP99`); invalid above the limit (1 ms) |
| J15 | The tool's SQL is only in `StatSql.cs` (statistics and the dataset counts) |
| J16 | `EnvironmentInfo` has `data_checksums`, `io_method`, `wal_compression`, `default_toast_compression` and the D3 settings, as the server reports them; WAL write and sync time from `pg_stat_io` (object `wal`), checkpoints from `pg_stat_checkpointer` |
| J17 | `HostMetrics` keeps Npgsql measurements of pool `engine` only (a test proves the other pool, which is named by its connection string, never gets in); the series count is bounded |
| J20 | `RunRules` has `MixTolerance`, `PopulationDrift`, `MinEffect`, `StatementCount`, `RateFloor`; no other number is typed. `AaDisagreement`, `AcceptRuns`, `ToleranceSpreadFactor` belong to Tasks 3 and 5 and are not added (unused constants) |
| J21 | Not this task (Task 5) |

## 3. RED evidence and tests

Honest statement: the tests and the code were written in the same sitting (the histogram, driver and workload tests were written before their code, the result and mini-run tests after). I did not keep a compile-RED run of every class; the evidence that the tests can fail is by **mutation**, each against a green suite, each restored afterwards:

| Mutation | Test that failed |
|---|---|
| Latency measured from the send time, not the due time | `DriverTests.A_generator_that_cannot_send_on_time_shows_its_delay_in_the_latency` (my first version of this test did **not** catch it: with the open-loop design the sends are never queued, so I replaced it by an action that blocks the pacing thread) |
| Mix check removed from `Validity` | `ResultTests.A_mix_outside_the_tolerance_is_invalid` |
| A missing measurement passes (`value is not {} or ...`) | `ResultTests.A_missing_measurement_is_not_a_pass` |
| Trace sampler not configured | `LoadHostTests.A_trace_sample_ratio_of_zero_records_no_root_activity_where_the_host_default_records_it` |
| Partitions not summed (J4) | `MiniRunTests.A_small_run_counts_the_ended_instances_in_the_partitioned_summary` |
| Engine meter listener without the meter scope | `LoadHostTests.A_nodes_metrics_hold_its_own_commands_and_not_those_of_another_node_in_the_process` (found by a failure in the full suite, see 7.12) |

New tests (44): `HistogramTests` 5, `DriverTests` 10, `WorkloadTests` 8, `ResultTests` 11, `EngineClientRouteTests` 1, `MiniRunTests` 4 (one run of about 25 s shared by the four), `LoadHostTests` +2, `LoadEnvironmentTests` +3 or 4 (docker verbs name the load container, outage bounded and put back in `finally`, run refused on a template and the two node ports are settings, split arguments are joined).
Plan names kept: `Percentile_is_within_one_bucket_above_the_true_value`, `Empty_histogram_has_zero_percentiles`, `Add_merges_counts`, `Values_outside_the_range_land_in_the_end_buckets`, `Schedule_is_exact`, `Latency_counts_from_the_due_time`, `A_saturated_driver_makes_the_run_invalid`, `Warm_up_calls_are_sent_but_not_recorded`, `Rates_at_the_spec_rate_are_the_spec_mix`, `Routes_hit_their_shares_exactly`, `Catalog_scenarios_validate`, `A_mix_outside_the_tolerance_is_invalid`, `A_missing_measurement_is_not_a_pass`, `Result_round_trips_through_its_json`, `Report_starts_with_the_label`, `A_small_run_is_valid_and_has_the_mix`, `A_run_writes_no_secret` (checks the key, the password, the connection string, any JWT-shaped text, `Password`, `Username=` in result, report and console).

## 4. Verification

| What | Command / mode | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj` | **972 / 972** |
| Integration, whole | `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3`, `ENGINE_TEST_POSTGRES` = the dedicated container (55432), `synchronous_commit=off` as asked | **1095 / 1095** (baseline 1051), 65 s |
| `Load` namespace alone | `-namespace Engine.Integration.Tests.Load` | 140 / 140 |
| `dotnet test BpmnEngine.slnx --list-tests` | | lists Core and Integration only (0 lines name `Engine.LoadTests`) |
| Leftover databases | `pg_database` | no `engine_test_*`; `engine_load_seed_ci` (template, kept); no run database |
| Processes | | both nodes stopped by PID; nothing of mine runs |

The first full-suite run had 4 failures in `MiniRunTests`: the mini run shares the test process with the other tests, whose nodes emit the same meter names, so the measured mix was wrong. Fixed in the tool (`HostMetrics` keeps only meters scoped to its own node's `IMeterFactory`) and pinned by a test; see 7.12.

## 5. Step 5: the run on the 1 % clone (report of the plan's default run)

`load.ps1 clone engine_load_seed_ci engine_load_run_ci1`, `load.ps1 host api ...`, `load.ps1 host worker ...`, then
`load.ps1 run baseline engine_load_run_ci1` (profile `ci`: 400 commands/s, 15 s warm-up, 60 s window). Exit code **1** (valid; two verdicts failed). Result and report: `artifacts/load/20261202-191409-baseline/` (git-ignored).

| verdict | value | limit | |
|---|---|---|---|
| command-p99-client | 154.27 ms | 50 ms | FAIL |
| command-p99-engine | 114.63 ms | 50 ms | FAIL |
| timer-drift-p99 | 1.55 s | 2 s | pass |
| rows-per-command (mean) | 3.65 | 4 | pass |
| rate | 402.86/s | 396/s | pass |
| failures | 0 | 0 | pass |

Measured mix 25.0 / 50.0 / 20.0 / 5.0 % (spec 25 / 50 / 20 / 5). Generator self-check p99 0.21 ms, send lag p99 (all calls) below the 1 ms limit. 24,149 commands applied in 60 s. The top statement by total time is the history `COPY` (6.8 ms mean, 215 calls); 7.9 engine statements and 20.7 Npgsql reset statements per command. **These are not a baseline** (Task 3): the clone starts cold (`createdb` copied the files), and the three runs I made on this machine differ a lot (see 6 and 8).

Other runs made (all indicative, artifacts only):
- `190516`, 1000/s, window 180 s: p99 about 12 to 20 ms for every command action, 0 failures, 180,013 commands in 180 s, **invalid only by population drift** (20,000 to 17,750 = 11 %: the cancels are 1.25 % of the commands and nothing replaces them, so a window above 150 s on the 20,000 dataset breaks the 10 % rule; at 2 M instances the drift is 0.1 %). Its per-command numbers equal those of the valid run below.
- `191031`, 1000/s, window 120 s: valid, exit 1, p99 client 3.7 s because of **one stall of about 5 s at t = 100 s of the window** (commands applied per 5 s fell from 5,000 to 2,400, 36 sessions waiting, job delay p99 5.2 s). No checkpoint was running (`pg_stat_checkpointer` diff 0, the server log has none then). Cause not found; WAL fsync on Docker's virtual disk is the suspect. For Task 3.

## 6. G2: the measured run growth (the owner's question)

**Measurement.** 1 % dataset (20,000 instances), run database `engine_load_run_ci1` cloned from the template, api node and worker node (Release), one generator, **1,000 commands/s** (profile `ci` with `--Load:CommandsPerSecond=1000`, the mix of the spec: 25 / 50 / 20 / 5), window 120 s after a 20 s warm-up, `fsync`, `synchronous_commit`, `full_page_writes` on, `data_checksums` on. Exact command:

```
pwsh tests/Engine.LoadTests/env/load.ps1 run baseline engine_load_run_ci1 --Load:CommandsPerSecond=1000 --Load:WarmUp=00:00:20 --Load:Duration=00:02:00 "--Load:Topology=1 api node, 1 worker node, generator, PostgreSQL in Docker, one laptop"
```

Result `artifacts/load/20261202-191031-baseline/result.json`: 119,968 commands applied in the window (1,000.6/s). Sizes are `pg_total_relation_size` of each table with its partitions (tables and indexes), before the window and after it; autovacuum had not caught up (dead tuples are in the numbers).

| Table | rows written per command (ins / upd / del) | growth in the window | bytes per command | of which indexes |
|---|---|---|---|---|
| `history_event` | 5.37 / 0 / 0 | 195.4 MB | **1,629** | 393 |
| `process_instance` (instance state) | 0.25 / 0.49 / 0.26 (89 % HOT) | 55.3 MB | 461 | 9 |
| `outbox` | 1.00 / 0 / 1.01 | 47.4 MB | 395 | 3 |
| `user_task` | 0.50 / 0.25 / 0.51 | 6.1 MB | 50 | 42 |
| `instance_summary` | 0.26 / 0 / 0 | 5.0 MB | 41 | 17 |
| `job` (service jobs and timers) | 0.45 / 0.20 / 0.47 | 3.1 MB | 26 | 21 |
| `idempotency_key`, `incident` | 0 | 0 | 0 | 0 |
| **Sum** | 3.65 rows per command (the six command tables) | 312 MB | **2,603** | |

The database as a whole grew from 143.9 MB to 469.4 MB (+325.5 MB) over the run, warm-up included (about 140,000 commands, so 2,300 to 2,700 bytes per command, the same). The 180 s run gave 2,318 bytes per command by the same table method.

- **History:** 5.37 rows per command at **303 bytes a row** (index included). Task 1 assumed 4 rows at 513 bytes = 2,052 bytes; measured 1,629 (20 % lower: more rows, much smaller rows). The 513 bytes was the seeded starts' rows, which carry the first, larger events.
- **WAL:** **6,246 bytes per applied command** (`pg_stat_wal`, 749 MB over the window; 2,645,571 records, 3,710 full-page images = 29 MB of it, the first touch of pages after the template's checkpoint). At 4,000 commands/s for 30 minutes (7.2 M commands) that is **45 GB written**, which the plan's estimate (about 43 GB) had right; what stays on disk is bounded by `max_wal_size` (16 GiB). Server-wide WAL position difference over the whole run, warm-up included: 915 MB.
- **Statements:** 7.9 engine statements and 20.7 Npgsql reset statements per command.

**Projection to a 30-minute run at the full profile rate (4,000/s, 7.2 M commands), same mix:**

| Basis | Growth |
|---|---|
| Everything measured, no reclaim at all (2,603 B x 7.2 M) | 18.7 GB = **17.5 GiB** |
| Only what must stay (history + summary, 1,670 B x 7.2 M) | 12.0 GB = 11.2 GiB |
| The churned tables (state, outbox, tasks, jobs: 932 B per command) | 6.7 GB = 6.2 GiB if nothing is reclaimed; autovacuum reuses their space, so they should plateau |

**Conclusion: `RunGrowthGb = 17` is not too low; it is at the top of the plausible range.** It equals the no-reclaim worst case (17.5 GiB, 3 % above it) and is 20 to 50 % above the expected 12 to 15 GiB. I did not change it. What 1 % cannot show: the churned tables and their autovacuum thresholds scale with the dataset (a 2 M row table lets 400,000 dead rows pile up before 20 % triggers), so the plateau at 2 M is higher than at 20,000. Task 3's 30-minute run on the real dataset gives the number; until then 17 is a safe gate value (it only makes the disk check stricter).

## 7. Deviations from the plan text (with reasons)

1. **Namespace `Engine.LoadTests.Workloads`** (plan: `Workload`): a namespace with the name of its class hides the class in sibling namespaces (as `Populations` in Task 1).
2. **`OpenLoopDriver` is a static class** (analyzer CA1822: no instance state). Also: `RunWithLagAsync` returns the actions and the send lag p99 of the whole generator; `SelfCheckAsync` has an optional duration (tests); `DriverSettings` has an optional `DrainTimeout`; the window is half-open (a window of D seconds at r/s has exactly r x D calls); calls start on the pacing thread itself (a thread-pool queue put the system's load into the generator's lag), which runs at `Highest` priority.
3. **`ActionOutcome.Skipped`** (a poll whose queue is full sends nothing and is neither work nor a failure; `Starved` would make every run invalid) and **`ActionClass.Composite`**: `complete-group` is a claim and a completion, two requests, so its latency is reported and is **not** judged against the p99 of one command; the engine-side verdict covers `CompleteUserTask`. `ActionStats` has extra members `Skipped`, `SendLagP50/P99/Max`, `FirstFault`.
4. **`TaskFeed`** keeps the plan's constructor; `FeedItem` has a `Source`; `TryTakeAny`, `NoteEnded`, `TryPickInstance`, `CapacityFor`. When no ended instance exists yet, a read of an "ended" instance reads a recent one (the alternative, starving, would invalidate every `reads` run at its start).
5. **`EngineClient`** takes the `TokenBook` and its methods take a user or a tenant, not tokens; `TokenBook` and `HostMetricsClient` are new files.
6. **`LoadProfile`** has three new members, in both profile files: `ParallelStartsOnly`, `HotTenant`, `HotTenantShare`, and `With(...)` (a validated copy) so that scenarios never change the profile they are given.
7. **`Workload.RouteFor(long, LoadProfile)`** (plan: with `WorkloadRates`): it must call `RouteSequence.For`, which needs the profile; the route shares of `RatesFor` come from `RouteSequence.SharesOf`, so the arithmetic is in one place.
8. **`rows-per-command`** is the mean over the six tables (J5). The per-step limit test (`RowsPerStepTests`, J5) is **not written**: J5's ruling says "Gate verdict 3 becomes that test is green", which is Task 5's gate.
9. **`deploy` scenario:** in the catalog, and **has no runner**: `run deploy` is refused ("in the catalog and has no runner"). It needs a deployment client, not the open-loop plans; I would build it with Task 3 (open question 3). `large-state` cannot check that the dataset was seeded with `LargeShare = 1` (the dataset file does not keep it).
10. **Result extras** (`RunResult` init members): `Window`, `RateFactor`, `ClientFailures`, `Timeline`, `GeneratorSendLagP99`, `SendLagLimit`. The ramp writes one `result-step-N.json` per step; the first step uses the full warm-up, later ones a quarter.
11. **`Verdict.AtMost` / `AtLeast`** factories (so that a null value cannot be built as a pass by accident).
12. **`HostMetrics`** takes the node's `IMeterFactory` and keeps only meters scoped to it (plus static meters). In a real run (one process per node) this changes nothing; in a test process that hosts several nodes it is the only way to keep their commands apart.
13. **`RunInputs.SendLagLimit`** (default: the self-check limit, 1 ms) and `DatasetName`: only `MiniRunTests` sets them (100 ms; the nodes, the generator and the test share one Debug process there). The limit used is stored in the result, so `check` applies the same one.
14. **`load.ps1`:** PowerShell cuts an argument that starts with `--` at its first colon (`--Load:Duration=00:03:00` arrives as `--Load` and `Duration=00:03:00`), so my first real run silently used the profile's defaults. `Join-ToolArguments` puts them back together for `host` and `run`; I checked it with a real run and by a direct call. The worker node has its own port (5081); `run` passes `--Load:ApiUrls` and `--Load:HostUrls` (a later argument replaces them).
15. **Shared helpers** (DRY): `StatQuery` (one query helper for `DatasetReader` and `DatabaseStats`), `QueryText.OneLine`, `HostNumbers` (the one reader of the nodes' meters), `InstrumentNames`. `DatasetReader` was changed to use `StatQuery` (a Task 1 file; no behaviour change).
16. **`check`** takes `--Load:Result=<file>` (the verbs use `--Section:Key=Value` settings).

## 8. Findings worth the owner's attention (not done here)

- **Pre-existing statements cost:** 20.7 reset statements per command against 7.9 of the engine's own (J10); Task 4's `No Reset On Close` candidate is now backed by a number.
- **A 5 s stall** with no checkpoint (run `191031`, section 5). The p99 verdicts of that run are the stall's, not a steady state.
- **Cold clones are slower** (`154 ms` p99 on the first minute of the default run against 12 to 20 ms in the third minute of a 1000/s run): a baseline must say whether it follows a warm-up of the cache. For Task 3.
- **The population is not stationary by 1.25 %/min of the starts** (cancels have no replacement start). Harmless at 2 M; it limits a 20,000-instance window to 150 s. Say so in the gate (Task 5), or give the cancel share back to the starts.
- The generator held 1,000/s in Release with a send lag p99 of 0.69 ms (all calls) on a busy laptop; per action, the low-rate plans reached 1 to 2 ms p99 (the reason the rule is one p99 over all calls, J14). A 1 ms limit is tight on this machine; 0.69 ms passed.

## 9. State left behind

- Container `bpmn-load-pg` healthy on `127.0.0.1:55432`; template `engine_load_seed_ci` (frozen, 144 MB) kept; **no run database, no node running**; the 1 % clone and the hosts were dropped and stopped by name and by PID.
- `artifacts/load/` (git-ignored): `.env`, `datasets/engine_load_seed_ci.json`, four run directories (`190050` invalid by the PowerShell argument bug, `190516`, `191031`, `191409`).
- The full 2 M seed was **not** started (gate G2).

## 10. Open questions

1. Is `ActionClass.Composite` for `complete-group` (reported, not judged against one command's p99) acceptable? The alternative is a separate claim action with a standing stock of claimed tasks.
2. `RowsPerStepTests` (J5): Task 5's gate, as I read the ruling; or now?
3. `deploy` runner: Task 3?
4. Keep the send lag limit at 1 ms (J14) on a laptop, or make it a `RunRules` value of 2 ms for `indicative` runs?
5. Should the 60 s `ci` run start after a cache warm-up of the clone (a throw-away read pass), or is the 15 s warm-up enough? (Section 5: 154 ms p99 on a cold clone.)

## Fix round (review task-2-review.md) — counts by the controller, 2026-12-03

Code by the implementer (see the hand-back for each finding); the run and the commit by the controller after the permission system refused the implementer's run on 5432 (owner approved the controller's run; rulings T9, T10).

- `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
- Core: 972/972.
- Integration, whole suite on the local PostgreSQL 18.3 (127.0.0.1:5432, pgpass, `-maxThreads 3`): 1115/1116 at first, 530 s. The one failure, `MiniRunTests.A_run_writes_no_secret`, was a test assumption: with pgpass the connection string holds no password, so `Assert.DoesNotContain(null, …)` threw. Fix: `Password` is `string?` and is checked only when present (the "Password" key-word check stays). Rerun of `MiniRunTests`: 4/4.
- `dotnet test BpmnEngine.slnx --list-tests`: no `Engine.LoadTests` entry.
- No `engine_test_*` or `engine_load_*` database left on 5432.
- Note: the suite takes ~530 s on the local server against ~65 s on the container (default local settings, Windows).
