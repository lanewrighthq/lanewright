# Plan 2 final whole-branch review (310683b..17150d2)

Reviewer: Fable/high, read-only. Scope: `review-310683b..17150d2.diff` (21 commits), read in passes; every file
under `src/Engine.Persistence` and `src/Engine.Runtime` read in full at head, the Core changes read in the diff, the
test suites read selectively (infrastructure, concurrency, crash recovery, the Review Focus tests).

What I ran: `dotnet test BpmnEngine.slnx` once, at head, with no `DOCKER_API_VERSION` set. Result: Core 914/914,
Integration 378/378 (11 s), working tree still clean afterwards. Everything else below is from reading the code.
Where a finding is reasoned and not executed, it says so.

Line numbers are those of the files at head (`17150d2`).

---

## Strengths

- **The commit is one well-ordered batch with one decision point.** `PostgresInstanceStore.AppendCommit`
  (`PostgresInstanceStore.cs:154-198`) puts the version-guarded state write first, and `CommitCommands.Outcome`
  (`:293-297`) reads the outcome from row counts only, in the order P7 and P13 require: `Conflict`, then `JobGone`,
  then `DuplicateKey`. Nothing is inferred from an error path (P9). `CommitTimerStartAsync` reuses the same builder
  (F27), so there is one place where a commit is assembled.
- **Every lock is taken in one order.** The instance row is always the first row lock of a commit, a timer start
  takes the shared advisory lock before the job row, and the idempotency key is inserted last with
  `ON CONFLICT DO NOTHING`. I looked for a lock-order inversion between two commits, between a commit and a
  deployment, and between acquisition and a commit, and found none.
- **The lease fence is exact.** Acquisition returns `locked_until` as the database stored it
  (`JobStore.cs:20-23`), and both writers that act for a worker compare `locked_by` and `locked_until` for equality
  (`JobStore.cs:34`, `PostgresInstanceStore.cs:166`). This avoids the microsecond-rounding trap the Global
  Constraints warn about.
- **Exactly-once paths rest on the transaction, not on bookkeeping.** History is `DELETE … RETURNING` plus `COPY` in
  one transaction (`OutboxStore.cs:90-148`); a timer start is "delete the job, insert the instance, insert the next
  job" in one batch under the definition lock (`PostgresInstanceStore.cs:116-143`); the consumed job goes with the
  state write. No second table or dedup key is needed, and the ConsistencyChecker proves the result after every
  concurrency and crash test.
- **Failure handling is explicit and never silent.** There is no empty `catch` in `src/`. Each background loop goes
  through `PollingLoop` with `FailureBackoff` (F4, P15); the job executor separates "handler failed" from "engine
  failed" (K30) and logs both with the exception; a failed fallback reschedule is logged and left to the lease
  (F11).
- **All nine CONTRACT duties are honored and pinned** (table below).
- **Tests verify behavior, not mocks.** The suites run against PostgreSQL 17, interpose only at the one seam
  (`IInstanceStore`), and the crash tests fail the commit after it really went through
  (`CrashRecoveryTests.cs:113-161`). The five Review Focus tests exist under the names the plan gives and assert
  what the plan says.
- **Consistent, documented code.** XML docs state the "why" (isolation level, why a token is not passed to the
  shared definition load, why `RETURNING` is re-sorted). SQL is constant text with parameters only; no `now()` in
  SQL; table names are built only in `PartitionMaintenance`.

### CONTRACT duty coverage

| # | Duty | Where honored | Test that pins it |
|---|---|---|---|
| 1 | Same definition version | `CommandProcessor.cs:265` (by `stored.DefinitionId`) | `Instance_keeps_running_on_the_version_it_started_on` |
| 2 | Effects in order, one transaction | `EffectBatchWriter.cs:26-42` | `Effects_are_applied_in_list_order`, `Conflict_rolls_back_every_effect` |
| 3 | Conflict: re-read, re-execute, discard | `CommandProcessor.cs:82-107, 322` | `Conflict_reexecutes_on_fresh_state_and_discards_the_first_run` |
| 4 | `State` is read-only | by construction (`InstanceCommit.State`, store only serializes) | no dedicated test |
| 5 | Consumed job deleted even when unchanged | `CommandProcessor.cs:288-292, 347-351` | `Stale_job_command_deletes_the_job_row`, `Command_for_an_instance_whose_row_is_gone` |
| 6 | `FailJob` only when retries are used up | `JobExecutor.cs:366-376` | `Handler_failure_consumes_a_retry_and_backs_off`, `Last_failure_raises_a_JobFailed_incident` |
| 7 | `InvalidVariables` on a job command is a failed attempt | `JobExecutor.cs:257-265` | `Handler_result_with_nul_character_counts_as_failed_attempt` |
| 8 | `InstanceStateSerializer` only | `CommandProcessor.cs:268, 380-382` | `State_of_another_schema_version_is_refused_and_left_untouched` |
| 9 | `JsonNode.Parse` only | `JobExecutor.cs:305`; docs on `IProcessEngine` and `CommandRequest` (F17) | `Handler_result_that_is_not_json_counts_as_failed_attempt` |

