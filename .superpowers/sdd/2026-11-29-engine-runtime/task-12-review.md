# Task 12 review: observability (with the Task 11 follow-up commit)

Base `1483ed6`, head `17150d2`, two commits (`13a7810`, `17150d2`). Diff `review-t12-r0.diff`. I read the production
diff and the `JobRaceTests` and `HostingTests` changes in full. For `HealthCheckTests` and `TelemetryTests` I checked
test names and the health assertions only. Outside the diff I ran two greps for risks 2 and 3. I re-ran no tests.
The controller verified 0 warnings, Core 914/914 and Integration 378/378.

## Spec Compliance

- ✅ **Spec compliant.**
  - The ten instruments of the brief's table, `EngineTelemetry`, the `engine.command` and `engine.job` activities,
    `JobStore.GetOldestDueAsync`, `HealthOptions`, the four checks and `AddEngineChecks` are all present.
  - The two diagnostics packages are added to Runtime. `AddEngineRuntime` calls `AddMetrics()`.
  - F13: `OutboxDispatcher` takes `TimeProvider` and `EngineMetrics`.
  - All of the brief's tests are present by name or purpose.
- **Extra, accepted:** `CommandTelemetry` and `LagResult` (shared logic), validation of `HealthOptions`, and gauges
  that report nothing until a dispatcher has measured.

## Strengths

- One `CommandTelemetry` scope serves `ExecuteAsync`, `StartAsync` and the timer start. The outcome starts as
  `failed`, and the count and duration are recorded on dispose.
- Incidents are counted only after a stored commit, and the report's mutation check pins that.
- Activity status carries only the exception's type name, so caller data does not reach traces.
- A failed backlog measurement is logged and does not make a stored batch look like a failed round.

## Task-specific risks

1. **Instruments, K40, F24.** Names, units and tags match the brief's table (`EngineMetrics.cs`). The csproj adds no
   OpenTelemetry package; only `Meter` and `ActivitySource` are used. `TimerStartRunner.FireAsync` records
   `engine.commands` as `StartInstance`, the duration, and the incidents of a committed start. `JobGone` counts as
   `unchanged`. **Pass.** See M1.
2. **Health (K41, F11, F16, F23).** The thresholds are 10 s/60 s and 30 s/5 min, compared with `>=` (`LagResult`),
   and the lag tests cover the boundaries. Each of the four checks has one catch,
   `when (!cancellationToken.IsCancellationRequested)`, that returns `Unhealthy(description, exception)`. The outbox
   check uses `GetBacklogAsync`, which counts only `history`. A grep of `Health/` and `Hosting/` finds no
   `AddHealthChecks` call. **Pass.**
3. **F14.** A grep of `src` and `tests` for `new CommandProcessor(`, `new JobExecutor(`, `new OutboxDispatcher(` and
   `new TimerStartRunner(` finds nothing. **Pass.**
4. **Task 11 follow-ups.**
   - `RunUntilNoJobsAsync` has `.WaitAsync(30 s, Ct)`, under the 60 s lease. The report says removing the
     consumed-job delete now makes two races time out.
   - The short-lease race uses a 2 s lease, a 1 s handler timeout and stalls of 1.3 s that ignore the token. It
     asserts that `JobHandlerAbandoned` and `JobLeaseLost` happened. For each job it asserts no incident, one `after`
     task and version 2, and it ends with the `ConsistencyChecker`. The lapse follows from the setup: 16 jobs taken
     for 2 slots, behind stalls of 1 s each.
   - The smoke test reads the month after `StartAsync`, and the comment is correct.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1. Some refused starts are not counted** (`ProcessEngine.StartAsync`, unchanged). `EnsureInput` and
  `DefinitionNotFound` throw before `CommandProcessor.StartAsync` opens its telemetry scope. A client that keeps
  starting an unknown key therefore does not show as `rejected`. The brief ties the counter to the processor's
  methods, so this conforms. To close the gap, record a `rejected` `StartInstance` on that path.
- **M2. A cancelled command counts as `failed`** (`CommandTelemetry.Failed`). An `OperationCanceledException` from
  shutdown or from a caller who gave up raises `engine.commands{outcome=failed}` and marks the activity `Error`.
  Every rolling deploy then looks like a burst of failures. Skip the error status for cancellation, or give it its
  own outcome (a new tag value is a controller call).
- **M3. The outbox gauges freeze when dispatching fails** (`OutboxDispatcher.DispatchOnceAsync`). The backlog is
  measured only after a successful batch. While every round fails, `backlog` and `oldest_age` keep their last
  values, possibly 0. An alert on the gauge would then miss the stalled dispatcher. The brief says to measure at the
  end of each round, and a failed round has an end too. Measure in a `finally`, without hiding the original
  exception. The health check reads the database itself, so it is not affected.

The implementer's concern (one backlog query per dispatcher round) is fair and belongs to Plan 5's load test.

## Assessment

**Task quality:** Approved

**Reasoning:** The telemetry and health checks match the brief and the rulings, the command path gains no database
round trip, and the Task 11 follow-ups are done as asked. The three Minors are gaps in what the metrics show.

Counts: Critical 0 / Important 0 / Minor 3.
