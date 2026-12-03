# Pre-flight consistency scan: Plan 2 (engine-runtime)

Plan: `docs/superpowers/plans/2026-11-29-engine-runtime.md` (12 tasks, 1,629 lines).
Authority: spec `docs/superpowers/specs/2026-11-28-bpmn-engine-design.md`. I checked it against the Core contract `src/Engine.Core/CONTRACT.md`, the real Core code under `src/Engine.Core/` and `tests/Engine.Core.Tests/`, and the Plan 1 decisions `docs/superpowers/plans/2026-11-29-plan1-kararlar.md` (R1–R52).
Date: 2026-11-29. Mode: read-only. I wrote only this file.

Method notes:
- I verified every Core name, signature and behavior the plan assumes by reading the source: commands, effects, `ExecutionException` codes, `RunContext` history order, timer resolution and `InstanceStateSerializer`.
- I verified two library behaviors with a throw-away console probe in the scratchpad. It ran on .NET 9.0.203 in-box System.Text.Json and on Dapper 2.1.35 from the local NuGet cache. Plan 2 pins Dapper 2.1.100, which is not cached; see Finding 1.
  - **System.Text.Json:** on a `JsonNode.Parse`d `"\ud800"`, both `GetValue<string>()` and `ToJsonString()` throw `InvalidOperationException`. So does enumerating an object whose property name holds `\ud800`.
  - **System.Text.Json:** `ToJsonString()` of a code-built `"\ud800"` string writes `�`.
  - **System.Text.Json:** `ToJsonString()` of a `JsonValue.Create(double.NaN)` throws `ArgumentException`.
  - **Dapper:** after `SqlMapper.AddTypeHandler(TypeHandler<DateTimeOffset>)`, `LookupDbType(typeof(DateTimeOffset))` still returns `DbType.DateTimeOffset` with no handler. Only after `RemoveTypeMap(typeof(DateTimeOffset))` does it return `DbType.Object` with the handler.
- The tables are the result. The verdicts in the "Result" columns are local: "OK" means nothing was found for that row. "F*n*" points to a finding in the last section.

---

## A. Task pairs that share a file or an interface (48 rows)

