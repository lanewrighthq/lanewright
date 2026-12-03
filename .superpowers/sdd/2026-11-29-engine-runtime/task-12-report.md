# Task 12 report: observability (last task of Plan 2)

**Status:** DONE · **Commits:**
- `13a7810 test(runtime): Task 11 review follow-ups`
- `17150d2 feat(runtime): metrics, traces and health checks`

---

## Commit 1: `13a7810`, Task 11 review M1 and M2

- **M1, bound:** `RunUntilNoJobsAsync` now ends with `.WaitAsync(30 s, Ct)`, well under the 60 s lease.
- **M1, short-lease race:** new `Short_leases_and_stalling_handlers_still_end_each_job_in_one_outcome`.
  - Setup: lease 2 s, handler timeout 1 s, batch 16 at concurrency 2, three workers, 40 jobs.
  - Every other job's first attempt stalls for 1.3 s without watching its token.
  - Asserts for each job: no incident, exactly one `after` task, version 2. Then the `ConsistencyChecker`.
  - Asserts that `JobHandlerAbandoned` happened.
  - Asserts that **`JobLeaseLost`** happened, which proves leases really lapsed under load. With more jobs per batch than concurrent slots, queued jobs outlive their lease and another worker takes them.
  - Run 5 times in a row, together with `HostingTests`: green every time.
- **M2:** the hosting smoke test reads the month after `StartAsync`, and the comment is fixed.
- **Mutation check of the bound:** with the consumed-job delete removed, `Four_executors…` and `Timer_storm…` now fail with `TimeoutException` after 30 s. Before, they passed by waiting out the lease.
- **Verification before the commit:** build 0 warnings, 0 errors; tests 914 + 360.

---

## Commit 2: `17150d2`, Task 12

### What was built

**Telemetry**
- `EngineTelemetry`: the meter and activity-source names, and the `ActivitySource`. No OpenTelemetry packages (K40).
- `EngineMetrics(IMeterFactory)`: every instrument in the brief's table, with its tags and units.
  - The outbox gauges report **nothing until a dispatcher has measured**, so an API node never claims an empty backlog.
- `CommandTelemetry` (internal): one scope per command.
  - It records `engine.commands{command,outcome}` and `engine.command.duration` when disposed.
  - It traces the command as `engine.command` with tags `engine.tenant`, `engine.command`, `engine.instance_id`, `engine.attempts` and `engine.outcome`.
  - Outcomes: `Applied` → `applied`, `Duplicate` → `duplicate`, `Unchanged` and `JobGone` → `unchanged`; `ExecutionException` or `EngineException` → `rejected`; anything else → `failed`.
  - On any exception the activity status is `Error`. It holds only the exception's type name, because messages can carry the caller's data.

**Call sites**
- **`CommandProcessor`** (`ExecuteAsync` and `StartAsync`):
  - one scope per call; the `attempts` tag counts conflict retries;
  - `engine.command.conflicts` on every `Conflict` result;
  - `engine.incidents.raised{code}` only for commits that were stored.
- **`TimerStartRunner`** (F24) uses the same `StartCommand` helper: it counts and times itself as `StartInstance`, traces itself, and counts the incidents of a committed start.
- **`JobExecutor`**:
  - `engine.jobs.acquired{kind}` and `engine.job.delay{kind}` for every job taken, by both `RunAsync` and `RunOnceAsync`;
  - `engine.jobs.failed{final}` for every failed handler attempt, with `final = Retries <= 1`;
  - an `engine.job` activity (tenant, job id, kind) around each job; handler traces are its children;
  - its status is `Error` on an engine failure and on a failed attempt. The activity is passed in explicitly, so an outer activity of the host is never marked.
- **`OutboxDispatcher`** (F13: now takes `TimeProvider` and `EngineMetrics`):
  - counts `engine.outbox.dispatched`;
  - then measures the backlog with `GetBacklogAsync(time.GetUtcNow())`, which counts only `kind = 'history'` (F16);
  - a failed measurement is logged as `OutboxBacklogNotMeasured` (1018, Warning) and does **not** make a stored batch look like a failed round;
  - set-aside rows are logged as before (P15).