Duty 5 holds only because the caller sets `CommandRequest.ConsumedJobId` next to the command's own job id; see M1.

### Rulings checked

P7–P16, F1–F27 and K1–K42 were checked against the code. I found no ruling that the code contradicts. Notes:
F5 is implemented with `BlockedPartitionsException`, a subclass of the `InvalidOperationException` the ruling names;
K15's assignee index is partial (`WHERE assignee IS NOT NULL`), which is a sound tightening.

---

## Issues

### Critical (Must Fix)

None found. I looked specifically for a lost or doubled state transition, a doubled timer start, doubled or lost
history, a job that is deleted while its token still waits, and a start-up path that can no longer start. Each
either cannot happen by construction or is pinned by a test.

### Important (Should Fix)

**I1. Timers share every slot with service handlers, so one slow downstream system stalls all timers.**
- **Where.** `JobExecutor.cs:85-135` (one `SemaphoreSlim(MaxConcurrency)` for every kind) and `JobStore.cs:13-24`
  (acquisition takes the oldest due jobs of any kind).
- **What happens.** A handler may hold its slot for `HandlerTimeout` (30 s). If 16 service jobs per worker hang on
  an external system, the loop waits at `slots.WaitAsync` (`:93`) and acquires nothing. When the slots free, the 16
  oldest due jobs are taken, and with a service backlog those are service jobs again. Timers and timer starts,
  which have no handler and cost three round trips, wait behind the whole backlog. P12 fixed "a round waits for
  its slowest handler"; `Slow_handler_does_not_delay_a_due_timer` passes because 15 slots are free.
- **Why it matters.** Spec 5.12 sets timer drift p99 < 2 s. An operator expects an outage of one mail server not
  to stop every boundary timer of every tenant. `engine-jobs` would report it, but only after the damage.
- **Fix.** Give timers their own lane: a kind filter on `AcquireSql` (`AND kind = ANY($5)`) and two loops (or two
  semaphores) in the executor, `Timer`/`TimerStart` in one and `Service` in the other. `job_due` then wants to be
  `(kind, due_at)` or two partial indexes (a `0002` migration).
- **When.** This does not block Plan 3. It must be decided before Plan 5 measures timer drift, and it changes the
  loop that Task 7's N1 says is under-tested, so add that test with it. Reasoned from the code; not reproduced.

**I2. Runtime knows Persistence's schema and Npgsql's error codes (ledger: Task 6 M2). Confirmed.**
- **Where.** `CommandProcessor.cs:6` (`using Npgsql`), `:29-30` (`"process_instance_pkey"`), `:178-185`
  (catches `PostgresException` by constraint name). The same leak, not in the ledger: `EngineMaintenance.cs:5, 62`
  catches `PostgresException` with `LockNotAvailable`, while the sibling call `EnsureAsync` already translates to
  `BlockedPartitionsException`.
- **Why it matters.** Renaming the key, or any change that makes the violation surface under another name, loses
  P8 silently. `IInstanceStore` is the seam K4 promised; an Npgsql type crossing it defeats that.
- **Smallest fix.**
  1. `PostgresInstanceStore.cs:231-234`: add `ON CONFLICT (tenant_id, id) DO NOTHING` to the start insert. A second
     start then affects 0 rows and `CommitCommands.Outcome` already answers `Conflict`.
  2. `CommandProcessor.StartOnceAsync`: delete the `catch`, the constant and the `using`. In the `Conflict` arm
     (`:202`) return `Duplicate` when `AppliedKeyAsync` finds the key, otherwise throw `AlreadyStarted`.
  3. `PartitionMaintenance.DropExpiredAsync`: catch 55P03 and throw `BlockedPartitionsException`;
     `EngineMaintenance` catches that. `Drop_gives_up_when_the_table_is_locked` changes its expected type.
  This is the P9 style applied to P8, and it removes an exception from the start path. The frozen-clock edge of
  Task 6 M1 (a repeated straight-through start) stays as it is; see the triage.