| # | Tasks | What the earlier task produces → what the later task consumes | Result |
|---|---|---|---|
| A1 | T1–T7 | T1 adds CONTRACT item 9 ("Build command variables with JsonNode.Parse only") → T7 step 4 re-parses the handler result with `JsonNode.Parse(result.ToJsonString())` | OK for handler results; the other callers are covered by F17 |
| A2 | T1–T8 | T1: `TimerOccurrence(DueAt, RemainingRepetitions) { Cycle }` (positional `Interval` removed) → T8 reads `DueAt` and `Cycle` and calls `TimerCycle.TryFirstAfter` | OK. T8 uses only `Cycle`. `TryFirstAfter`'s out value is `TimerOccurrence?`, so the plan's `next.DueAt` means `next.Value.DueAt` |
| A3 | T1–T11 | Global Constraint: "only Task 1 touches `Engine.Core`" → T11: "if a test finds a bug in production code, fix the relevant file" | F26 |
| A4 | T2–T3 | `Pg.EnsureDapper`/`Pg.Utc`, `process_definition` (hash `bytea`, unique `(tenant_id, key, version)`), `DatabaseTest` → `DefinitionStore` and `DefinitionStoreTests` | Schema matches the store's rules. The Dapper handler as specified does not take effect: F1 |
| A5 | T2–T4 | `process_instance` and `instance_summary` (range-partitioned on `ended_at`, PK `(tenant_id, id, ended_at)`, default partition) → the four state commands, `FindAsync`, the RF5 test | OK |
| A6 | T2–T5 | Columns of `user_task`, `job`, `incident`, `outbox` and `idempotency_key` → the effect INSERT/DELETE table, the `idempotency_key_pkey` 23505 mapping | OK. Every column written exists, `job.attempts` defaults to 0, and Service/Timer rows with a NULL `definition_id` satisfy the `job_owner` CHECK |
| A7 | T2–T6 | Test `.csproj`, `Directory.Packages.props`, `BpmnEngine.slnx` → T6 modifies all three | OK. Which task adds the harness's DI and Logging packages is not stated: F15 |
| A8 | T2–T7 | `job.locked_by/locked_until/attempts/retries`, index `job_due`, `DatabaseTest` → `AcquireAsync`, fenced `RescheduleAsync`, `JobStoreTests` | OK. The fence compares a DB value with a value that came back from the DB, which the Global Constraints allow |
| A9 | T2–T8 | CHECK `job_owner` (TimerStart ⇒ `instance_id` NULL, `definition_id` NOT NULL), index `job_timer_start` → TimerStart INSERT/DELETE | OK |
| A10 | T2–T9 | `history_event` range-partitioned on `at`, default partitions, no unique index, a template DB without monthly partitions → `COPY`, `PartitionMaintenance`, `PartitionTests` | OK. The partition tests call `EnsureAsync` themselves |
| A11 | T2–T10 | `SchemaMigrator(NpgsqlDataSource, TimeProvider)`, `CreateDatabaseAsync(migrated: false)` → `DatabasePreparationService`, `HostingTests` | No task registers `SchemaMigrator` in DI: F15 |
| A12 | T2–T11 | The whole schema (no FKs, by design) → `ConsistencyChecker` invariants 1–4 | OK |
| A13 | T2–T12 | `job_due`, `outbox.created_at`, default partitions, `Directory.Packages.props` → `GetOldestDueAsync`, backlog, `PartitionHealthCheck`, the Diagnostics/HealthChecks packages | OK |
| A14 | T3–T6 | `DeploymentResult`, `DefinitionStore.GetAsync` (cached by id) and `GetLatestAsync` (not cached) → `IProcessEngine.DeployAsync`, `ProcessEngine.StartAsync`, `ExecuteAsync` step 3 (CONTRACT 1) | OK. `Instance_keeps_running_on_the_version_it_started_on` relies on exactly this split |
| A15 | T3–T8 | The `DeployAsync` transaction and `DefinitionLock.Exclusive/Shared` → T8 adds `TimerStarts`, the job DELETE/INSERT in the same transaction and the Shared lock in the firing | OK. The constructor is unchanged, so T3's `NewStore()` still compiles. T8 resolves timers before the transaction, so before it knows whether the XML is new. That is harmless: resolution only fails for out-of-calendar cycles |
| A16 | T4–T5 | `IInstanceStore`, `InstanceCommit.ConsumedJobId/IdempotencyKey`, `CommitOutcome.DuplicateKey`, "the first batch command affects exactly 1 row" → T5 adds two methods and the batch order (1)–(5) | OK. `LoadAsync` by task and by incident is specified in T4 but only testable in T5, which writes those rows; T5 tests it |
| A17 | T4–T6 | `StoredInstance` (`StateJson` byte[]), `InstanceTarget`, `InstanceView` → `CommandProcessor`: the missing-row rule (`FindAsync`) and the size rule ("old Serialize size") | OK. The old size must be `Serialize(Deserialize(stored))`, not the jsonb bytes (jsonb normalises them); "Serialize boyutu" in the plan already says so |
| A18 | T4–T7 | Lock-free `LoadAsync` → Service step 1 reads the state and the waiting token | OK |
| A19 | T4–T8 | `CommitOutcome.JobGone`, the state and effect commands of a commit → `CommitTimerStartAsync` | OK. Reusing the builder: F27 |
| A20 | T4–T9 | `instance_summary` is partitioned → `PartitionMaintenance.Tables` includes it; RF5 (a missing month falls into default) | OK for the commit path. At startup a filled default blocks creating its month: F5 |
| A21 | T4–T10 | `Processes.NoMatch/BoundaryTask/ServiceThenTask/UserTask` → `ManagementTests` | OK |
| A22 | T4–T11 | `Processes.Parallel(10)`, `BoundaryTask`, `Timer`, `TwoTasks` → the contention tests | OK |
| A23 | T4–T12 | The default partition of `instance_summary` → `Rows_in_default_partition_are_degraded` (`ended_at` 2031) | OK |
| A24 | T5–T6 | `ConsumeJobAsync`, `FindAppliedKeyAsync`, `DuplicateKey` → steps 3, 4 and 7, the missing-row rule, `StartAsync` | OK |
| A25 | T5–T7 | A commit deletes `ConsumedJobId`, and keeps it on Conflict → `CompleteJob/FailJob/FireTimer` requests carry `ConsumedJobId` | OK |
| A26 | T5–T8 | The batch commands of a commit; `kind = JobKind.ToString()` → `CommitTimerStartAsync` reuses them and adds its own TimerStart INSERT | OK. Must not be a copy of the builder: F27 |
| A27 | T5–T9 | `HistoryPayload.Read`, `HistoryEntry`, `OutboxKind = "history"`, "bad content → JsonException or FormatException" → `DispatchHistoryAsync` and set-aside | OK. `{"instanceId":"not-a-guid"}` fails as T5 promises |
| A28 | T5–T11 | `(instance_version, ordinal)` from `Write(newVersion)` → invariant 4 (versions without gaps) | OK. Every Core handler whose run changes the state records at least one history entry or runtime event (checked: CompleteUserTask, CompleteJob, FailJob, FireTimer both kinds, RetryIncident, SetVariables with a non-empty object, CancelInstance) |
| A29 | T5–T12 | `IncidentRaised` in committed commits → `engine.incidents.raised` | OK for `CommandProcessor`. Timer-start path: F24 |
| A30 | T6–T7 | `ExecuteAsync`; `EngineException(StateTooLarge)`; `ExecutionException(InvalidVariables)` from `EnsureVariables`; `StorableText.Sanitize`; `RuntimeHarness`; `AddEngineRuntime` → the JobExecutor failure classes, harness `Jobs`/`Handler`/`NewExecutor` | The failure classes match CONTRACT 7. Harness handler registration: F3. Constructor changes: F14 |
| A31 | T6–T8 | `PrepareStart` (no IO: Execute plus checks), `InterceptingInstanceStore`, `AddEngineRuntime` → `TimerStartRunner`, `CommitTimerStartAsync` passthrough | OK. `PrepareStart` lacks the input check: F8 |
| A32 | T6–T9 | `RuntimeHarness`, `AddEngineRuntime` → `DispatchAsync`/`HistoryAsync`, new registrations | OK |
| A33 | T6–T10 | `IProcessEngine`/`ProcessEngine`, missing-row error mapping, `EngineException(InvalidInput)` → the three wrappers, `DatabasePreparationService` registered first | OK. The mapping gives exactly what `ManagementTests` expect (InstanceNotActive / InstanceNotFound / IncidentNotFound) |
| A34 | T6–T11 | `BeforeCommit`/`CommitCalls`, the real 5 ms backoff when `realTime` → crash and contention tests; `CommitCalls == 400` | OK. Starts go through `CommitAsync`. The `realTime` rule is a contradiction: F6 |
| A35 | T6–T12 | `CommandProcessor` outcomes (applied/unchanged/duplicate/rejected/failed), the attempt counter, the constructor gaining `EngineMetrics` → instruments and the `engine.command` activity | OK. Constructor change: F14 |
| A36 | T7–T8 | Dispatch by `StoredJobKind`, the TimerStart `NotSupportedException` placeholder, `AcquiredJob.Payload/DefinitionId`, engine-failure backoff → `TimerStartRunner.FireAsync` wiring | OK. Constructor change: F14. Logging: F12 |
| A37 | T7–T9 | The `JobExecutorService` loop ("a round's exception is logged and the loop continues"), `Log.cs` → the `OutboxDispatcherService` and `MaintenanceService` loops | The rule is not carried over: F4. Duplicated loop: F27 |
| A38 | T7–T10 | `AddServiceTaskHandler` (keyed **scoped**), `JobExecutorService`, `RecordingHandler`, `RunJobsAsync` → `AddEngineWorkers`, `HostingTests`, `ScenarioTests` ("erp.create-po") | A scoped handler cannot be the harness's shared `Handler`: F3 |
| A39 | T7–T11 | `AcquireAsync(worker, now, lease, limit)` with an explicit `now`, `NewExecutor` → dead-worker tests | OK. A dead worker can lease at a future `now` (T0+1h), which `Timer_start_job_of_a_dead_worker_fires_once_later` needs |
| A40 | T7–T12 | `JobStore` (+`GetOldestDueAsync`), `JobExecutor` (+acquired, delay, failed, `engine.job` activity) | OK |
| A41 | T8–T10 | `EngineServiceCollectionExtensions` (registers `TimerStartRunner`) → `AddEngineRuntime`/`AddEngineWorkers` | OK |
| A42 | T8–T11 | TimerStart lease plus Shared lock plus "DELETE must remove 1 row" → `Timer_start_job_of_a_dead_worker_fires_once_later` | OK |
| A43 | T8–T12 | Both modify `JobExecutor`; timer-start commits → metrics | F24, F14 |
| A44 | T9–T10 | `PartitionMaintenance`, `MaintenanceOptions`, the loop services → `DatabasePreparationService` (`EnsureAsync` at start), the `AddEngineWorkers` order | F5, F4 |
| A45 | T9–T11 | `DispatchOnceAsync`, harness `DispatchAsync` → `Two_dispatchers…`, the dispatcher crash test | F10 |
| A46 | T9–T12 | `GetBacklogAsync(now)`, `GetStatusAsync`, `OutboxDispatcher` modified → gauges and health | F13, F16, F20 |
| A47 | T10–T11 | `CancelAsync`, `SetVariablesAsync` → `Cancel_racing_with_completion_leaves_no_rows` | OK |
| A48 | T10–T12 | Exact `IHostedService` list test; both modify `Directory.Packages.props` and the extensions → `AddMetrics`/health checks | F23 |

