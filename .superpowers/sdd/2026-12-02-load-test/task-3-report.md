# Plan 5, Task 3 — baseline measurement and bottleneck report

Implementer: Opus 5.5 / high. Date: 2026-12-03. Branch `claude/bpmn-project-review-4debd3`. **Stopped by the owner** before the
scenario list was finished (no new run after the stop; Tasks 4 and 5 dropped). Gate G3: this report.

**INDICATIVE — one laptop, not a production number.** Intel Core Ultra 9 275HX, 24 logical CPUs (8 P + 16 E), 63 GB RAM, one NVMe,
Windows 11 Pro 26300. PostgreSQL 18.3, the local Windows service on 127.0.0.1:5432 (data on C:), with the D3 settings applied by the
owner (pg_stat_statements, shared_buffers 4 GB, effective_cache_size 12 GB, max_wal_size 16 GB, min_wal_size 2 GB, max_connections 200,
track_io_timing and track_wal_io_timing on; fsync, synchronous_commit, full_page_writes on; data_checksums on; checkpoint_timeout 5 min,
the default). One api node and one worker node (Release, default pools 32 and 24), the generator and PostgreSQL **share the machine**.
SigNoz/Docker not running. Every number below comes from a git-ignored result file under `artifacts/load/<run id>/` (named in each row).