**I3. The history effect-type list is written twice (ledger: Task 5 M2). Confirmed.**
- **Where.** `HistoryPayload.cs:114-115` (`IsEvent`) and `:119-175` (`WriteEvent`'s `switch`, whose `default`
  writes nothing).
- **Why it matters.** A case added to `WriteEvent` only: a commit whose sole event is the new kind writes no outbox
  row, and its history is lost without an error. A case added to `IsEvent` only: an empty `events` array is
  written. The ConsistencyChecker would catch the first only if a test happens to produce such a commit.
- **Smallest fix.** `WriteEvent` returns `bool` (`false` in `default`); `Write` counts and returns `null` when the
  count is 0; delete `IsEvent`. `A_command_without_history_writes_no_outbox_row` keeps pinning the `null` case.

**I4. `ProcessReader` repeats the `ext:` check in 12 branches (ledger: Task 1). Confirmed.**
- **Where.** `src/Engine.Core/Parsing/ProcessReader.cs:82, 87, 91, 95, 99, 103, 107, 111, 115, 119, 123, 131`.
- **Why it matters.** A thirteenth element type (phase 2 has six) that forgets the line accepts misspelt `ext:`
  attributes without a word, which is the anti-goal "silent acceptance at deploy".
- **Smallest fix that keeps the order of the reported errors.** Let the `switch` choose the reader, then check
  once:
  ```csharp
  Action? read = element.Name.LocalName switch
  {
      "documentation" or "extensionElements" or "laneSet" or "textAnnotation" or "association" or "group" => static () => { },
      "incoming" or "outgoing" when scopeId is not null => static () => { },
      "sequenceFlow" => () => ReadSequenceFlow(element, scopeId),
      // … one line per element, as today …
      _ => null,
  };
  if (read is null) { /* DeclareUnsupported, SkipContent, Report — as today */ return; }
  CheckDefaultFlow(element, containerId);
  CheckExtensionAttributes(element, containerId);
  read();
  ```
  The ledger's "one call after the switch" would report an element's `ext:` error after its own errors; tests may
  pin the order. Moving `CheckDefaultFlow` below the `null` test also closes the other Task 1 minor
  (`InvalidDefaultFlow` on an unsupported element) for free. This is a `fix(core)` commit (F26).

### Minor (Nice to Have)

**M1. The consumed job id is given twice and CONTRACT 5 depends on the caller remembering.**
`CommandRequest.cs:20` next to `CompleteJob.JobId` / `FailJob.JobId` / `FireTimer.JobId`; set by hand at
`JobExecutor.cs:383-388`. A `FireTimer` sent through the public `ExecuteAsync` without `ConsumedJobId` leaves its
row, and on a gone instance it throws `InstanceNotActive` instead of being a no-op (`CommandProcessor.cs:347`). A
lease without an id is ignored. Fix: derive the id in the processor
(`command switch { CompleteJob c => c.JobId, FailJob f => f.JobId, FireTimer t => t.JobId, _ => null }`) and drop
the property; keep `ConsumedJobLease`.

**M2. "Which commands bring variables" is encoded in four places.** `CommandProcessor.cs:129` (start),
`:234-252` (`CompleteUserTask`, `SetVariables`), `:295-298` (`CompleteJob`, after the run), `:421-422`
(`BringsVariables`, all four). A phase-2 command with variables (message correlation) must be added to each, or it
skips the storable-text check (a 500) or the size cap. Fix: one `static JsonObject? VariablesOf(EngineCommand)`
used by all four.

**M3. The executor re-implements Core's "who waits for this job" test.** `JobExecutor.cs:242` is
`JobCommandHandler.cs:17` copied. If phase 2 changes how a token waits for a job (multi-instance), the executor
deletes live job rows without running the handler and the instance waits forever with no incident. Fix: a public
`InstanceState.AwaitsJob(Guid)` in Core used by both (a `fix(core)` commit); until then a comment on both lines.

**M4. Shutdown leaves every in-flight job leased for up to 60 s.** `JobExecutor.cs:183-186, 221-225`. On each
rolling deploy the jobs a stopping worker holds, timers included, wait out the lease. Fix: on shutdown give the
lease back (`locked_by = NULL`, same `due_at`, no attempt counted), with `CancellationToken.None` as
`GiveBackAsync` already does.