## B. Each task against itself: tests specified vs code specified, files created vs files touched (12 rows)

| # | Task | Result |
|---|---|---|
| B1 | T1 Plan 1 hand-over | **Tests:** `Ext_attribute_on_unsupported_element…` fails today (`CheckExtensionAttributes` reports `InvalidAttribute` for `scriptTask`, and the default branch adds `UnsupportedElement`) and passes once the call leaves the default branch. `…supported_element_without_ext_attributes…` already passes; it is a guard. That matches Step 2. **CONTRACT texts:** all three match Core (`TimerSpec.ResolveFirst` throws on the first occurrence, `BoundaryTimerSupport.Next` stops later ones, `IncomingVariables` walks only objects and arrays, boundary `Fire` calls `AddToken` without the cap). **Files:** removing `Interval` breaks four more test call sites than listed, in a file that is not listed: **F7** |
| B2 | T2 Schema | **Tests:** `pg_tables` lists partitioned parents, so 12 tables. Nine data tables carry `tenant_id`. Reading the DDL gives 8 unique indexes (+1 for the default partition of `instance_summary`) against "at least 7". `job_owner` gives 23514. The Dapper test fails with the handler as specified: **F1**. **Files:** all created files are listed |
| B3 | T3 Definition store | Tests match the rules (latest-only hash comparison, uncached latest, cache by `(tenant, id)`). Files OK. Spec reading: F21 |
| B4 | T4 Instance store | Tests use only the state commands; `Processes`/`CoreRun` are created here. `Variables_survive_jsonb` holds: jsonb keeps `numeric` scale (`1.10`). OK |
| B5 | T5 Effect applier | **Tests:** the history expectations (`InstanceStarted, ElementActivated s, ElementCompleted s, ElementActivated t, UserTaskCreated`) match `RunContext`/`UserTaskBehavior` order. Timer jobs come out with retries 0 and handler NULL, and service jobs with `due_at` = now; both match the Core behaviors. `Alien : EngineEffect` can be declared outside Core (public abstract record). OK |
| B6 | T6 Command processor | **Tests:** the conflict test gives 3 commits; give-up with `MaxConflictRetries` 10 gives 11 commits, which the arithmetic of step 7 confirms. The unpaired-surrogate test cannot pass with `EnsureVariables` after `Execute`: **F2**. The key-length test goes through starts, but `PrepareStart` has no input check: **F8** |
| B7 | T7 Job executor | **Tests:** the backoff arithmetic matches (T0+10 s, then +20 s). The NaN result throws in `ToJsonString` (probe), so it counts as a failed attempt. Late completion lands on a stale `CompleteJob` → `Changed == false` → `ConsumeJobAsync` (Core `JobCommandHandler`). Harness handler: **F3**. The mandated swallow: **F11** |
| B8 | T8 Timer starts | **Tests:** checked against `TimerCycle` index arithmetic: R/PT1H gives T0+1h, then T0+2h; R5/PT1H gives T0+4h, T0+5h, then none; `R/9999-12-31T23:59:59Z/P1Y` hits the `AddMonths` overflow → `ExpressionEvaluationException` → `InvalidTimer`; v2 at T0+30m gives T0+2h30m. OK. **Files:** the rules log a warning but `Log.cs` is not in Files: F12 |
| B9 | T9 Outbox, history, partitions | **Tests:** the partition month math matches (2027-01 with 12 months drops 2025-10 to 2025-12). 50×(5+6) = 550 events matches Core's history per start and complete. Logging is assigned to a logger-less class: **F12**. The loops lack error handling: **F4**. `Concurrent_maintenance_runs_do_not_fail` asserts only "no exception": F9 |
| B10 | T10 Management, host | Two tests are specified with empty bodies: **F9**. `SchemaMigrator` is consumed but never registered: **F15**. The "first hosted service" claim holds (sequential `StartAsync` is the .NET 8+ default) |
| B11 | T11 Concurrency, crash | The rule "these tests use `realTime: true`" contradicts the CrashRecovery tests' `AdvanceAsync`: **F6**. `Dispatcher_crash_mid_batch…` never reaches the DELETE: **F10**. `Crash_between_handler_and_commit…` duplicates a T7 test: **F19** |
| B12 | T12 Observability | The gauges need `GetBacklogAsync(now)`, but `OutboxDispatcher` has no clock: **F13**. `Command_activity_carries_its_tags` listens on the static `ActivitySource`, which parallel test classes share; it must select the activity by `engine.instance_id` (note, not a finding). Health checks catch exceptions: F11 |

