# Task 7 report: job executor

**Status:** DONE · **Commit:** `2f1aa07 feat(runtime): job executor with leases, handler retries and backoff`

## What was built

### `Engine.Persistence.Jobs`

- **`StoredJobKind` and `AcquiredJob`**: as the brief gives them, with XML docs.
- **`JobStore.AcquireAsync`** runs one statement: the brief's `WITH due AS (… ORDER BY due_at LIMIT … FOR UPDATE SKIP LOCKED) UPDATE … RETURNING`.
  - It is cross-tenant, one of the three scans the Global Constraints allow.
  - Its parameters are positional: worker, `now` (UTC), the lease as an `interval`, and the limit.
  - It reads with plain Npgsql and parses `kind` with `Enum.Parse<StoredJobKind>`. The payload is read as `payload::text`.
  - `RETURNING` has no order, so the result is sorted in memory by `(DueAt, Id)`.
- **`JobStore.RescheduleAsync`** is fenced: `WHERE tenant_id AND id AND locked_by = @worker AND locked_until = @lockedUntil`.
  - `@lockedUntil` is `AcquiredJob.LockedUntil`, the value the database returned. Comparing it by equality is safe: it is not an in-memory time.
  - It returns `false` when the lease is no longer this worker's, or the job is gone.

### `Engine.Runtime.Jobs`