**Working rate: 1,500 commands/s (37.5 % of the spec's 4,000/s).** The spec rate is not sustainable on this laptop (see 3).

---

## 1. Commits

| Commit | What |
|---|---|
| `e4f7219` | Step 0: `load.ps1` and `DatabaseGuard` on the local server (psql/createdb/dropdb + pgpass; host, port, user, binaries folder named settings); docker verbs and `docker-compose.yml` removed; D3 settings checked (`$ServerSettings`) before seed/clone/host/run, never changed; 5432 ban removed (the name rule `engine_load_*` is the guard); disk gate = `engine_load_*` databases + the server's WAL + headroom to `max_wal_size` + artifacts, and the step must fit the free space of the `data_directory` drive; `outage` refused; `Validity.PreparedServer = "local-service"`; RunOrchestrator reads node counters at the schedule's window end (not after the drain) and before the slow DB snapshot (with pg_stat_statements loaded the old order failed MiniRunTests' rate/span checks) |
| `b20ceb6` | `feat(runtime): engine.jobs.abandoned (Plan 2 hand-over M5)` — UpDownCounter, +1 at `JobHandlerAbandoned`, −1 in `EndAbandonedAsync`; `TelemetryTests.An_abandoned_handler_is_counted_until_it_ends` |
| `fcb1a97` | `RowsPerStepTests` (J5); `deploy` runner (`DeployRunner`, `EngineClient.DeployAsync/StartForIdAsync`); `DatasetInfo.LargeShare` (large-state refuses a dataset with another share); `outage` without runner; MiniRun rate check allows one worker poll per window edge |
| `07f2584` | seed: wait while the outbox drains, fail only after a 5-minute stall, print the dispatch rate each minute (the 10-minute limit stopped the first 2 M seed) |
| `fcbf4c3` | fix: route per tenant (`RouteSequence.ForInstance`) — the route had followed the tenant; nodes run with `--contentRoot=<build output>` and a log file per node (the host's appsettings.json was not read; every request was logged at Information) |
| `58d9daa` | fix: full-profile runs estimate active instances (the exact `count(*)` after a 30-minute run timed out and lost both A/A results); stats data source command timeout 300 s |
| `11cf88a` | `load.ps1 seed <profile> [--Key=Value]` passes profile overrides (large-state seed). Build 0 warnings; **Core and Integration not re-run after it** (owner stopped the run) |

Not committed (by rule): this report, the `.superpowers/` ledgers, `artifacts/`.

## 2. Tests

| When | Build | Core | Integration (local 5432, `-maxThreads 3`, `ENGINE_TEST_POSTGRES` with pgpass, `synchronous_commit=off`) |
|---|---|---|---|
| e4f7219 | 0 warnings | 972/972 | 1114/1115: `MiniRunTests.A_small_run_is_valid_and_has_the_mix` failed (window span after pg_stat_statements was loaded); fixed in the same commit (order of reads) and verified by the Load classes (173/173) |
| b20ceb6 + fcb1a97 | 0 | 972/972 | 1117/1117 (416 s) after the MiniRun poll-slack fix (first run 1116/1117, the rate check) |
| 07f2584 | 0 | 972/972 | 1117/1117 (436 s) |
| fcbf4c3 | 0 | 972/972 | 1119/1119 (427 s) |
| 58d9daa | 0 | — (tool only) | 1119/1119 (375 s) |
| 11cf88a | 0 warnings | not re-run | not re-run: the run was stopped by PID on the owner's decision; its engine_test_21e1aa5c_* databases dropped |

`dotnet test BpmnEngine.slnx --list-tests` lists no `Engine\.LoadTests` entry (0 matches) at every commit. No `engine_test_*` database left.

## 3. Seed and the measured runs (exact commands)

Seed (the one used; third attempt):
```
pwsh tests/Engine.LoadTests/env/load.ps1 dropdb engine_load_seed_full -Force
pwsh tests/Engine.LoadTests/env/load.ps1 createdb engine_load_seed_full
pwsh tests/Engine.LoadTests/env/load.ps1 seed full
```
2,000,000 starts in **274.1 s = 7,298 starts/s** (parallelism 32, pool 56; container: 3.5–4.4 k/s); the history drained **984.6 s** after the last
start (one dispatcher, 437 to 4,163 outbox rows/s per minute); VACUUM (ANALYZE) + CHECKPOINT + freeze; 13:23:35 → 13:46:30 = **22.9 min**;
template **12,905 MB**; dataset file commit `fcbf4c3`, `largeShare 0.1`. Budget check: 29.0 of 80 GB; C: 245 GB free.
(First attempt: 978,378 outbox rows still waiting after the old 10-minute limit → `07f2584`. Second: correct, but seeded with the
route/tenant defect → `fcbf4c3`, reseeded.)

Every run: `measure.ps1` (scratchpad) = `load.ps1 clone engine_load_seed_full engine_load_run_<n>` → `load.ps1 host api|worker` (Release) →
`load.ps1 psql <db> CHECKPOINT` → `load.ps1 run <scenario> <db> --Load:CommandsPerSecond=<r> [...]` → nodes stopped by PID → `dropdb`.
Clone ≈ 50 s (12.6 GB, file_copy).

| Run (artifacts/load/…) | Scenario, rate, window | Valid? | Why invalid |
|---|---|---|---|
| `20261203-093456-baseline` (probe1) | baseline 4000/s, 1+3 min | no | drops, lag; **made with both setup defects** (evidence only) |
| `20261203-094037-ramp` (ramp1) | ramp base 2000 | no (steps 1–2 mix 0 % timer/job) | **setup defects** (evidence only) |
| `20261203-104753-baseline` (probe2) | baseline **4000/s**, 1+3 min | **no** | 400 k calls dropped (MaxInFlight 4096), send lag p99 10.0 ms |
| `20261203-105328-ramp` (ramp2) | ramp base 2000: 500/1000/1500/2000/2500, 2 min each | steps 1–3 yes, 4 no (lag 16 ms), 5 no (drops) | |
| `20261203-124656-baseline` (check1) | 1500/s, 30 s + 60 s | no | lag 1.98 ms (cold clone) |
| `20261203-124932-baseline` (**aa3**) | baseline **1500/s, 2+30 min** | **no** | 8,818 calls dropped in 4 stalls; lag p99 1.66 ms |
| `20261203-132249-baseline` (**aa4**) | baseline **1500/s, 2+30 min** | **no** | 39,648 calls dropped in one ~20 s stall cluster; lag p99 2.06 ms |
| `20261203-135728-keyed` | keyed 1500/s, 10 min | no | drops (one stall), lag 7.6 ms |
| `20261203-141049-contention` | contention 1500/s, 10 min | no (saturated) | drops, lag 29 ms |
| `20261203-142412-slow-handler` | slow-handler 1500/s, 10 min (nodes `Mode=Ignore`, `Delay=00:00:45`) | no | lag p99 1.18 ms only (mix check exempt) |
| fairness | started 17:4x, **interrupted** by the session stop; no result; its database dropped | — | |
| aa1, aa2 (14:10–15:15) | baseline 1500/s, 30 min | **lost** | exact `count(*)` after the window hit Npgsql's 30 s timeout → `58d9daa` |

Exact run commands (all with `--Load:Topology=1 api node + 1 worker node (Release) + generator + PostgreSQL 18.3 local Windows service, all on one laptop (24 logical CPUs, 63 GB RAM, NVMe)`):
```
load.ps1 run baseline engine_load_run_probe2 --Load:WarmUp=00:01:00 --Load:Duration=00:03:00
load.ps1 run ramp engine_load_run_ramp2 --Load:CommandsPerSecond=2000
load.ps1 run baseline engine_load_run_aa3 --Load:CommandsPerSecond=1500 --Load:Duration=00:30:00     (aa4 the same)
load.ps1 run keyed|contention engine_load_run_<n> --Load:CommandsPerSecond=1500
load.ps1 host api|worker engine_load_run_slowhandler --Load:Handler:Mode=Ignore --Load:Handler:Delay=00:00:45 ; load.ps1 run slow-handler ... --Load:CommandsPerSecond=1500
```

## 4. Baseline numbers

### 4.1 The spec rate (probe2, 4000/s, 3 min) — not met, invalid
Applied **2,518 commands/s** (453,318 in 180 s), mix 25.7/50.3/19.5/4.6. Client p50 1.5 s (queue in front of the api node), 400 k calls
dropped. Engine p50/p99: StartInstance 38.6/78.7 ms, CompleteUserTask 75.6/139.7 ms, while the api node's **database operations had p50
2.0 ms** → the commands wait for a pool connection: api pool **32 used / 32 max, 0 idle, 13 pending**. api node CPU in the window: **746 s
system + 185 s user in 180 s** (4.1 cores in kernel mode). Worker pool 5/24 used; timer delay p99 0.65 s, service 0.56 s.

### 4.2 The ramp (ramp2) — the knee
| Step | Valid | client p99 (start / complete-assigned) | engine p99 CompleteUserTask | timer drift p99 | sessions waiting max |
|---|---|---|---|---|---|
| 500/s | yes, all verdicts pass | 3.6 / 4.1 ms | 2.8 ms | 0.51 s | 1 |
| 1000/s | yes, all pass | 4.3 / 5.0 ms | 3.3 ms | 0.51 s | 1 |
| 1500/s | yes, all pass (client verdict 6.75 ms, engine 6.0 ms) | 5.5 / 6.2 ms | 4.0 ms | 0.51 s | 2 |
| 2000/s | no: generator lag p99 16 ms | 487 / 537 ms | 154 ms | 0.88 s | 19 |
| 2500/s | no: drops | 1.9 / 2.0 s | 170 ms | 4.1 s | 19 |

The knee is between 1,500 and 2,000 commands/s. Working rate = 1,500 (highest valid step with p99 under 50 ms, plan rule).

### 4.3 The A/A pair at 1,500/s, 30 minutes (aa3, aa4) — both INVALID
| Number | aa3 | aa4 | spread |
|---|---|---|---|
| applied / window | 2,690,789 (1,495/s) | 2,658,771 (1,477/s; below the 99 % rate floor) | 1.2 % |
| dropped calls | 8,818 | 39,648 | — |
| mix (start/complete/timer-job/other) | 25.0/50.0/20.0/5.0 | 25.0/50.0/20.0/4.99 | 0 |
| client p50 start / complete-assigned / complete-group | 3.06 / 3.65 / 4.92 ms | 3.25 / 3.88 / 5.22 ms | ~6 % |
| client **p95** start | 559 ms | **2,619 ms** | ×4.7 |
| client p99 start / complete-assigned | 1,946 / 2,024 ms | 2,949 / 3,008 ms | 50 % |
| engine p50 / p99 CompleteUserTask | 2.14 / 154 ms | 2.27 / 184 ms | 6 % / 19 % |
| engine p99 StartInstance / SetVariables / CancelInstance | 90 / 164 / 161 ms | 110 / 188 / 184 ms | 13–22 % |
| engine p99 CompleteJob / FireTimer | 24 / 19 ms | 35 / 31 ms | |
| timer delay p99 (drift) / service delay p99 | 0.62 s / 0.54 s | 0.86 s / 0.57 s | 40 % |
| rows written per command (mean, 6 tables) | 3.637 | 3.637 | 0 |
| engine statements / Npgsql reset statements per command | 7.94 / 21.05 | 7.95 / 21.09 | 0.1 % |
| WAL per command / full-page images per command | 10,943 B / 0.82 | 11,058 B / 0.83 | 1 % / 2 % |
| WAL write time (pg_stat_io) | 538 s in 1,800 s | 564 s | |
| checkpoints (timed) | 6 | 6 | |
| outbox backlog max (table statistics) | 2,159 | 3,643 | |
| active instances before → after | 2,000,541 → 1,966,939 | 2,000,541 → 1,967,489 | drift 1.7 % |

If the stalls are ignored the verdicts would be: rows-per-command 3.64 ≤ 4 pass, failures 0 pass, timer drift 0.62/0.86 s ≤ 2 s pass,
rate 1,495 pass / 1,477 fail, command p99 client 1.9–3.0 s and engine 154–188 ms **fail**. The runs are invalid, so the tool gave none.

**Noise band** (plan Step 3): means and per-command counts are stable (rows 0 %, statements 0.1 %, WAL 1 %, p50 ~6 %). **Tail numbers
have no usable band on this laptop**: command p99 differs by 19 % (engine) and 50 % (client), p95 by ×4.7, because they are set by the
stalls (4.4). The plan's rule (">15 % on the command p99: find the disturbance and repeat") applies; the disturbance is found in part
(4.4) and was not removed (that is tuning or environment work); the pair was not repeated (owner stop). No later difference under
~6 % in a p50 or under ~20 % in a p99 should be called a finding here.

### 4.4 The stalls (the moved "5 s stall" item)
Seen in every long run: 2–15 s in which the applied commands per 5 s fall by 30–70 % and 4,096 calls pile up (aa3 at window 4:45,
16:55, 19:55; aa4 24:15–24:30; keyed 4:40). What the data shows:
- **Not** a checkpoint's sync: checkpoints run every 5 minutes (`checkpoint_timeout` default) and write 2.3–2.8 GB over 270 s each, so a
  checkpoint is in progress ~90 % of the time; stall times do not line up with a checkpoint's start or its sync (server log
  `postgresql-2026-12-03_093430.log`).
- A wait-event sample (1 s, `pg_stat_activity`, scratchpad `waits.log`) through the keyed stall (17:03:56–17:04:09): 15–33 client
  backends active **without a wait event (on CPU)**, bursts of **`LWLock/WALWrite` (16–27 sessions)** and one of `LWLock/BufferContent`
  (21), and seconds with only `Client/ClientRead` (the database idle, waiting for the nodes).
- The api node allocates **~103 MB/s** (185 GB in 30 min, ~69 KB per HTTP request) with GC pause time 47 s (aa3) / 86 s (aa4) per 30 min
  and 77 / 191 gen2 collections; its CPU is mostly **kernel time** (3,386–4,284 s system vs 1,417–1,433 s user per 30 min).
- WAL writing takes ~30 % of wall time (`walWriteMs` 538–564 s per 1,800 s; Windows reports almost no separate sync time).
Most likely, from the data: the shared machine runs out of CPU in short bursts (PostgreSQL backends runnable but not running, the
generator's own send lag rising to 1.7–2 ms p99, the nodes' kernel time), plus WAL-write convoys. **Not proven**: no per-second CPU of
each process, no GC pause per collection, no Windows Defender exclusion check (needs an administrator). It is a laptop/environment
effect as much as an engine one; the same stalls would not show on a separated `reference` setup, and the report's tail numbers carry them.

### 4.5 Where a command's time goes (aa3, the cleaner A/A run)
- Client p50 3–5 ms vs engine p50 1.6–2.3 ms per command: ~1–3 ms is HTTP, authentication, JSON and the loopback network.
- api node: **6.53 M database operations** for 2.55 M HTTP requests (2.15 M commands + 0.67 M claims + 0.4 M reads): **~2.6 operations
  per request, ~3.0 per command** (Plan 2 counted 3–4, Plan 3 4–6 for a completion with its claim). Worker: 1.57 M operations for
  0.54 M worker commands plus acquisitions and the dispatcher.
- Database time by statement (pg_stat_statements, 30 min): 1) the task→instance load of a completion
  (`SELECT … FROM user_task t JOIN process_instance i`), 1.35 M calls, **mean 1.08 ms**, 1,446 s total, and **1.57 GB of WAL** from a
  SELECT (page pruning and hint bits; `data_checksums` is on, so a hint bit after a checkpoint writes a full-page image);
  2) the **candidate-group list** (`SELECT … FROM user_task … candidate_groups`), only **7,276 calls but mean 83 ms**, 605 s total;
  3) `INSERT INTO outbox` 2.69 M × 0.18 ms; 4) `INSERT INTO process_instance` 0.67 M × 0.61 ms; 5) `UPDATE process_instance` 1.31 M ×
  0.21 ms (5.8 GB WAL); 6) the history `COPY` 7,029 × 38 ms; 7) the instance read of the API (`get-instance`) 179 k × 1.4 ms.