## C. Interfaces blocks that name Core types, against the real code (10 rows)

| # | Task | Core names used | Result |
|---|---|---|---|
| C1 | T1 | `TimerOccurrence`, `TimerCycle.TryFirstAfter`, `TimerSpec.ResolveFirst`, `ParseErrorCodes.UnsupportedElement/InvalidAttribute`, `BpmnXml.Wrap` (declares `ext:`) | The names exist. The three `src/` constructor calls are TimerCycle.cs:67 and TimerSpec.cs:83 and :95, as stated. The test call sites are incomplete: F7 |
| C2 | T3 | `BpmnParser.Parse(string) : ParseResult`, `ParseError(ElementId, Code, Message)`, `ProcessDefinition`, `IIdGenerator`, `GuidV7IdGenerator(TimeProvider)`, `BpmnParser(IExpressionCompiler)` | OK |
| C3 | T4 | `InstanceState`, `InstanceStatus {Active, Completed, Terminated, Cancelled}`, `EngineEffect`, `InstanceEnded(InstanceStatus FinalStatus, DateTimeOffset At)`, `InstanceStateSerializer.Serialize : byte[]` / `Deserialize(ReadOnlySpan<byte>)`, `ExecutionResult(State, Effects)` | OK |
| C4 | T5 | `UserTaskCreated(TaskId, TokenId, ElementId, Assignee, CandidateGroups, FormKey, CreatedAt)`, `UserTaskCompleted(TaskId, CompletedBy)`, `UserTaskCancelled`, `JobScheduled(JobId, Kind, ElementId, DueAt, HandlerType, Retries)`, `JobCancelled`, `IncidentRaised(IncidentId, ElementId, JobId, Code, Message)`, `IncidentResolved`, `HistoryRecorded(Kind, ElementId, TokenId, At, Data)`, `HistoryKind.*`, `IncidentCodes.NoMatchingCondition/JobFailed` | OK. Every field the effect and history tables read exists with that name |
| C5 | T6 | `ProcessExecutor.Execute(ProcessDefinition, InstanceState?, EngineCommand)`, `ProcessExecutor(TimeProvider, IIdGenerator)`, `ExecutionResult.Changed`, `ExecutionException.Code`, `ExecutionErrorCode.{InstanceNotActive, TaskNotFound, IncidentNotFound, InvalidVariables}`, all 8 command records with the stated signatures | OK. Core also throws `InstanceAlreadyStarted` and `UnknownStartEvent`, and `ArgumentException` for a definition mismatch; the plan passes them through correctly |
| C6 | T7 | `CompleteJob(Guid JobId, JsonObject? Variables)`, `FailJob(Guid JobId, string ErrorMessage)`, `FireTimer(Guid JobId)`, `Token.Wait`, `Token.WaitRefId`, `WaitKind.Job`, `InstanceState.Variables` | OK |
| C7 | T8 | `ProcessDefinition.TimerStartEvents : IReadOnlyList<StartEvent>`, `StartEvent.Timer : TimerSpec?`, `TimerSpec.ResolveFirst(EvaluationContext) : TimerOccurrence?` (throws `ExpressionEvaluationException`), `TimerOccurrence.DueAt/Cycle`, `TimerCycle(Start, Interval, Repetitions)`, `TryFirstAfter(DateTimeOffset, out TimerOccurrence?) : bool`, `IsoDuration(Years, Months, Days, Time)`, `ParseErrorCodes.InvalidTimer`, `EvaluationContext(JsonObject, DateTimeOffset)` (namespace `Engine.Core.Expressions`), `StartInstance(..., StartEventId)` | OK. `new EvaluationContext([], now)` compiles: `JsonObject` takes an empty collection expression, which Core itself uses |
| C8 | T10 | `RetryIncident(Guid IncidentId)`, `SetVariables(JsonObject Variables)`, `CancelInstance(string Reason)`; cancel writes `{reason}` into the `InstanceEnded` history data (`CancelInstanceHandler`) | OK |
| C9 | T11 | `WaitKind.UserTask/Job/Timer`, `Token.Boundaries[].JobId` (`BoundaryTimerRef.JobId`), `InstanceState.Incidents[].Id` | OK |
| C10 | T12 | `IncidentRaised.Code` | OK |

### Behavior the plan's tests assume from Core (12 rows)

| # | Assumption (task) | Core fact | Result |
|---|---|---|---|
| D1 | The start history order (T5, T9) | `Start` records InstanceStarted; `Run` records ElementActivated; `Leave` records ElementCompleted; `UserTaskBehavior` emits UserTaskCreated after the activation | OK |
| D2 | The complete history order: VariablesChanged(t), UserTaskCompleted, ElementCompleted t, ElementActivated e, ElementCompleted e, InstanceEnded (T9) | `MergeVariables(…, token)`, then `Emit(UserTaskCompleted)`, `Leave`, `Consume`, `EndInstance` (HistoryRecorded, then the InstanceEnded effect) | OK |
| D3 | A timer job has retries 0 and a NULL handler (T5) | `JobScheduled(…, Timer, …, null, 0)` | OK |
| D4 | A service job is due now (T5, T12) | `JobScheduled(…, ctx.Now, …)` | OK |
| D5 | The cancel reason is in the last history entry (T10) | `CancelAllAndEnd(Cancelled, {reason})` → `EndInstance` → HistoryRecorded(InstanceEnded, data) | OK |
| D6 | A state with `schemaVersion` 2 → `JsonException` (T6) | `InstanceStateSerializer.Deserialize` checks it after deserializing | OK |
| D7 | Core does not reject NUL, so the runtime must (T6, T7) | `IncomingVariables` checks only duplicate keys, finiteness and depth | OK, which is why `StorableText` exists |
| D8 | A parsed `"\ud800"` can be read as a string (T6 test) | It cannot: `InvalidOperationException` on `GetValue<string>`, and on name enumeration inside Core's `IncomingVariables.Members`, which catches only `ArgumentException` (probe) | **F2** |
| D9 | Retrying a JobFailed incident schedules a new job with the task's retries (T10) | `JobFailed` resumes at Enter; `ServiceTaskBehavior` emits `JobScheduled(newId, …, task.Retries)` | OK |
| D10 | An out-of-calendar cycle throws at deploy (T8) | `TryFirstAfter` returns false → `ResolveFirst` throws `OutsideTheCalendar` | OK |
| D11 | A stale `CompleteJob`/`FireTimer` gives `Changed == false` (T6, T7, T11) | `JobCommandHandler`/`FireTimerHandler` Resolve returns null → `Run` returns the input state with no effects | OK |
| D12 | Non-interrupting boundary tokens bypass the token cap (T1 text) | `BoundaryTimerSupport.Fire` calls `ctx.AddToken` without a check; `LeaveVia` checks `State.Tokens.Count` | OK |

