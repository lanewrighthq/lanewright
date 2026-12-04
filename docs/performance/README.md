# Performance and load test

How to run the load test of the engine (Plan 5), what a result means, and what it is allowed to say. The tool is
`tests/Engine.LoadTests`; the environment is `tests/Engine.LoadTests/env/load.ps1`. The server is this machine's PostgreSQL 18
Windows service on `127.0.0.1:5432` (ruling T10; no Docker). It is shared with the owner's other databases: the script and the tool
create, clone, open and drop only databases named `engine_load_*`, and never change a server setting. Everything below is run from the
repository root in PowerShell 7.

## The server

- The password comes from the user's `pgpass` file (`%APPDATA%\postgresql\pgpass.conf`); `psql`, `createdb`, `dropdb` (from
  `C:\Program Files\PostgreSQL\18\bin`) and the tool (Npgsql) read it there. Nothing in the repository holds it.
- The settings of D3 (`shared_preload_libraries = pg_stat_statements`, `shared_buffers = 4GB`, `max_wal_size = 16GB`, ...) are applied
  by the owner (`ALTER SYSTEM`, then a restart of the service). `load.ps1 status` shows them; `seed`, `clone`, `host` and `run` refuse
  when one differs from the list `$ServerSettings` in the script. `fsync`, `synchronous_commit` and `full_page_writes` are on, always.
- The disk budget counts the `engine_load_*` databases, the server's whole write-ahead log (shared with the other databases, so the safe
  side), its headroom up to `max_wal_size`, and `artifacts/load/`; a step must also fit the free space of the drive of `data_directory`.
- Host, port, user and the binaries' folder are named settings at the top of `load.ps1`.

## One run, from nothing

```powershell
$load = 'tests/Engine.LoadTests/env/load.ps1'
& $load status                               # the server's settings; refuses when a setting of D3 is not in effect
& $load createdb engine_load_seed_ci         # a database with pg_stat_statements
& $load seed ci                              # 20 000 instances through the real engine, then VACUUM, CHECKPOINT and freeze (the template)
& $load seed full large --Load:LargeShare=1  # a variant: its own template engine_load_seed_full_large (createdb it first); the disk gate plans the overrides
& $load clone engine_load_seed_ci engine_load_run_ci1   # a run database: a byte-identical copy of the template
& $load host api engine_load_run_ci1         # a node on 127.0.0.1:5080 (leave it running; another window)
& $load host worker engine_load_run_ci1      # a node on 127.0.0.1:5081 (leave it running; another window)
& $load run baseline engine_load_run_ci1     # the run; --Load:Key=Value arguments replace a value of the profile
& $load args --Load:Duration=00:03:00        # shows the arguments as the tool gets them (PowerShell splits "--A:b=c" at the colon; the script joins it again)
& $load dropdb engine_load_run_ci1           # the dataset is spent after one run: clone again for the next
```

The disk budget (80 GB) is checked before every seed and clone; only one run database at a time fits beside the 2 M template (T8).
A template seeded before population layout 2 (stage and large state chosen per tenant), such as the 2 M `engine_load_seed_full` of 2026-12-03, is stale: its dataset file has no layout, so `run` refuses its clones; seed it again.
The signing key of the load host is made once into `artifacts/load/.env` (git-ignored). Stop a node by its process id (Ctrl+C in its window); never kill a run, cancel it with Ctrl+C: it still writes its
result, as invalid.

Exit codes of `run` and `check`: **0** every verdict passed, **1** a verdict failed, **2** the run was refused (by the script or the tool),
is not valid (no verdicts), or is a ramp cancelled before its last step.

## What a run does

1. Refuses a database outside `engine_load_*`, a seeded template, a dataset that is not what the profile says (profile, size, age,
   unused, counts), nodes that do not answer, and nodes that are on another database, run another handler than the scenario's
   host arguments (on a worker), or sample traces outside `telemetry` (each node reports these on its metrics route): nothing is sent.
2. Self-check: a no-op action at the run's total rate must have a p99 under 1 ms, or the generator cannot keep the schedule here.
3. Warm-up (calls are sent and not recorded), then the window. At the start of the window it resets the nodes' metrics and reads the
   server's statistics views once; at the end it reads both again (three seconds later, so that the last second is flushed). Statistics are
   diffed and never reset on the server.
4. Validity, then the spec verdicts, then `result.json` and `report.md` in `artifacts/load/<run id>/`.

The generator is **open loop**: the k-th call of an action is due at k / rate and is started when it is due, whether or not the
earlier ones ended. Latency is taken from the **due time**, so a slow system shows in the number. A call that is due while `MaxInFlight`
calls run is dropped and counted; a dropped call makes the run invalid.

## The workload

At the profile's rate R: starts 25 % R, completions 50 % R (half of a user's own review tasks, half of a group's approval tasks, which are
claimed first), other commands 5 % R (set variables and cancel). The last 20 % R (timers and service jobs) is produced by the
workers: 80 % of the started instances take a service-job route (40 %) or a timer route (40 %), so the generator sends only 80 %
of R. Tasks come from the API's own lists, read by the feed; one task goes to one user only. Reads (the lists and instance reads)
are extra and are no commands.

## Scenarios