- **`ServiceTaskContext`, `IServiceTaskHandler`, `JobExecutorOptions`**: as the brief gives them, with documented defaults. The docs say `JobId` is the handler's idempotency key and that `Variables` is a copy.
- **`JobExecutor`** has an explicit constructor (the brief's parameter list). It throws `ArgumentException` when `HandlerTimeout >= LeaseDuration`. `WorkerId` defaults to `"{MachineName}-{guid}"`.
- **`RunOnceAsync`** acquires up to `BatchSize` jobs, then runs them with `Parallel.ForEachAsync`, `MaxDegreeOfParallelism = MaxConcurrency`. One job's failure never ends the round. The only exit is `OperationCanceledException` when `ct` is cancelled (shutdown), and then the job is left to its lease.
- **Timer job:** `ExecuteAsync(new(tenant, Instance(id), new FireTimer(id)) { ConsumedJobId = id })`.
- **Service job:**
  1. `LoadAsync` + `Deserialize`. If there is no row, or no token with `Wait == Job && WaitRefId == job.Id`, it calls `ConsumeJobAsync` and the handler does not run.
  2. The handler comes from `CreateAsyncScope()` with `GetKeyedService<IServiceTaskHandler>(type)`. If there is none, the attempt fails with `No handler is registered for '{type}'.`
  3. The handler runs outside any transaction.
     - Its token is linked to a timeout: `new CancellationTokenSource(HandlerTimeout, time)` plus `ct`.
     - `Variables = state.Variables.DeepClone()`, `Attempt = Attempts + 1`.
     - The result is rebuilt with `JsonNode.Parse(result.ToJsonString())` (CONTRACT 9). If `ToJsonString` throws (NaN), that is a failed attempt.
  4. `CompleteJob(id, vars)` is sent with `ConsumedJobId`.
     - `ExecutionException(InvalidVariables)` (CONTRACT 7) is a failed attempt.
     - **`EngineException(StateTooLarge)` is a failed attempt (P11).**
  5. A failed attempt:
     - logs a Warning;
     - its message goes through **`StorableText.Sanitize` (P11)**;
     - if `Retries > 1`: `RescheduleAsync(now + Backoff(Attempts + 1), consumeRetry: true)`. If that returns `false`, the lease was lost: it logs and leaves the job;
     - otherwise it sends `FailJob(id, message)` with `ConsumedJobId` (CONTRACT 6).
- **Engine failure:** any other exception, including from `ExecuteAsync` on CompleteJob, FireTimer or FailJob, and the `NotSupportedException` of `TimerStart`.
  - It logs at Error with the exception (F18), then calls `RescheduleAsync(now + Backoff(Attempts + 1), consumeRetry: false)`.
  - There is no incident and no retry is used up. The next acquisition runs the **whole job again**, handler included (P11 / P10 / K30).
  - If that reschedule fails too, a Warning is logged with the exception (F11) and the job waits for its lease to end. No empty catch.
  - The reschedule runs with `CancellationToken.None`: it is one short statement, and it spares the job the wait for its lease.
- **`Backoff`:** `Backoff.Exponential(RetryBackoffBase, RetryBackoffMax, n)`, the shared helper from Task 6 (F27), with no jitter (K29): 10 s, 20 s, 40 s, and so on.
- **`JobExecutorService : BackgroundService`** loops `RunOnceAsync`, then waits `PollInterval` (on the `TimeProvider`) when fewer than `BatchSize` jobs were taken.
  - A round's exception is logged (`JobRoundFailed`) and the loop goes on (F4). Shutdown returns cleanly.
  - F27's shared poll-loop helper is Task 9's to extract.
- **`Log.cs`:** five `[LoggerMessage]` methods (event ids 1001–1005).
- **`AddEngineRuntime`** now also registers `AddOptions<JobExecutorOptions>`, `TryAddSingleton<JobStore>` and `TryAddSingleton<JobExecutor>`.
  - **`AddServiceTaskHandler<THandler>(type)`** registers it with `AddKeyedScoped<IServiceTaskHandler, THandler>(type)`.
  - No hosted service is registered: the host roles are Task 10's.

### Test infrastructure

- **`RecordingHandler`:** a thread-safe `Calls`, where each call is recorded before `Behavior` runs. `Behavior` returns `null` by default.
- **`RuntimeHarness`:**
  - One `RecordingHandler`, registered with `AddKeyedSingleton<IServiceTaskHandler>("send-email", handler)` (F3).
  - `Jobs`, `Handler` and `HandlerType`.
  - `RunJobsAsync()` repeats `RunOnceAsync` until a round returns 0, and returns the total. `AdvanceAsync(by)` advances the fake clock, then calls `RunJobsAsync()`.
  - `NewExecutor(workerId)` calls `ActivatorUtilities.CreateInstance<JobExecutor>(Services, Options.Create(…))` with the current options and a new `WorkerId` (F14).

## TDD evidence

**RED.** The tests and harness were written first. `JobStore`, `RunOnceAsync` and `ExecuteAsync` were stubs that threw `NotImplementedException`.

`dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~JobStoreTests|FullyQualifiedName~JobExecutorTests"`
```
Failed!  - Failed:    36, Passed:     0, Skipped:     0, Total:    36
  34 System.NotImplementedException   (the two service-loop tests ran into their 10 s Eventually instead)
```

**GREEN.**
- After `JobStore`, `JobStoreTests` passed 11/11.
- After the executor, the same filter passed 36/36 on the first run.
- `dotnet build BpmnEngine.slnx -warnaserror` gave 0 warnings and 0 errors.
- `dotnet test BpmnEngine.slnx` gave Engine.Core.Tests 914/914 and Engine.Integration.Tests 210/210. The integration suite was green on three runs.

**Mutation checks** (applied together, then reverted):

| Mutation | Tests that failed |
|---|---|
| Reschedule without `locked_until = @lockedUntil` | `Reschedule_by_the_same_worker_after_a_new_lease_is_fenced_too` |
| `StateTooLarge` no longer counted as a failed attempt | both `Oversized_handler_result_counts_as_failed_attempt` cases |
| no `Sanitize` | `Failure_message_with_nul_is_sanitized` (the `text` column refuses NUL, so the FailJob commit failed into the engine path and raised no incident) |

## Tests

**`JobStoreTests`** covers the brief's six tests. I added five:
- `Acquire_takes_at_most_the_limit`.
- `Reschedule_by_the_same_worker_after_a_new_lease_is_fenced_too`: the fence is the lease, not just the worker id.
- `Reschedule_of_a_job_that_is_gone_is_false`.
- `Reschedule_is_tenant_scoped`.
- `Acquire_reads_kind_owner_and_payload_of_every_kind`: a TimerStart row with `definition_id` and a payload.

**`JobExecutorTests`** covers all of the brief's tests. Review Focus 1 is `Late_completion_after_lease_expiry_is_a_noop`, verbatim. Review Focus 4 is `Handler_result_with_nul_character_counts_as_failed_attempt`, a theory over retries 3 and 1. I added:
- `Handler_gets_a_copy_of_the_variables`.
- `Late_failure_after_lease_expiry_leaves_the_new_lease_alone`: the fenced reschedule writes nothing once another worker holds the lease.
- `Engine_failure_of_a_timer_backs_off_too`.
- `Failing_fallback_reschedule_is_logged_and_the_job_waits_for_its_lease` (F11). A `NOT VALID` CHECK constraint, added inside the commit hook, makes the reschedule fail. The job stays leased with attempts 0. After the constraint is dropped and the lease ends, the job completes.
- `Timer_start_jobs_are_not_run_yet`: `NotSupportedException` takes the engine path, and the round goes on.
- `Shutdown_leaves_the_job_alone`: a cancelled `ct` makes the round throw `OperationCanceledException`; the job keeps its lease with attempts 0, and no incident is raised.
- `Concurrency_is_bounded_and_every_job_runs`: 6 jobs with `MaxConcurrency = 2`. Peak is at most 2, and all 6 complete.
- `Service_loop_survives_a_failing_round` (F4): a renamed column fails every round until it is repaired, then the job completes.
- `Oversized_handler_result_counts_as_failed_attempt` became a theory over retries 3 and 1. The last attempt raises the incident (P11).

## Files changed

- Created:
  - `src/Engine.Persistence/Jobs/{JobStore,AcquiredJob}.cs`
  - `src/Engine.Runtime/Jobs/{IServiceTaskHandler,JobExecutor,JobExecutorOptions,JobExecutorService}.cs`
  - `src/Engine.Runtime/Log.cs`
  - `tests/Engine.Integration.Tests/Infrastructure/RecordingHandler.cs`
  - `tests/Engine.Integration.Tests/Persistence/JobStoreTests.cs`
  - `tests/Engine.Integration.Tests/Runtime/JobExecutorTests.cs`
- Modified: `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `tests/Engine.Integration.Tests/Infrastructure/RuntimeHarness.cs`.
- No file outside the brief's list was touched.

## Self-review

- Leases and fencing:
  - The handler timeout is always shorter than the lease.
  - The fence uses the database's own `locked_until`.
  - A late outcome after the lease is lost is either a stale command (`Changed == false`, the job is already gone) or a fenced reschedule that returns `false`. Neither creates a second task or row; the tests check this.
- Every attempt failure and engine failure is logged through `[LoggerMessage]`.
- Two catch-alls exist:
  - In `RunHandlerAsync`: anything a handler throws is a failed attempt, by contract.
  - In `RunAsync`: an engine failure is logged and the job backs off.
  - Neither is empty, and neither catches shutdown cancellation.
- The handler's input is a deep copy, so a handler that mutates it does not touch the stored state (a test covers this).
- `TimerStart` throws `NotSupportedException`, as the brief says. Task 8 fills that case in.
- No analyzer rule was turned off, and there is no `[SuppressMessage]`.

## Concerns

None.

## Disputed findings

None.

---

# Fix report 1: review r0 (I1, M1–M5; rulings P12, P13)

**Status:** DONE · **Commit:** `1cef021 fix(runtime): job executor — abandon stuck handlers, continuous acquisition, lease-fenced commit`

## Changes per finding

### I1: a handler that ignores its token no longer stalls the worker
- **The fix, as the review wrote it.** In `JobExecutor.RunHandlerAsync`:
  - The handler starts with `Task.Run(() => handler.HandleAsync(context, linked.Token), CancellationToken.None)`, so a handler that blocks before its first `await` is covered too.
  - It is awaited with `.WaitAsync(linked.Token)`.
  - A timeout lands in the existing `when (timeout.IsCancellationRequested)` branch, which records a failed attempt.
  - A shutdown lands in the rethrow branch.
- **The abandoned handler task.**
  - A continuation (`EndAbandonedAsync`) observes it and logs its end, `AbandonedHandlerEnded` (1007), with the base exception and the task status.
  - Only after the handler finishes does the continuation dispose the handler's DI scope and the two `CancellationTokenSource`s.
  - A failure during that disposal is logged too.
  - The abandonment itself is logged as `JobHandlerAbandoned` (1006, Warning).
- **Disposal of a handler that finished in time** happens in `finally` (`ReleaseAsync`), as before.

### M1 / P12: continuous acquisition
- **New `JobExecutor.RunAsync(ct)`.** It is used by `JobExecutorService`.
  - A `SemaphoreSlim(MaxConcurrency)` holds one slot per running job.
  - The loop waits for one free slot, then takes any further free slots up to `BatchSize`.
  - It acquires exactly that many jobs, gives back the slots it did not fill, and starts each job in its slot. A job gives its slot back when it ends.
  - When fewer jobs came back than were asked for, nothing more is due, so it waits `PollInterval`. Otherwise it acquires again at once.
  - No round waits for its slowest handler, and a slow handler holds only its own slot.
- **Failure and shutdown.**
  - A failed acquisition is logged as `JobRoundFailed`, and the loop waits `PollInterval` (F4).
  - On shutdown, the loop reclaims all `MaxConcurrency` slots, so it returns only after every running job has ended. Abandoned handlers have already released their slots.
- **`RunOnceAsync` is unchanged in meaning:** it acquires once, runs what it got under the concurrency bound, and returns when those jobs finish.
- **`JobExecutorService`** runs `RunAsync`. If it ever throws for a reason other than shutdown, the failure is logged, and the service waits `PollInterval` and starts it again (F4).
- **Note for Task 9:** F27's shared poll-loop helper now has only one user, `OutboxDispatcherService`. The job service no longer has an "acquire a round, then wait" loop.

### M2 / P13: lease-fenced consumed-job delete
- **Persistence API.**
  - New `JobLease(WorkerId, LockedUntil)`, declared in `IInstanceStore.cs`.
  - New `InstanceCommit.ConsumedJobLease`.
- **The fenced delete.**
  - When the lease is given, the consumed-job delete is `DELETE … AND locked_by = $3 AND locked_until = $4`.
  - The outcome comes from row counts only, checked in this order: state guard → `Conflict`; lease delete with 0 rows → `JobGone`; key insert with 0 rows → `DuplicateKey`.
  - Every outcome other than `Committed` rolls back.
  - A commit without a lease keeps the unfenced delete.
- **Runtime.**
  - New `CommandRequest.ConsumedJobLease`, passed into the commit.
  - New `CommandStatus.JobGone`, returned without a retry, and documented as only for commands with a lease.
  - The executor's job commands (`SendAsync`: `FireTimer`, `CompleteJob`, `FailJob`) carry `new JobLease(WorkerId, job.LockedUntil)`.
  - On `JobGone`, the executor logs `JobLeaseLost` and does nothing else.
- **`ConsumeJobAsync`** (the unchanged path) stays unfenced. It deletes only a job that nobody waits for any more, which is right whoever holds it.

### M3: the attempt log carries the exception
- `Log.JobAttemptFailed` takes `Exception? exception`.
- `HandlerOutcome` carries it from the handler's catch, and from the `InvalidVariables` / `StateTooLarge` refusals.
- It is null for a missing handler or a timeout.
- The incident still gets the sanitized message.

### M4: every option is validated in the constructor
- **`JobExecutor`** checks:
  - `BatchSize ≥ 1`;
  - `MaxConcurrency ≥ 1`;
  - `PollInterval > 0`;
  - `HandlerTimeout > 0` (added: a zero timeout would cancel every handler at once);
  - `HandlerTimeout < LeaseDuration`;
  - `RetryBackoffBase > 0`;
  - `RetryBackoffMax ≥ RetryBackoffBase`.
- **`CommandProcessor`** (Task 6 M3) checks:
  - `MaxStateBytes ≥ 1`;
  - `MaxConflictRetries ≥ 0`;
  - `ConflictBackoffBase ≥ 0`. Zero stays allowed, because the harness uses it.
  - `ConflictBackoffMax ≥ ConflictBackoffBase`.
- Each failure throws `ArgumentException` naming the option.

### M5: the two weak tests are stronger
- **`Concurrency_is_bounded_and_every_job_runs`** uses a gate. Each call records its arrival on a channel and waits on a `SemaphoreSlim(0)`. The test:
  1. reads two arrivals;
  2. then, four times: asserts `running == 2`, lets one call through, and reads the next arrival;
  3. finally asserts `peak == 2` and that all 6 completed.
- **`Service_loop_survives_a_failing_round`** asserts, through the new `RecordingLoggerProvider`, that at least one `JobRoundFailed` was logged before the column is repaired.

## New tests
- `Handler_that_ignores_its_token_is_abandoned_at_the_timeout` is the review's test.
  - The handler returns a `TaskCompletionSource` task without looking at its token.
  - After `Advance(30 s)`, `RunOnceAsync` returns (guarded by a 10 s real-time `WaitAsync`), and the job shows retries 2, attempts 1.
  - One `JobHandlerAbandoned` is logged.
  - When the handler finally faults, `AbandonedHandlerEnded` is logged with that exception, and the instance is still at version 1.
- `Handler_that_blocks_its_thread_is_abandoned_too`: the handler blocks synchronously before any `await`.
- `Handler_exception_is_logged_with_the_attempt` (M3).
- `Late_last_failure_after_lease_expiry_is_JobGone_and_the_new_lease_decides` (P13). The steps:
  1. Worker A holds the last attempt.
  2. A's lease is ended by SQL.
  3. Worker B acquires the job and blocks in its handler.
  4. A fails, and its `FailJob` returns `JobGone`: no incident, still version 1, one `JobLeaseLost` logged.
  5. B succeeds: no incident, the task is `after`, `by = "b"`, and the job is gone.
- `Slow_handler_does_not_delay_a_due_timer` (P12, real time, through `JobExecutorService`). A service handler blocks on a gate, and a `PT1S` timer instance on the same executor completes while the gate is still closed. Releasing the gate then completes the service instance.
- `Every_option_is_checked` (6 cases) and `Every_command_processor_option_is_checked` (4 cases), both through `ActivatorUtilities` (F14).
- `EffectApplierTests.A_leased_consumed_job_is_deleted_only_under_its_lease` (store level):
  - another worker's lease, or a renewed lease, gives `JobGone` with nothing written;
  - a stale version gives `Conflict`, whatever the lease;
  - the right lease gives `Committed`.
- **Test infrastructure:**
  - `RecordingLoggerProvider` (new file).
  - `RuntimeHarness.Logs`: the harness adds the provider through `AddLogging(b => b.AddProvider(logs))`.

## TDD evidence
- The fixes were written first, then the tests. To show that the tests fail for the reasons the findings name, I put the old behaviour back in the fixed files, one spot per finding:
  - `JobExecutorService.cs` taken from `HEAD` (round-based loop);
  - `await running` instead of `.WaitAsync(linked.Token)`;
  - no `Validated(...)` in either constructor;
  - a null exception in `JobAttemptFailed`;
  - unbounded `MaxDegreeOfParallelism`;
  - a lease delete that ignores the lease.
- I then ran the covering tests. **RED:** `Failed: 18, Passed: 23, Total: 41`:
  - `Handler_that_ignores_its_token_is_abandoned_at_the_timeout`, `Handler_that_blocks_its_thread_is_abandoned_too` and `Slow_handler_does_not_delay_a_due_timer` all ran into their 10 s guard;
  - `Late_last_failure_…_is_JobGone…` and `A_leased_consumed_job_is_deleted_only_under_its_lease`;
  - `Handler_exception_is_logged_with_the_attempt`;
  - `Concurrency_is_bounded_and_every_job_runs`, where the gate saw `running` above 2;
  - all 10 option cases, plus `Handler_timeout_must_be_shorter_than_the_lease`.
- With the fixed files restored, **GREEN:**
  - `JobExecutorTests|JobStoreTests|EffectApplierTests`: 71/71.
  - `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
  - `dotnet test BpmnEngine.slnx`: Engine.Core.Tests 914/914, Engine.Integration.Tests 226/226. The integration suite was green on 3 runs.

## Files changed
- `src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`
- `src/Engine.Runtime/Commands/{CommandProcessor,CommandRequest}.cs`
- `src/Engine.Runtime/IProcessEngine.cs`
- `src/Engine.Runtime/Jobs/{JobExecutor,JobExecutorService}.cs`
- `src/Engine.Runtime/Log.cs`
- `tests/Engine.Integration.Tests/Infrastructure/{RuntimeHarness,RecordingLoggerProvider (new)}.cs`
- `tests/Engine.Integration.Tests/Persistence/EffectApplierTests.cs`
- `tests/Engine.Integration.Tests/Runtime/JobExecutorTests.cs`

## Concerns
1. **One test polls on real time.** `Handler_that_ignores_its_token_is_abandoned_at_the_timeout` waits for the abandoned handler's log entry with `Eventually` (real time, up to 10 s). The continuation runs on the thread pool, so there is no fake-clock hook to wait on.
2. **An abandoned handler keeps its DI scope alive until it ends, and so do its scoped services.** A handler that never ends leaks that scope. That is the price of not blocking the worker; the warning log makes it visible.

## Disputed findings
None.