## D. `CONTRACT.md` caller duties → the task that implements each (16 rows)

| # | Duty | Implemented by | Result |
|---|---|---|---|
| E1 | 1. Pass the definition the instance started on | T6 step 3 (`GetAsync(stored.DefinitionId)`); T8 firing (`GetAsync(job.DefinitionId)`) | OK |
| E2 | 2. Effects in order, in the state's transaction | T5 batch order (1)–(5), one transaction; T8 `CommitTimerStartAsync` | OK |
| E3 | 3. On conflict, re-read and re-execute; discard earlier effects | T6 step 7 restarts at step 2; `Conflict_reexecutes…` proves the first run's ids are never written | OK |
| E4 | 4. `ExecutionResult.State` is read-only | T6 rule; T5 reads `commit.State` only | OK |
| E5 | 5. Delete the job named by CompleteJob/FailJob/FireTimer even when unchanged | T5 `ConsumedJobId`; T6 step 4 and the missing-row rule; T7 step 1; T8 DELETE (or `JobGone`) | OK |
| E6 | 6. FailJob only when retries are used up | T7 (`Retries <= 1` → FailJob, else reschedule) | OK |
| E7 | 7. `InvalidVariables` on a job command is a failed attempt; on user commands, a caller error | T7 failure classes; T6 lets it propagate | OK |
| E8 | 8. Store the state with `InstanceStateSerializer`; `JsonException` refuses | T4/T6; T6 never catches `JsonException` (test included) | OK |
| E9 | 9 (added by T1). Variables come from `JsonNode.Parse` only | T7 step 4, for handler results only | **F17** |
| E10 | Errors: report an `ExecutionException` code | T6/T10 let it propagate; `PrepareStart` propagates `InstanceAlreadyStarted`/`UnknownStartEvent` | OK |
| E11 | Errors: job and timer commands on an ended or stale instance are not errors | T6 step 4 plus the missing-row rule (no row → consume, `Unchanged`) | OK |
| E12 | Errors: process problems are incidents | T5 incident rows; T10 `RetryIncidentAsync` | OK |
| E13 | Errors: any other exception is a bug; do not retry it blindly | T6 retries only Conflict; T7/K30 retries every other exception with capped backoff, forever | **F18** |
| E14 | Timers: timer start events are scheduled by the runtime with the same routine | T8 uses `ResolveFirst` and `TimerCycle.TryFirstAfter`, with the cycle in the payload | OK |
| E15 | Timers: a cycle with every occurrence past schedules nothing | T8: `ResolveFirst` null → not scheduled; `TryFirstAfter` null → no next job | OK |
| E16 | Timers: after an outage a cycle fires once and keeps to its grid | T8 `TryFirstAfter(max(now, job.DueAt))`; `Missed_occurrences_coalesce_into_one_start` | OK |

Rows checked: A 48 + B 12 + C 10 + behavior 12 + D 16 = **98**.

---

## Findings and proposed rulings

Each ruling is worded to paste into task briefs. Under "If wrong" is what it costs if the ruling turns out to be the wrong call.

### High

**F1 — Task 2: the Dapper type handler as specified is never used for `DateTimeOffset` parameters.**
`Pg.EnsureDapper` only calls `SqlMapper.AddTypeHandler`. Dapper keeps `DateTimeOffset` in its built-in type map. The probe on Dapper 2.1.35 showed that `LookupDbType` still returns `DbType.DateTimeOffset` with no handler, so a `+03:00` value reaches Npgsql unchanged and Npgsql rejects it. `Dapper_reads_and_writes_timestamptz_as_utc_DateTimeOffset` fails, and so does every Dapper write with a non-UTC value.
*Ruling:* "In `Pg`'s static constructor, call `SqlMapper.RemoveTypeMap(typeof(DateTimeOffset))` and `SqlMapper.RemoveTypeMap(typeof(DateTimeOffset?))` before `SqlMapper.AddTypeHandler(new UtcDateTimeOffsetHandler())`. The handler's `SetValue` sets `value.ToUniversalTime()`."
*If wrong:* if Dapper 2.1.100 changed this behavior, the extra calls are harmless no-ops.