**M5. Abandoned handlers are unbounded and not measured.** `JobExecutor.cs:326-335`. A handler that ignores its
token loses its slot but keeps its thread; with retries each attempt adds one. Only log 1006 shows it. Fix: an
up-down counter `engine.jobs.abandoned` (Task 7's review asked Task 12 for it), and consider refusing new work
of that handler type while more than N are abandoned.

**M6. Options are validated in four styles and none at start-up.** `CommandProcessor.cs:404-417`,
`JobExecutor.cs:417-434`, `OutboxDispatcher.cs:28-31`, `MaintenanceOptions.cs:22-38`,
`EngineHealthChecksBuilderExtensions.cs:16-19`. An API-only host with a bad `CommandProcessorOptions` starts and
fails its first request. Fix: one `Validated()` on each options class (as `MaintenanceOptions` has), wired with
`AddOptions<T>().Validate(…).ValidateOnStart()` in `AddEngineRuntime`.

**M7. The outbox gauges freeze while dispatching fails, and are refreshed too often while it works.**
`OutboxDispatcher.cs:42-58`: the backlog is measured only after a successful batch (Task 12 M3), and then after
every batch, which is a 10 000-row scan per round under backlog (`OutboxStore.cs:66-69`). Fix: measure in a
`finally`, at most once every few seconds.

**M8. Telemetry outcomes mislead in two cases (Task 12 M1, M2).** `CommandTelemetry.cs:40-45` counts
`OperationCanceledException` as `failed`; once Plan 3 passes `HttpContext.RequestAborted`, every aborted request
and every rolling deploy looks like failures. `ProcessEngine.cs:23-28` throws `InvalidInput` and
`DefinitionNotFound` before any telemetry scope opens. Fix: a `cancelled` outcome; open the scope in
`ProcessEngine.StartAsync` or count in the API.

**M9. An unstorable tenant or definition key reaches SQL.** `CommandProcessor.cs:208-213` checks the tenant only
for empty; `ProcessEngine.cs:26` sends `definitionKey` to `GetLatestAsync` unchecked. A U+0000 in either would come
back as a `PostgresException` (22021), which Review Focus 4 says must never happen for caller text. Kestrel rejects
NUL in a path and the tenant comes from a signed token, so this is defense in depth. Fix: `IsStorable(tenantId)`
in `EnsureInput`; an unstorable key is `DefinitionNotFound`. Reasoned, not executed.

**M10. Idempotency keys are tenant-wide and carry no fingerprint of the request.**
`PostgresInstanceStore.cs:183-195`, `CommandProcessor.cs:332-335`. A key reused for a different command or target
returns `Duplicate` with the first instance's id and silently does not run the second command. The spec is silent;
a client would expect an error or a per-operation scope. Fix in Plan 3 without a schema change: prefix the stored
key with the operation and target (`complete:{taskId}:{key}`). Also `CommandProcessor.cs:199-200`: if the key row
vanished between the rollback and the lookup, `Duplicate` carries the id of an instance that was not stored;
throw `TooManyConflicts` there instead.

**M11. Unbounded caches and queue indexes.** `DefinitionStore.cs:30` keeps every parsed definition of every tenant
for the life of the process. `0001_initial.sql:95` indexes every outbox row, so rows set aside stay under every
`TakeSql` scan (`OutboxStore.cs:53-58`); a partial index `WHERE kind = 'history'` avoids that.
`HistoryPayload.cs:72` copies the buffer although `Pg.Jsonb` takes a `ReadOnlyMemory<byte>`. All three are Plan 5
material.

**M12. A handler that kills its process is retried forever.** Acquisition (`JobStore.cs:13-24`) does not count an
attempt, so a job whose handler crashes the worker is taken again after each lease, on every node, with no
incident. Fix: count lease expiries (`attempts + 1` when a job is taken with a non-null `locked_until`) and fail the
job into an incident past a limit.

**M13. The public surface is wider than Plan 3 needs.** `CommandProcessor.PrepareStart`, `TimerStartRunner`,
`JobExecutor.RunOnceAsync`, `OutboxDispatcher`, `EngineMaintenance` are public, and `CommandStatus`
(`IProcessEngine.cs:6-22`) exposes `Unchanged` and `JobGone`, which no `IProcessEngine` call returns. Make the
orchestration classes `internal` (the tests already have `InternalsVisibleTo`) before a second consumer appears.

**M14. Flakiness risks on a slower CI.**
- `JobRaceTests.cs:165-167` asserts that `JobHandlerAbandoned` and `JobLeaseLost` were logged, which depends on a
  1.3 s stall overlapping a 2 s lease on the real clock. It is likely, not certain.
- `JobRaceTests.cs:37-44` bounds every race at 30 s; `Eventually` defaults to 10 s. Both passed here in 11 s for the
  whole suite, with wide margins. A shared CI runner with a slow disk is where to watch them.
- 500 server connections against 30 per test database (`PostgresFixture.cs`, `TestDatabase.cs:12`) holds up to
  about 16 parallel classes at full pools.

**M15. Task 7 N2 is still open.** `JobExecutor.cs:322-325`: a handler that faults between the timeout and the
`IsCompleted` check is released without its exception being read. Harmless; log it in that branch.

---

## DRY pass

Method: I compared every SQL constant across `Engine.Persistence`, every `switch` over effect or command types,
every loop and `try`/`catch` shape in `Engine.Runtime`, and every `using` of a lower layer in a higher one.

**Already single-sourced (checked, nothing to do):** the poll loop and `FailureBackoff` (three services and the
executor), `Backoff.Exponential` (conflicts, jobs, loops), the commit builder (`AppendCommit` for both commits),
`DeleteJobSql` (effect, consume, timer start), `TimerStartJobs.Insert` (deploy and firing), `DefinitionLock`,
`MaintenanceOptions.Validated` (two callers), `LagResult`, `StorableText`, all log messages in `Log.cs`.

| # | Duplication | Where | Matters? | Smallest fix |
|---|---|---|---|---|
| D1 | `ext:` check in 12 branches (ledger) | `ProcessReader.cs:82-131` | Yes: silent acceptance if a new branch forgets it | I4 |
| D2 | History effect types listed twice (ledger) | `HistoryPayload.cs:114-115` and `:119-175` | Yes: silent history loss | I3 |
| D3 | Runtime knows a constraint name and SQLSTATEs (ledger, plus one more) | `CommandProcessor.cs:6, 29-30, 178-185`; `EngineMaintenance.cs:5, 62` | Yes: P8 lost silently on a rename; seam K4 bypassed | I2 |
| D4 | Consumed job id beside the command's own job id | `CommandRequest.cs:20`, `JobExecutor.cs:383-388`, commands in Core | Yes: CONTRACT 5 depends on the caller | M1 |
| D5 | Variable-bringing commands in four lists | `CommandProcessor.cs:129, 234-252, 295-298, 421-422` | Yes, from phase 2 on | M2 |
| D6 | "Token waits for job" predicate in Core and Runtime | `JobExecutor.cs:242`, `JobCommandHandler.cs:17` | Yes, from phase 2 on: live jobs deleted silently | M3 |
| D7 | Command telemetry wrapper three times; "count incidents if committed" three times; `CommitOutcome` → `CommandResult` mapped twice | `CommandProcessor.cs:56-73, 152-166`, `TimerStartRunner.cs:45-57`; `CommandProcessor.cs:187-190, 309-312`, `TimerStartRunner.cs:72-75`; `CommandProcessor.cs:196-204, 314-326` | Moderately: the outcome classification must stay equal in three places | `EngineMetrics.TrackAsync(tenant, name, Func<CommandTelemetry, Task<(T, CommandStatus)>>)`; one private `CommitAsync` in the processor that commits and counts |
| D8 | Job SQL fragments: "due and free" predicate twice; lease fence twice; the lease is a `JobLease` for commits and `(AcquiredJob, workerId)` for reschedule | `JobStore.cs:16` and `:28`; `JobStore.cs:34` and `PostgresInstanceStore.cs:166`; `JobExecutor.cs:368, 387, 402` | Moderately: the health check must measure what acquisition takes, and both fences must stay equal | One `const` for each fragment in `JobStore` (make "now" `$1` in both statements); `AcquiredJob.Lease` filled from `RETURNING j.locked_by, j.locked_until`, used by both writers; move the fenced delete next to `DeleteJobSql` |
| D9 | Outbox insert in two classes | `EffectBatchWriter.cs:37`, `OutboxStore.cs:204` | Little: a new outbox column needs both | An `internal const` on `OutboxStore`; the second appends `RETURNING id` |
| D10 | Instance projection three times (read by ordinal); summary insert twice; "latest version" query twice | `PostgresInstanceStore.cs:16-31`; `:259-261` and `:277-279`; `DefinitionStore.cs:62-65` and `:149` | Little | A `const InstanceColumns`; leave the other two |
| D11 | Options validated in four styles | see M6 | Moderately | M6 |
| D12 | Health-check `try`/`catch` four times; `IsDBNullAsync ? null : Get…` nine times; hand-written reader loops for plain row reads | `Health/*.cs`; `HistoryStore.cs:32-35`, `JobStore.cs:59-67, 87`, `OutboxStore.cs:166`; `HistoryStore.cs:23-38`, `PartitionMaintenance.cs:234-241` | Little. The Global Constraints ask for Dapper where a row maps to a record; `HistoryStore.ReadAsync` and `PartitionsOfAsync` are such reads (`AcquireAsync` is hot and may stay raw) | A `HealthProbe.RunAsync(description, probe, ct)`; two `Pg` reader extensions, or Dapper in `HistoryStore` |
| D13 | Advisory lock plus `lock_timeout` preamble twice; savepoint try/release/rollback twice | `PartitionMaintenance.cs:86-90` and `:139-143`; `PartitionMaintenance.cs:97-113`, `OutboxStore.cs:130-141` | Little | A private `BeginLockedAsync`; leave the savepoints |
| D14 | `Pg.EnsureDapper()` must be called from every class that uses Dapper | `SchemaMigrator.cs:30`, `DefinitionStore.cs:32`, `PostgresInstanceStore.cs:33`, test harness | Moderately: a class that forgets it works until a non-UTC offset arrives | Route Dapper calls through two `Pg` wrappers (`QueryAsync`, `ExecuteAsync`), so the static constructor always runs |
| D15 | Test helpers: `Ct` in 21 files, `T0` in 6 (two as literals), `StartManyAsync` twice, `ScalarAsync` twice | `tests/Engine.Integration.Tests/**` | Little | `T0` from `RuntimeHarness.StartTime` everywhere; `StartManyAsync` into `RuntimeHarness` |

D1–D3 are the ledger's three and should be fixed now. D4–D6 are cheap and guard real failure modes; I would do
them in the same pass. D7–D15 can ride along with the next change to each file.

---

## Deferred-minor triage

Every ledger line that says "deferred" or "accepted limitation", in ledger order.

| Ledger line | Item | Status at head | Before Plan 3? | Why |
|---|---|---|---|---|
| Task 1 | `ext:` check in 12 branches | open | **Fix now** | I4; the user asked for it |
| Task 1 | Unsupported element with `default=` also gets `InvalidDefaultFlow` | open (`ProcessReader.cs:76`) | Rides with I4 | Falls out of the same refactor; otherwise it only matters when Plan 4 shows deploy errors |
| Task 3 | No test that a cancelled caller leaves other waiters of a shared load alone | open | Can wait | The design is right (`DefinitionStore.cs:241` takes no token). Add the test when Plan 3 adds read methods to this class |
| Task 3 | Unlock-failure masking and `DOCKER_CONTEXT` skip untested | open | Can wait | An error-on-error path and test infrastructure |
| Task 4 | M1 partition-routing test has no contrast; M3 no `Terminated` case; M4 extra file | open | Can wait | M1 is covered from the maintenance side (`PartitionTests`, `HistoryTests`); M3 is the same code path; M4 is benign |
| Task 4 | M2 **accepted limitation**: id reuse on a first-command ending | open | Can wait, **with a Plan 3 constraint** | Safe only while no caller supplies instance ids. Plan 3 must not accept a client-chosen instance id; if it ever does, add `WHERE NOT EXISTS (…)` to the first-command summary insert |
| Task 5 | M1 P7 only while the stale batch runs cleanly | closed by P10 | — | `IInstanceStore.cs:135-138`; `A_failed_commit_is_never_resubmitted` |
| Task 5 | M2 history list written twice | open | **Fix now** | I3 |
| Task 5 | M3 `Pg.cs` outside the file list | benign | — | |
| Task 5 | M5 list-order test misses "inserts before deletes" | open | Can wait | The writer is one ordered loop (`EffectBatchWriter.cs:26-32`); add the case when the file is next touched |
| Task 6 | Concern 2 / M1 repeated straight-through start (**accepted limitation**) | open | Can wait | Same as Task 4 M2. I2's fix does not change it |
| Task 6 | M2 Runtime knows a schema detail | open | **Fix now** | I2 |
| Task 6 | M3 `CommandProcessorOptions` not validated | done in `1cef021` | — | `CommandProcessor.cs:404-417`; style see M6 |
| Task 6 | M4 no conflict-retry test with variables | open | **Add with the fix commit** | Plan 3 makes "completion with variables" the common path, and a retry reuses the same `JsonObject`. It works because Core clones; one ten-line test pins that |
| Task 6 | M5 extra files | benign | — | |
| Task 7 | N1 production loop's slot accounting not tested for bound and shutdown | partly covered since (`Two_dispatchers_and_two_executors…` runs `RunAsync` to cancellation) | Can wait until I1 | I1 rewrites this loop; write the bound test then |
| Task 7 | N2 unobserved handler exception | open | Can wait | M15; harmless |
| Task 7 | N3 real-time wait in a test | open | Can wait | Style |
| Task 9 | M1–M3 | done by P15 in `411a4ac` | — | Verified: `PollingLoop.cs:35-39`, `OutboxStore.cs:84-87, 126-142`, `EngineMaintenance.cs:54-65`, `PartitionMaintenance.cs:50, 90` |
| Task 10 | M1, M3, M4 | done in `7e35e96` | — | Verified: `JobExecutor.cs:88, 112-118`, `DatabasePreparationService.cs:30` |
| Task 10 | M2 up to 500 savepoints in the fallback (accepted) | open | Can wait | Runs only after a batch already failed. Plan 5 should run the fallback once under load, or cap its batch at 64 |
| Task 11 | M1, M2 | done in `13a7810` | — | Verified: `JobRaceTests.cs:37-44` and `Short_leases_and_stalling_handlers…`. Residual: M14 |
| Task 12 | M1 refused starts not counted | open | Can wait | Plan 3's API can count its own rejections |
| Task 12 | M2 cancelled command counts as `failed` | open | **Fix in Plan 3** | The API passes the request-aborted token; without the fix every client abort is a "failure" (M8) |
| Task 12 | M3 outbox gauges freeze | open | Before Plan 5 | Dashboards and alerts are built on these gauges there (M7) |
| "User asked…" | Fix the three duplication minors | open | **Fix now** | I2, I3, I4 |

---

## Declined to judge

- Core's BPMN semantics beyond the three Core files in the diff: Plan 1's review owns them.
- The arithmetic of `TimerCycle` (grid, `Rn`, calendar steps): Plan 1; only its use here was checked.
- K4 (Runtime → Persistence), K7 (no `status` column), K21 (cap only for growing, variable-bringing commands):
  recorded deviations, accepted in F22.
- K20, clock skew between nodes firing a timer early or ending a lease early: accepted with its cost.
- K30/F18, a deterministic engine failure retried forever every 10 minutes: accepted with its cost.
- F21, dedup against the latest version only: accepted reading of spec 5.4.
- `net9.0` instead of .NET 10: R19.
- Authentication, authorization, HTTP status mapping, OpenAPI: Plan 3.
- Task, incident and definition queries, and task claim: not in Plan 2's scope (K15); listed under
  Recommendations.
- Search by variable (`instance_search`): K16.
- External workers, messages, call activities, multi-instance: phase 2 of the spec.
- Measured throughput and latency: Plan 5. Round trips and indexes below are counted from the code, not measured.
- A connection pooler in transaction mode (which breaks the migrator's session advisory lock) and read replicas:
  the spec names neither as a deployment target.
- The process-wide Dapper `DateTimeOffset` handler affecting a host's other Dapper code: documented under P5.
- History as a legal audit record, and personal data in history payloads: the spec calls history operational.
- Tests building `JsonObject` in code with primitives (CONTRACT 9 says `Parse` only): harmless for primitives.
- The Docker API negotiation internals: test infrastructure under P3; it worked here.

---

## Recommendations

### For Plan 3 (API and host)

1. **Start with one small fix commit:** I2, I3, I4, plus M1, M2 and the Task 6 M4 test. They are mechanical and
   touch the seams Plan 3 builds on.
2. **Put the read side in `Engine.Persistence`, not in the API.** Plan 2 gives the API `IProcessEngine`,
   `IInstanceStore.FindAsync` and `HistoryStore.ReadAsync`. Spec 5.9 also needs:
   - a task store: list by assignee (keyset paging on `user_task_assignee`), list by candidate group, get one task
     for the authorization check, and claim as a guarded `UPDATE … WHERE assignee IS NULL`. The assignee lives
     only in the `user_task` row, not in the instance state, so claim needs no Core command; decide whether a claim
     writes a history row;
   - an incident list (`incident_created` is there for it);
   - definition by key and version, and its XML (`DeployedDefinition` carries neither the XML nor `deployed_at`);
   - an instance's variables, and paging for history (`ReadAsync` returns everything);
   - a `0002` migration if the group query needs it: `user_task_candidate_groups` has no `tenant_id`, so it scans
     every tenant's groups and filters.
3. **Never accept a client-chosen instance id** (Task 4 M2).
4. **Scope idempotency keys per operation and target** before storing them (M10), and document the 24 h window.
5. **Map the two closed error sets once** (K24): `TooManyConflicts` is retryable (409 or 503 with `Retry-After`),
   `Duplicate` returns the first result's body, `JsonException` from a newer state schema and Npgsql failures are
   5xx. `Unchanged` and `JobGone` never reach a client.
6. **Host wiring Plan 2 leaves open:** role flags; `AddHealthChecks().AddEngineChecks()` (F23); `AddMeter` and
   `AddSource` with the names in `EngineTelemetry`; binding the five options classes with `ValidateOnStart` (M6);
   the default tenant constant `"default"`, which exists nowhere in `src/` yet; a host-built `NpgsqlDataSource`
   with `Max Auto Prepare` set (every SQL text is constant, so this removes a parse per statement), a pool sized
   per role, and Npgsql tracing.
7. **Check the tenant and path key for storable text at the edge** (M9), and give cancellation its own outcome
   (M8) before the API passes request tokens down.
8. **Shutdown:** set the host's shutdown timeout with the 30 s handler timeout in mind, and release leases on stop
   (M4).

### For Plan 5 (load test)

Counted from the code, per command, without an idempotency key:

| Path | Round trips | Pool rents |
|---|---|---|
| User command (complete, set variables, cancel) | 3: load, `BEGIN`+batch, `COMMIT` | 2 |
| Start by key | 3: latest version (K25), batch, `COMMIT` | 2 |
| Timer | 3, plus a shared acquisition | 2 |
| Service job | 4: snapshot load (K32), load, batch, `COMMIT`, plus a shared acquisition | 3 |
| Keyed duplicate | +1 (key lookup) | +1 |

At 4000 commands/s that is about 12 000 to 14 000 round trips/s plus the dispatcher.

1. **Collapse the commit to one round trip** (K18's own candidate): a batch sent without an explicit transaction already runs as one implicit
   transaction; the open question is how a stale version aborts it.
2. **Decide I1** (a timer lane) and measure timer drift with a hung handler type, not only with healthy ones.
3. **Queue-table hygiene.** `job`, `outbox`, `user_task` and `process_instance` are churned at the command rate:
   set fillfactor and autovacuum per table, try `lz4` TOAST compression for `state` (an 8 KB state is rewritten on
   every command), and make the outbox index partial (M11).
4. **Run one scenario with a key on every command.** `idempotency_key` then grows by about 345 million rows a day
   under a random-key primary key, and is emptied by hourly 10 000-row deletes (`EngineMaintenance.cs:67-71`).
   If that hurts, partition the table by time and drop partitions, as history does.
5. **Fairness.** Acquisition is first-due-first across tenants (`JobStore.cs:17`); measure one tenant with a
   backlog against another's timers.
6. **Dispatcher.** One outbox row per command means 4000 rows/s; measure a single dispatcher at batch 500, and
   stop measuring the backlog after every batch (M7).
7. **Conflict rate with 10 parallel branches,** and the cost of a wasted run (load, execute, batch, rollback).
8. **`FindAsync` on an ended instance** probes every monthly partition of `instance_summary` (K8), and so does
   `MissingInstanceAsync` for a late user command.
9. **Crash loops** (M12) and **abandoned handlers** (M5): add the metric before the test, so the test can see them.
10. **Watch the real-time tests** on the CI runner (M14).

---

## Assessment

**Ready to build Plan 3 on?** With fixes

**Reasoning:** No Critical issue: the commit, lease, timer-start and history paths are correct by construction and
pinned by real-database concurrency and crash tests, and the suite is green at head. Before Plan 3 starts, fix the
three duplication items the user asked for (I2, I3, I4) in one small commit; I1 (timers starving behind slow
handlers) needs a ruling and must be settled before Plan 5.

Counts: Critical 0 / Important 4 / Minor 15. DRY items: 15.