- **Npgsql's pool reset: 21 statements per command** against the engine's 7.9 (J10) — real server work on every pool return.
- Pool: at 1,500/s the api pool was not the limit (32 idle at the end); at 2,500/s it was (32/32, 13 pending).

### 4.6 WAL and tables (aa3)
- WAL **10.9 KB per command** (Task 2's 1 % run: 6.2 KB): **0.82 full-page images per command**, from 5-minute checkpoints on a
  2 M-instance working set plus checksums' hint-bit FPIs. ~29 GB of WAL per 30 min at 1,500/s.
- `process_instance`: HOT ratio **68 %** (aa3), 46–54 % in the scenarios; +2.66 GB in 30 min; 1.54 M dead rows at the end.
- `outbox`: +1.63 GB in 30 min with 1.5 M dead rows (2.69 M inserts and deletes) — autovacuum does not keep up with the queue table.
- `job` HOT 88.5 %; `user_task` 0 % HOT (its updates change an indexed column, the assignee); `history_event` +4.34 GB (1,614 B per command).
- Database growth per 30 min at 1,500/s ≈ 9 GB; the gate's `RunGrowthGb = 17` (at 4,000/s) stays plausible.

### 4.7 Timers, jobs, history
- One worker at 1,500/s ran **299 timer/job commands/s** with timer delay p99 0.62–0.86 s (poll 500 ms dominates the p50 of ~0.27 s);
  at 2,500/s (probe2) **483/s** with p99 0.65 s. The spec's 800/s for one worker was **not measured** (the system saturates first).
- History dispatcher: keeps up at 1,500/s (backlog ≤ 3.6 k rows); 3.9 rounds/s of ~380 rows; the backlog measurement (M7) is 9.3 ms of each
  round (6,770 calls, 63 s per 30 min) next to 17 ms take and 38–43 ms `COPY`. In `contention` (1,715 rows/s in) the backlog grew to
  **198,654** rows in 10 min (~1,380 rows/s out); in the seed it drained 1.3–4.2 k rows/s. At the spec rate it would need 4,000 rows/s.

## 5. Scenarios (each one paragraph; all at 1,500/s, 10 min, all invalid by drops or lag — numbers indicative)

- **keyed** (`20261203-135728-keyed`): an `Idempotency-Key` on every command adds **0.80 rows** (4.44 vs 3.64 per command) and **0.81
  statements** per command, `idempotency_key` +152.6 MB per 10 min (716,857 keys); client p50 5.7 vs 3.1 ms, engine p50 CompleteUserTask
  3.9 vs 2.1 ms. One stall (4:40), 3.7 k drops.
- **contention** (`20261203-141049-contention`): starts of `load-parallel` (ten service branches). **201,024 `CompleteJob` conflicts** and
  203,952 rollbacks in 10 min; service job delay at the 60 s bucket cap (max 674 s); outbox backlog to 198,654; engine p50 70–134 ms;
  saturated (drops, lag 29 ms). Ten parallel branches on one instance serialize on the instance row and retry.
- **slow-handler** (`20261203-142412-slow-handler`, `Mode=Ignore`, `Delay=45 s`): the service lane is blocked (only 320 service jobs
  in 10 min, each attempt failed at the 30 s timeout, `engine.jobs.failed` 320), while **timer drift stayed p99 0.51 s** (lanes are
  separate, P17). `engine.jobs.abandoned` reads 0 at the window end: each abandoned handler ended 15 s after its timeout, so +1 and −1
  balance; the snapshot has no peak. Client p99 56–80 ms with no stall in this run.
- **fairness**: interrupted (session stop); no numbers.
- **reads, telemetry, large-state, deploy**: **not run** (owner stop). The deploy runner exists (`fcb1a97`); large-state needs a seed with
  `--Load:LargeShare=1` (`load.ps1 seed full --Load:LargeShare=1`, uncommitted change, see 9) and the disk for a second template.
- **outage**: **not runnable locally** (it would stop the owner's Windows service; `load.ps1 outage` and `run outage` refuse).
- **ramp**: see 4.2.

## 6. The moved items

| Item | Result |
|---|---|
| RowsPerStepTests (J5) | Written, green. Rows per step from table statistics: start at review 3, start at approve 2, complete review (service/timer/direct) 4/4/4, CompleteJob 4 and FireTimer 4 (each with its acquisition UPDATE), complete approve 3, SetVariables 1, CancelInstance 3. All ≤ `SpecTargets.MaxRowsPerStep` (4). |
| deploy runner | Built (`DeployRunner`; `run deploy`): a document just under `ApiOptions.MaxDeploymentBytes` (a chain of exclusive gateways), 1,000 versions of one key with an instance each, then a command on each instance; `deploy-result.json`. **Not run.** |
| LargeShare in the dataset file | Done; `large-state` refuses a dataset seeded with another share. Seed overrides via `load.ps1 seed full --Load:LargeShare=1` (uncommitted, see 9). |
| 5 s stall | See 4.4: seen in every long run (2–15 s); not a checkpoint sync; on-CPU backends, WAL-write convoys and idle seconds while the nodes are busy; cause not proven. |
| 1 ms send-lag limit with real actions | **Does not hold on this laptop.** Self-check (no-op) p99 0.05–0.21 ms always passes; with real actions the p99 send lag over all calls was 0.40 / 0.65 / 0.84 ms at 500 / 1,000 / 1,500/s for 2 min (ramp2), but **1.66 and 2.06 ms** over 30 min at 1,500/s (aa3/aa4), 1.18 ms (slow-handler), 16 ms at 2,000/s. The lag rises in the stalls (the pacing thread competes for the same CPUs). **The limit was not changed.** A 2 ms limit for `indicative` runs would have let aa3 pass the lag rule (it still had drops). |
| warm-up calls after the reset (re-review) | Fixed in `e4f7219`: the nodes' counters are read when the schedule's window ends, so calls in flight at the reset (due in the warm-up) and at the end (due in the window) balance. Size of either edge: rate × mean latency ≈ 1,500 × ~0.05 s ≈ 75 calls vs 2.69 M per window (0.003 %). The MiniRun rate check now allows one worker poll per edge (its 10 s window is 1 % per poll). |

## 7. The three D7 items

- **K78 candidate-group list:** measured in the baseline mix only (`reads` not run): mean **83 ms** (aa3) / 61 ms (aa4) per page, the
  second-largest database time with 0.3 % of the calls; client p50 of `list-group` 62–72 ms. EXPLAIN (ANALYZE, BUFFERS) **not done**.
  Proposal unchanged: option (iii), the side table, as the `candidate-group` round (a migration, owner's OK).
- **M4 (503 log volume):** not measurable here (`outage` not runnable). What was measured instead: with the host's log levels not
  loaded (probe1/ramp1, Information for every request) the nodes wrote **100 MB of log file per minute** and 153 MB of console in 15 min;
  with the host's appsettings (Warning for ASP.NET Core) 479 bytes. A 503 storm logs at error level with a stack trace each, so the M4
  arithmetic of the plan (retention overrun in minutes) stands.
- **Tracing (telemetry):** not run (no SigNoz without Docker; owner stop). J22 trace inspection not done.

## 8. Ranked findings and proposed rounds (for Task 4, which is dropped — kept for the record)

Ranked by expected gain against the target, on this laptop's evidence:

1. **The api node saturates first (knee 1,500–2,000/s).** At 2,500/s its pool is 32/32 with 13 waiting and engine p50 75 ms over a 2 ms
   database operation; its CPU is ~75 % kernel time. Rounds: `pool` with **`No Reset On Close`** (21 reset statements per command, J10) and
   the api pool size; then `commit-round-trips`. Expected: fewer statements and round trips per command (−21 statements), lower node and
   server CPU, a higher knee. Measure: ramp knee, statements per command, api CPU per command, engine p99 at 1,500/s.
2. **Checkpoint / full-page images (environment).** 0.82 FPI and 10.9 KB WAL per command; WAL writing ~30 % of the time; `checkpoint_timeout`
   is 5 min (D3 assumed checkpoints by time with a long timeout). Not an engine round: the owner may set `checkpoint_timeout` (15–30 min)
   and consider `wal_compression = lz4` for the load server. Expected: WAL per command down by roughly half, fewer WAL-write convoys.
   Measure: WAL/FPI per command, the stall count per 30 min.
3. **`hot-fillfactor` on `process_instance`** (entry condition met: HOT 46–68 % < 90 %; +2.66 GB per 30 min). Expected: HOT > 90 %, less
   index and WAL growth. Measure: HOT ratio, table growth, WAL per command.
4. **`autovacuum` per-table settings** for `outbox` (+1.63 GB, 1.5 M dead rows in 30 min) and `process_instance` (1.54 M dead). Expected:
   flat sizes, steadier queue statements. Measure: dead rows over time, table size.
5. **`completion-path`**: the task→instance load is the top statement by time (1.08 ms mean, 1.57 GB WAL per 30 min); Plan 3 #1's
   claim + read on the API side adds operations to every group completion. Measure: operations per completion, engine p99.
6. **`candidate-group`** (K78): 61–83 ms per list page. Measure: list p99, buffers per page, effect on command p99.
7. **`dispatcher`**: ~1.4 k rows/s out when the inflow is 1.7 k/s (contention); 4 k/s needed at the spec rate; the backlog query is
   9 ms of each round (M7). Measure: backlog growth at a given inflow, rows/s per dispatcher.
8. **Contention design (Plan 2 #7):** ten parallel service branches give 201 k conflicts per 10 min — a design question for the owner
   (not a tuning round).
9. **`idempotency-keys`**: +0.8 rows and +0.8 statements per keyed command, 15 MB per minute at 1,500/s; partitioning when the 24 h window
   is at full rate.
10. **api node allocation** (~69 KB per request, GC pause 2.6–4.8 % of the time): a `state-format`/serialization question only after the above.
11. **Generator lag limit**: keep 1 ms for `reference`; decide whether `indicative` runs use 2 ms (owner).

## 9. Deviations and state left behind

- The spec rate was not sustainable; the working rate (1,500/s) came from the ramp, as the plan allows. A/A at 1,500/s is invalid
  (stalls); not repeated (owner stop). The committed report `docs/performance/2026-12-baseline.md`, the cited results under
  `docs/performance/results/`, and the "Sizing" line of `docs/operations/engine-host.md` / `PoolSizing` were **not written** (owner stop
  before Step 6). EXPLAIN by hand, the history fallback under load, and the node memory after `deploy` were not measured.
- Four setup defects in the tool were found and fixed by measuring (route/tenant correlation, content root/log levels, the seed's drain
  limit, the exact count after a long run); each cost a seed or a run (two 30-minute runs lost).
- `measure.ps1`, `scenarios.ps1`, `summ.py`, `sampler.sql`, `waits.log` are scratchpad helpers, not in the repo.
- `load.ps1 seed <profile> [--Key=Value]` (pass-through of profile overrides): changed after the last green suite; committed only if
  the final build and suites are green (see the hand-back).
- Left on the server: **`engine_load_seed_full` only** (12.9 GB, frozen). The interrupted `engine_load_run_fairness` was dropped. No
  Engine.LoadTests, node or generator process running. `artifacts/load/logs/` holds the per-node log files (small).

## 10. Open questions for the owner (G3)

1. Accept 1,500 commands/s as the laptop's working rate, and that the spec's target can only be judged on a `reference` setup?
2. Set `checkpoint_timeout` (and maybe `wal_compression`) on the load server before any further measurement (environment, not engine)?
3. Keep the 1 ms send-lag limit for `indicative` runs, or 2 ms?
4. Which of the rounds in 8 (if any) when Task 4 is picked up again; the contention design question (8.8).