**F2 — Task 6, also Tasks 7 and 10 and Plan 3: invalid UTF-16 in caller variables escapes as a 500, and the Task 6 surrogate test cannot pass.**
- A `JsonNode.Parse`d `"\ud800"` value throws `InvalidOperationException` when read as a string (probe). So does a property name that holds it, during enumeration.
- Core's `IncomingVariables.Members` catches only `ArgumentException`. A bad name therefore throws out of `ProcessExecutor.Execute`, before `StorableText.EnsureVariables`, which the plan runs after Execute.
- A bad value makes `EnsureVariables` itself throw `InvalidOperationException` instead of `InvalidVariables`.
*Ruling:* "`StorableText.EnsureVariables` runs **before** `Execute` for `StartInstance`, `CompleteUserTask` and `SetVariables` (caller input). It runs after `Execute` only for `CompleteJob`, whose variables Task 7 re-parses from `ToJsonString` output and which are therefore always readable. While walking names and string values it turns `ArgumentException` (duplicate key) and `InvalidOperationException` (invalid UTF-16) into `ExecutionException(InvalidVariables)` naming the JSON path."
*If wrong:* a second walk over the variables, which costs microseconds. Without the ruling, a lone-surrogate key from the API is a 500 (against Review Focus 4) and `Variable_with_unpaired_surrogate_is_InvalidVariables` stays red. A code-built lone surrogate in a handler result is silently written as U+FFFD by `ToJsonString`, not refused; accept that.

**F3 — Task 7, with Task 10: the harness's `RecordingHandler` cannot be registered through `AddServiceTaskHandler`.**
`AddServiceTaskHandler` registers a keyed *scoped* handler, and `JobExecutor` resolves the handler from a new scope for every job. A scoped `RecordingHandler` would be a new instance each time, so `h.Handler.Calls` and `h.Handler.Behavior` would never see a job.
*Ruling:* "`RuntimeHarness` creates one `RecordingHandler` and registers that instance with `services.AddKeyedSingleton<IServiceTaskHandler>("send-email", handler)`. `ScenarioTests` registers the same instance under `"erp.create-po"` through `configure`. `AddServiceTaskHandler` stays keyed-scoped and is exercised by `HostingTests`."
*If wrong:* none.

**F4 — Task 9, against Tasks 7 and 10: `OutboxDispatcherService` and `MaintenanceService` have no "log and continue" rule.**
Only `JobExecutorService` says "a round's exception is logged and the loop continues". .NET's default `BackgroundServiceExceptionBehavior` is `StopHost`. Task 9's own test shows that `DispatchOnceAsync` throws `PostgresException`, and K38 makes `DropExpiredAsync` throw on `lock_timeout` by design. So one transient error stops the whole worker host.
*Ruling:* "No `BackgroundService` lets an exception escape `ExecuteAsync`. Every round's exception, other than an `OperationCanceledException` at shutdown, is logged with a `[LoggerMessage]` method; the service then waits its `PollInterval` or `Interval` and continues. This applies to `JobExecutorService`, `OutboxDispatcherService` and `MaintenanceService`."
*If wrong:* none.

**F5 — Tasks 9 and 10, against Review Focus 5: a filled default partition blocks `EnsureAsync`, and with it host startup.**
K9 says a row in the default partition blocks creating the partition for its month: PostgreSQL refuses the `CREATE TABLE … PARTITION OF` with a check violation. `EnsureAsync` runs all its `CREATE`s in one transaction, so one blocked month aborts every month. `DatabasePreparationService.StartAsync` runs `EnsureAsync`, so after a missed month boundary the host can never start again. That contradicts Review Focus 5, under which a missing partition only degrades health.
*Ruling:* "`EnsureAsync` creates each partition under its own `SAVEPOINT`. A `CREATE` that fails with a check violation (23514) is rolled back to its savepoint and skipped; the others are still created and committed. After the commit, `EnsureAsync` throws one `InvalidOperationException` naming the skipped partitions. `DatabasePreparationService` fails startup only when `MigrateAsync` fails: it logs an `EnsureAsync` failure and lets the host start, and `engine-partitions` reports `Degraded`. `EngineMaintenance` treats the exception the same way, as F4 does."
*If wrong:* a blocked month is visible only through the health check and the logs, which is the design's own signal (K9).

**F6 — Task 11: the "realTime: true" rule contradicts the CrashRecovery tests.**
The rules say "these tests use real concurrency: `realTime: true`". Yet `Worker_that_dies…`, `Crash_between_handler_and_commit…` and `Timer_start_job_of_a_dead_worker…` use the `FakeTimeProvider` and `AdvanceAsync`, and `harness.Time` throws when `realTime` is set.
*Ruling:* "`realTime: true` applies to `InstanceContentionTests` and `JobRaceTests`. `CrashRecoveryTests` use the default fake-clock harness. Every Task 11 test still ends with `ConsistencyChecker.AssertAsync`."
*If wrong:* none.

### Medium

**F7 — Task 1: removing `TimerOccurrence.Interval` breaks more test call sites than the task lists.**
The three-argument constructor also appears at `TimerSpecTests.cs` lines 33, 38 and 56, and at `TimerCycleTests.cs:25`. Neither those lines nor `TimerCycleTests.cs` are in the task's Files list.
*Ruling:* "Task 1 also modifies `tests/Engine.Core.Tests/Timers/TimerCycleTests.cs`. Every `new TimerOccurrence(due, rem, x)` in the tests becomes `new TimerOccurrence(due, rem)` and keeps any `{ Cycle = … }` initializer. The expected count stays 912 + 2."
*If wrong:* none.

**F8 — Task 6: the start path skips step 1's input check.**
`ExecuteAsync` step 1 rejects an empty tenant and a long or unstorable key. `PrepareStart`/`StartAsync` list no such check, yet `Key_longer_than_128_characters_is_InvalidInput` (IdempotencyTests) runs through starts.
*Ruling:* "`PrepareStart` runs step 1's input check first (tenant not empty; key at most 128 characters and storable), so `StartAsync`, `ProcessEngine.StartAsync` and `TimerStartRunner` all get it."
*If wrong:* none.

**F9 — Tasks 10 and 9: tests that assert nothing.**
`SetVariables_on_an_ended_instance_reports_InstanceNotActive() { }` and `Cancel_reason_with_nul_is_InvalidInput() { }` have empty bodies. `Concurrent_maintenance_runs_do_not_fail` asserts only that nothing throws.
*Ruling:* "The bodies are:
(a) Complete a UserTask instance, then `SetVariablesAsync(Tenant, id, {a: 1})` → `ExecutionException(InstanceNotActive)`; `FindAsync` still says `Completed`.
(b) Start a UserTask instance, then `CancelAsync(Tenant, id, "a\0b")` → `EngineException(InvalidInput)`; the version stays 1 and the task row is still there.
(c) After the parallel maintenance runs, each expected partition exists exactly once (`pg_inherits`) and no exception was thrown."
*If wrong:* none.