**Health** (`Engine.Runtime/Health`)
- `HealthOptions` with the K41 defaults.
- Four public checks: `DatabaseHealthCheck`, `JobLagHealthCheck`, `OutboxHealthCheck` and `PartitionHealthCheck`.
  - Each catches only to return `Unhealthy(description, exception)` (F11). Cancellation of the check itself propagates.
- `LagResult` shares the threshold rule between the two lag checks.
- `AddEngineChecks()` registers the four names in the brief's order. It also validates `HealthOptions`: each degraded threshold must be positive and no longer than its unhealthy one.
- `AddEngineRuntime` calls `AddMetrics()` and registers `EngineMetrics`. It never calls `AddHealthChecks` (F23).

**Persistence:** `JobStore.GetOldestDueAsync`, a monitoring scan across tenants (F20).

**Packages:** `Microsoft.Extensions.Diagnostics` 10.0.15 and `Microsoft.Extensions.Diagnostics.HealthChecks` 9.0.23.

F14: constructors changed on `CommandProcessor`, `JobExecutor`, `OutboxDispatcher` and `TimerStartRunner`. No test or production code calls any of them directly, so no call site had to change.

### TDD
- **RED:** the tests and `MetricRecorder` came first, with stubs: `EngineMetrics` with only its meter, an `AddEngineChecks` that registered nothing, and `GetOldestDueAsync` throwing. The filter `TelemetryTests|HealthCheckTests` gave **18/18 failed**.
- **GREEN:** 18/18 on the first run.
- **Mutation check:** counting incidents before the commit turns `Incidents_of_a_command_that_was_not_stored_are_not_counted` red.
- **Final:** `dotnet build BpmnEngine.slnx -warnaserror` gave 0 warnings and 0 errors. `dotnet test BpmnEngine.slnx` gave Engine.Core.Tests 914/914 and Engine.Integration.Tests 378/378; the integration suite was green on 3 runs in a row.

### Tests
All the tests in the brief are there; Review Focus 5 is `Rows_in_default_partition_are_degraded`.
- The unreachable-database test runs **all four** checks against a closed port: each is `Unhealthy`, with an exception and a description (F11).
- Added:
  - the `duplicate`, `unchanged`, `rejected` (InvalidInput) and `failed` outcomes;
  - incidents of a commit that was not stored are not counted;
  - timer starts are counted (F24), including their incident;
  - the gauges say nothing before the first dispatch, and read 0 once drained;
  - `engine.outbox.dispatched`;
  - the activities of failed commands and jobs are marked `Error`;
  - lag thresholds come from the options;
  - thresholds that cannot work are refused.

`ActivityListener` hears every test's activities, so the activity tests filter by their own instance or job id.

### Files changed
- **Created:**
  - `src/Engine.Runtime/Telemetry/{EngineTelemetry,EngineMetrics,CommandTelemetry}.cs`
  - `src/Engine.Runtime/Health/{HealthOptions,DatabaseHealthCheck,JobLagHealthCheck,OutboxHealthCheck,PartitionHealthCheck,EngineHealthChecksBuilderExtensions,LagResult}.cs`
  - `tests/Engine.Integration.Tests/Infrastructure/MetricRecorder.cs`
  - `tests/Engine.Integration.Tests/Runtime/{TelemetryTests,HealthCheckTests}.cs`
- **Modified:**
  - `src/Engine.Runtime/Commands/CommandProcessor.cs`
  - `src/Engine.Runtime/Jobs/{JobExecutor,TimerStartRunner}.cs` (`TimerStartRunner` per F24)
  - `src/Engine.Runtime/History/OutboxDispatcher.cs`
  - `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`
  - `src/Engine.Runtime/Log.cs` (F12)
  - `src/Engine.Persistence/Jobs/JobStore.cs`
  - `src/Engine.Runtime/Engine.Runtime.csproj`
  - `Directory.Packages.props`

## Self-review
- The command path gains no database round trip.
- The dispatcher gains **one backlog query per round** (as the brief asks): `count(*)` over at most 10 000 rows plus `min(created_at)`, every 250 ms per idle node. See Concern 1.
- No analyzer rule was turned off, and there is no `[SuppressMessage]`.

## Concerns
1. **Backlog query cost under load.** Each dispatcher round, also every full batch while it drains a backlog, runs the capped count. At the 4000 commands/s target, Plan 5's load test should measure it. If it shows up, measure on a time interval instead of every round.

## Disputed findings
None.