`run <scenario>`. A scenario that changes the processes or the mix is exempt from the mix check (and from nothing else).
In a `ramp`, a last step past the knee drops calls or lags the generator, so that step is invalid (exit 2); its numbers stay in `result-step-N.json`.

| Scenario | What changes | Mix check |
|---|---|---|
| `baseline` | nothing | yes |
| `ramp` | one window for each of 0.25, 0.5, 0.75, 1.0 and 1.25 of the rate, `result-step-N.json` each | yes |
| `keyed` | an `Idempotency-Key` on every command | yes |
| `contention` | starts only the process with ten parallel branches | no |
| `reads` | lists and instance reads ten times as many, half of the reads on ended instances | yes |
| `large-state` | needs a dataset seeded with `--Load:LargeShare=1` (`seed full large --Load:LargeShare=1`, then clone `engine_load_seed_full_large`) | yes |
| `slow-handler` | nodes started with `--Load:Handler:Mode=Ignore --Load:Handler:Delay=00:00:45` (a handler that ignores its token is abandoned) | no |
| `fairness` | nodes started with `--Load:Handler:Mode=Slow --Load:Handler:Delay=00:00:01 --Load:Handler:Tenants:0=t01`; `t01` gets half of the starts | no |
| `outage` | **not runnable here**: it stopped the dedicated container; on the local server it would stop the Windows service (needs an administrator, takes the owner's other databases down). `load.ps1 outage` and `load.ps1 run outage` refuse | no |
| `telemetry` | nodes started once for each variant (`--Load:TraceSampleRatio=0.1`, export off, log file off) | yes |
| `deploy` | no load: a document just under the API's 4 MiB limit, then 1000 versions of one key, each with an instance, then one command on every instance (every old version is loaded). Writes `deploy-result.json` only: no environment, validity or label line, and its exit code is 1 when a call failed; read the api node's memory by hand before and after | no |

## A result file

`result.json` is the only source of every number in a report (`check --Load:Result=<file>` applies today's rules to a stored one).
`report.md` starts with the label.

- **Label.** `indicative`: everything on one machine. Good for finding bottlenecks and for before and after comparisons of one
  machine; the report says "not a production number". `reference`: PostgreSQL alone on hardware like spec 5.11, the nodes and the
  generator elsewhere. **Only the owner sets a `reference` label, and only a `reference` run may say that 4000 commands/s at p99 < 50 ms is met.**
- **Client** table: per action, the calls sent, the outcomes, p50/p95/p99/max latency from the due time and the send lag.
  `complete-group` has two requests (claim, complete), so its latency is reported and not judged against the p99 of one command.
- **Engine** table: the nodes' own meters (`engine.commands`, `engine.command.duration`, `engine.job.delay`). The mix is measured here.
  The command p99 verdicts must both pass: the client's (the whole call) and the engine's (the only view of the workers' 20 %).
- **Database**: rows written, statements, WAL per applied command; the tables with their partitions summed; the top statements.
  Npgsql's pool reset statements are counted apart from the engine's.
- **Timeline**: a point every `TimelineInterval`. The outbox backlog is the table statistics, because the engine's gauge stops at 10 000.
- **What the verdicts cover.** The client p99 is judged on the single-command actions (start, complete-assigned, set-variables, cancel: about
  75 % of the commands); `complete-group` is a claim and a completion and is only reported. The engine p99 covers every command. `rows-per-command`
  is the mean over all commands. A p99 that rests on fewer samples than the profile's `MinVerdictSamples` is reported as "insufficient samples"
  and has not passed (exit code 1).
- **Refused** calls: a claim or completion the API refused because the task was claimed or gone. The feed gives each task to one user once, so
  there should be none; more than 0.1 % of an action's calls makes the run invalid (a task was handed out twice).
- **Invalid** (exit 2, no verdicts): a dropped call, an abandoned call, a refused-call share over the limit, a starved action, a lagging generator, a mix more than two points from the spec's,
  active instances that moved more than 10 %, commands applied with no row written in the run's database, a missing node, a cancelled run, no `pg_stat_statements` on the server `load.ps1` prepared
(`Server = local-service`).

## What it cannot say

Everything here runs on one laptop (the nodes, the generator and PostgreSQL share its cores, memory and disk): the numbers find bottlenecks and compare a change with its
baseline on the same machine and the same dataset; they do not say what a server does. Run each compared configuration at least twice,
on a mains-powered, otherwise idle machine, and take a change only above the spread of two runs of the same configuration.

## Known limits

- WAL, full-page images, WAL sync time and checkpoints come from server-wide views: on the shared server they include every other
  database's writes (the report labels them server-wide); no rule yet looks at the other databases' activity in the window.
- `load.ps1 psql <database> <sql>` runs any SQL as the superuser; only the database name is checked. A seed's `CHECKPOINT` and a clone
  (`createdb --strategy=file_copy`) make the server checkpoint.
- The node's metric listener builds and sorts a key string for every measurement before its lookup: garbage in the process under test
  at the full rate (not measured).
- The tool reports every `InvalidOperationException` except `ObjectDisposedException` as a refusal (2), so a library's own also
  reads as one; a seed whose outbox stops draining exits 2, not 1 (the script stops on either).
- A seeded owner's review instances take one route between them (the route follows the owner's number when the user count is a
  multiple of five); a run mixes the routes because the feed visits a different owner on every list call.