**F10 — Task 11: `Dispatcher_crash_mid_batch_neither_loses_nor_duplicates_history` tests nothing mid-batch.**
A pre-cancelled token makes `DispatchOnceAsync` fail before it opens a connection, so outbox 20 / history 0 holds trivially.
*Ruling:* "Make the batch fail from inside. Add `ALTER TABLE history_event ADD CONSTRAINT boom CHECK (NOT (instance_id = '<last of the 20>' AND ordinal = 4))`, so the DELETE and most of the `COPY` run first. `DispatchOnceAsync` → `PostgresException`; outbox 20 rows, history 0. Drop the constraint; `DispatchAsync` → 100 events, `(instance_id, instance_version, ordinal)` unique."
*If wrong:* the test is about as strong as Task 9's `Failed_write_leaves_the_outbox_untouched`, which only adds runtime.

**F11 — Task 7, with Task 12: the plan mandates swallowed errors.**
Task 7 says "if the fallback `RescheduleAsync` fails too, it is swallowed". Task 12 says "health checks do not throw".
*Ruling:* "When the fallback `RescheduleAsync` fails, log a `[LoggerMessage]` warning with the exception and leave the job to its lease; do not rethrow. A health check catches an exception only to return `HealthCheckResult.Unhealthy(description, exception)`. No empty catch anywhere."
*If wrong:* none.

**F12 — Task 9, with Tasks 8 and 10: logging is assigned where no logger exists.**
Task 9 says "the unreadable row is counted as `SetAside` and the error is logged", inside `OutboxStore.DispatchHistoryAsync`. `OutboxStore(NpgsqlDataSource)` lives in `Engine.Persistence`, which has no logger or logging package. Tasks 8, 9 and 10 also log, but `src/Engine.Runtime/Log.cs` is not in their Files lists.
*Ruling:* "`OutboxStore` does not log. `DispatchResult.SetAside` carries the count, and `OutboxDispatcher` logs one error when it is above 0. Every Runtime log call is a `[LoggerMessage]` method in `src/Engine.Runtime/Log.cs`; Tasks 8, 9 and 10 may modify that file."
*If wrong:* the log names a count instead of each row; the set-aside rows themselves stay in the outbox for inspection.

**F13 — Task 12, against Task 9: `OutboxDispatcher` has no clock for the gauges.**
The gauges call `GetBacklogAsync(now)` at the end of each dispatcher round, but `OutboxDispatcher`'s constructor has no `TimeProvider`. Task 12 says only that `EngineMetrics` is added to it.
*Ruling:* "Task 12 adds `TimeProvider time` (as well as `EngineMetrics`) to `OutboxDispatcher`'s constructor and passes `time.GetUtcNow()` to `GetBacklogAsync`."
*If wrong:* none.

**F14 — Tasks 8 and 12, against Tasks 6 and 7: constructor changes break call sites the tasks do not list.**
Task 8 adds `TimerStartRunner` to `JobExecutor`'s constructor. Task 12 adds `EngineMetrics` to `JobExecutor`, `CommandProcessor` and `OutboxDispatcher`. Neither task lists `RuntimeHarness.cs` (`NewExecutor`) or `JobExecutorTests.cs` (`Handler_timeout_must_be_shorter_than_the_lease` builds a `JobExecutor`).
*Ruling:* "Neither tests nor production code call the constructors of `CommandProcessor`, `JobExecutor`, `OutboxDispatcher` or `TimerStartRunner` directly. They resolve them from DI or call `ActivatorUtilities.CreateInstance<T>(Services, extra args)`. `NewExecutor(workerId)` passes `Options.Create(new JobExecutorOptions { WorkerId = workerId, … })`."
*If wrong:* none.

**F15 — Task 10, with Task 6: registrations and packages no task assigns.**
`DatabasePreparationService` consumes `SchemaMigrator`, but no task registers it. The harness builds a `ServiceProvider` and needs `ILogger<T>`, so the test project needs `Microsoft.Extensions.DependencyInjection` and `Microsoft.Extensions.Logging`. Both packages are on the Global Constraints list but assigned to no task.
*Ruling:* "Task 10 adds `TryAddSingleton<SchemaMigrator>()` to `AddEngineRuntime`. Task 6 adds `Microsoft.Extensions.DependencyInjection` and `Microsoft.Extensions.Logging` (10.0.15) to the test project, and the harness calls `services.AddLogging()`."
*If wrong:* none.

**F16 — Task 9, against Task 12: set-aside rows count toward the outbox backlog.**
`GetBacklogAsync` does not say which `kind` it counts. If it counts `history_unreadable` rows, a single set-aside row ages forever, and `engine-outbox` turns `Unhealthy` for good after 5 minutes.
*Ruling:* "`GetBacklogAsync` (rows and oldest age) counts only `kind = 'history'`. Set-aside rows do not affect the outbox gauges or the health check; the dispatcher's SetAside log is their signal."
*If wrong:* a set-aside row is not alarmed by the health check, only logged (K37 already expects manual inspection).

**F17 — CONTRACT duty 9, Tasks 6, 10 and 1: only handler results are re-parsed.**
Task 7 re-parses handler results. `IProcessEngine`/`CommandProcessor` accept any `JsonObject` built in code, and no task documents duty 9 for those callers. A `JsonValue` wrapping a CLR object passes Core's check and then fails in `Serialize`, which surfaces as a bug, not as `InvalidVariables`.
*Ruling:* "Every `variables` parameter of `IProcessEngine` and `CommandRequest` documents, in XML doc, that its value must be built by `JsonNode.Parse` (CONTRACT 9). The runtime re-parses only handler results (Task 7). Plan 3's API parses request bodies and so complies."
*If wrong:* a careless in-process caller gets an exception from `Serialize` (a 500) instead of `InvalidVariables`. Re-parsing everything instead would cost a serialize and parse per command.

### Low

**F18 — Task 7/K30, against CONTRACT's "Any other exception is a bug. Do not retry it blindly".**
K30 retries every non-handler exception with capped backoff, forever and without an incident. That includes deterministic errors: an `ArgumentException` from a definition mismatch, a `JsonException` from a newer state schema, a `NotSupportedException`.
*Ruling:* "K30 stands as the reading of 'not blindly': exponential backoff capped at `RetryBackoffMax`. Each such failure is logged at Error with the exception, and Task 12's `engine.commands{outcome=failed}` makes it visible."
*If wrong:* a poison job is retried every 10 minutes forever (K30's stated cost).

**F19 — Task 11, against Task 7: a duplicated test.**
`Crash_between_handler_and_commit_reruns_the_handler_with_the_same_job_id` repeats the setup and assertions of Task 7's `Engine_failure_backs_off_without_consuming_retries`.
*Ruling:* "Task 11's version uses `ServiceThenTask(retries: 1)` and fails the FailJob commit (`BeforeCommit` throws when `commit.Effects` holds an `IncidentRaised`). First run: the handler runs once, there is no incident, and the job stays with retries 1. `AdvanceAsync(10s)`: the handler runs again with the same JobId, and exactly one JobFailed incident results."
*If wrong:* none; it covers a new path, the crash on the last attempt.

**F20 — Global Constraints, against Tasks 9 and 12: more than three cross-tenant scans.**
The Global Constraints allow three: job acquisition, outbox dispatch and maintenance. `OutboxStore.GetBacklogAsync` and `JobStore.GetOldestDueAsync` are also cross-tenant.
*Ruling:* "Monitoring scans (outbox backlog, job lag) belong to the 'maintenance' category; no other query is cross-tenant."
*If wrong:* none.

**F21 — Task 3, against spec 5.4: dedup compares only with the latest version.**
The spec says "the same hash deployed again opens no new version". Task 3 compares only with the latest version, so reverting to an older XML opens v3. This is not recorded among the plan's K decisions.
*Ruling:* "Latest-only comparison (Task 3 as written) is the reading of spec 5.4. Record it as a decision: returning an older version would leave `GetLatestAsync` pointing at the XML the user just replaced."
*If wrong:* a revert shows a new version number; behavior is otherwise identical.

**F22 — The plan deviates from binding spec sections (5.1, 5.12, 5.4).**
- K4: Runtime → Persistence, where spec 5.1 has only Persistence → Core.
- K21: the 256 KB cap applies only to commands that bring variables and grow the state, where spec 5.12 says "if exceeded the command is rejected".
- K7: `process_instance` has no `status` column; the spec 5.4 table has one but calls itself a draft.
*Ruling:* "The controller accepts K4, K21 and K7 as recorded deviations."
*If wrong:* a state can exceed 256 KB through token growth (bounded by 1000 tokens), and a consumer of Runtime always brings Persistence with it.

**F23 — Task 10, against Task 12: `AddHealthChecks` would break the exact hosted-service list test.**
`services.AddHealthChecks()` registers `HealthCheckPublisherHostedService`. If Task 12 calls it inside `AddEngineRuntime`, `Api_role_registers_no_worker_loops` (an exact `IHostedService` list) breaks.
*Ruling:* "`AddEngineRuntime` never calls `AddHealthChecks`. The host calls `services.AddHealthChecks().AddEngineChecks()` (Plan 3), and the tests do the same."
*If wrong:* none.

**F24 — Task 8, against Task 12: the timer-start path bypasses the metrics.**
Starts by timer (`PrepareStart` + `CommitTimerStartAsync`) do not go through `CommandProcessor.ExecuteAsync`/`StartAsync`. They are therefore missing from `engine.commands` and `engine.command.duration`, and their incidents from `engine.incidents.raised`.
*Ruling:* "Task 12 also modifies `TimerStartRunner.cs`. It records `engine.commands` (command `StartInstance`), `engine.command.duration` and `engine.incidents.raised` through the same `EngineMetrics` helpers that `CommandProcessor` uses."
*If wrong:* timer-started work is invisible in the command rate.

**F25 — Global Constraints, against `Directory.Packages.props`: `Microsoft.Extensions.TimeProvider.Testing` is already at 11.0.1.**
The Global Constraints say "Microsoft.Extensions 11 does not target net9.0 and is not used", yet the props file already pins `TimeProvider.Testing` 11.0.1.
*Ruling:* "The 11.x ban covers only the packages it lists. `Microsoft.Extensions.TimeProvider.Testing` stays at 11.0.1, which Plan 1 proved on net9.0."
*If wrong:* none.

**F26 — Global Constraints, against Task 11: who may touch Core.**
The Global Constraints say "only Task 1 touches Core". Task 11 says "fix the relevant file".
*Ruling:* "If a Task 11 test exposes a defect in `Engine.Core`, the implementer reports it with the failing test and stops. The controller decides on a separate `fix(core)` commit."
*If wrong:* none.

**F27 — Tasks 7, 9, 8 and 6: verbatim duplication the plan invites.**
- `JobExecutorService` and `OutboxDispatcherService` share an identical poll loop ("run once; if fewer than a batch, wait the interval").
- The exponential backoff appears twice: conflict backoff in Task 6, job backoff in Task 7.
- `CommitTimerStartAsync` repeats the state, effect and outbox batch commands of `CommitAsync`.
*Ruling:* "One internal poll-loop helper serves both services; Task 9 extracts it and modifies `JobExecutorService.cs`. One internal `Backoff.Exponential(base, max, n)` serves both backoffs, and the caller applies the jitter. `CommitTimerStartAsync` calls the same private batch-building method as `CommitAsync`."
*If wrong:* Task 9 touches one more file. Without the ruling, reviewers flag the duplicate loop and the duplicate batch builder.
