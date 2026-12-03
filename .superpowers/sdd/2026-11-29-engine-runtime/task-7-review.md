# Task 7 review: job executor

Base `9cdb243`, head `2f1aa07` (one commit), diff `review-t7-r0.diff` (12 files, +1278/−3). I read it in two passes:
production code first, then the harness and tests.

Outside the diff I read only two things:
- `src/Engine.Core/Execution/ExecutionException.cs`: the full `ExecutionErrorCode` list. I needed it for risk 3, to
  check whether any code besides `InvalidVariables` can come back from a `CompleteJob`.
- `src/Engine.Core/CONTRACT.md`, duties 6 and 7 and the "any other exception" line.

I re-ran no tests. The controller verified 0 warnings, Core 914/914 and Integration 210/210. My one doubt (Important
I1) is about what happens beyond the tested paths, and I explain it from the code rather than from a probe.

## Spec Compliance

- ✅ **Spec compliant.**
  - **Produced API.** All of it matches the brief:
    - `StoredJobKind`, `AcquiredJob` with every field, and `JobStore.AcquireAsync`/`RescheduleAsync`.
    - `ServiceTaskContext`, `IServiceTaskHandler`, `JobExecutorOptions` with the brief's defaults (32, 16, 500 ms,
      60 s, 30 s, 10 s, 10 min).
    - `JobExecutor`, with the brief's constructor parameters, `WorkerId` and `RunOnceAsync`.
    - `JobExecutorService`, `AddServiceTaskHandler<THandler>` (keyed scoped) and `Log.cs`.
  - **`AcquireSql`.** It is the brief's statement (`JobStore.cs:13-24`). `now` and the lease are parameters, and
    `$2 + $3` is computed from them, so no `now()` is used.
  - **`RescheduleSql`.** It is the brief's fenced update, with `@lockedUntil` taken from the database
    (`JobStore.cs:27-30, 90`).
  - **`RunOnceAsync`.** It acquires, then runs `Parallel.ForEachAsync` with `MaxDegreeOfParallelism = MaxConcurrency`
    (`JobExecutor.cs:77-85`).
  - **Timer and service paths.** Both follow the brief (`:97-98, 118-151`), and so does the failed-attempt rule
    (`:189-203`).
  - **Engine-failure rule.** It follows the brief, as amended by F11 (log the failed fallback; no swallowing) and
    P11 (`:109-115, 206-220`).
  - **Backoff and `TimerStart`.** The backoff is the shared `Backoff.Exponential` without jitter (`:223-224`).
    `TimerStart` throws `NotSupportedException` (`:101`).
  - **`JobExecutorService`.** It waits `PollInterval` when it took fewer jobs than a batch, and it logs a failed round
    and goes on (`JobExecutorService.cs:17-48`).
  - **Harness.** It gets `Jobs`, `Handler`, `RunJobsAsync`, `AdvanceAsync` and `NewExecutor`. The handler is one
    `RecordingHandler` registered as a keyed singleton (F3) (`RuntimeHarness.cs:126-128, 145-180`).
  - **Tests.** All 26 brief tests are present, and their asserted values match the brief. The Review Focus 1 test
    is verbatim (`JobExecutorTests.cs:250-281`).
- **Extra.** The 5 extra `JobStoreTests` and 10 extra `JobExecutorTests` (theories counted once) are in scope and
  strengthen the brief's tests. No file outside the brief's list was touched.
- ⚠️ **Cannot verify from this diff (forward checks):**
  - **Task 8** replaces the `NotSupportedException` branch (`JobExecutor.cs:101`). It must then change
    `Timer_start_jobs_are_not_run_yet` (`JobExecutorTests.cs:376-391`).
  - **Task 9** extracts F27's shared poll loop out of `JobExecutorService`.
  - **Task 10** registers `JobExecutorService` for the worker role. Its `HostingTests` must exercise
    `AddServiceTaskHandler`, which no test here calls (F3).
  - **Task 12** adds `EngineMetrics` to `JobExecutor`. `NewExecutor` builds through `ActivatorUtilities`, so it keeps
    working (F14), but it copies `JobExecutorOptions` field by field (`RuntimeHarness.cs:166-180`). Any new option
    must be added there too.

## Strengths

- **The fence is the lease, not the worker id.** `locked_until = $4` compares the database's own value, so an
  in-memory time is never compared for equality. `Reschedule_by_the_same_worker_after_a_new_lease_is_fenced_too`
  (`JobStoreTests.cs:114-121`) proves the difference, and the report's mutation check confirms it.
- **The error classes match P11, K30 and CONTRACT 6 and 7 exactly.**
  - **Failed attempts:** anything the handler throws, a timeout, a missing handler, a result that is not JSON,
    `InvalidVariables` and `StateTooLarge`. Each consumes a retry, and the last one sends `FailJob`.
  - **Engine failures:** everything else, including a failure of the `FailJob` command itself. These are logged at
    Error with the exception, back off with `consumeRetry: false`, and re-run the whole job.
  - **Shutdown cancellation** belongs to neither class. It is rethrown on both levels (`JobExecutor.cs:104-108,
    173-176`).
- **The fallback reschedule runs on `CancellationToken.None` and logs when it fails** (`:206-220`). The F11 test
  makes the reschedule really fail, with a `NOT VALID` CHECK constraint added inside the commit hook. It then shows
  that the job waits for its lease and completes afterwards (`JobExecutorTests.cs:354-373`). That is a careful way to
  force a second failure.
- **The handler gets a deep copy of the variables, and a test proves it** (`JobExecutor.cs:167`,
  `JobExecutorTests.cs:52-65`).
- **Review Focus 1 and 4 are pinned with tests that really overlap.**
  - Worker A is held inside the handler while worker B acquires and completes the job. A's late `CompleteJob` is
    stale: `Changed == false`, and the job is already consumed (`JobExecutorTests.cs:250-281`).
  - The late-failure twin shows that the fenced reschedule leaves B's lease alone (`:284-307`).
  - The NUL theory covers both the retry path and the last-attempt path (`:155-177`).
- **`Log.cs` has five `[LoggerMessage]` methods** with levels that fit: Warning for an attempt, Error for an engine
  failure and a failed round, Warning for a failed fallback, Information for a lost lease.

## Task-specific risks (one focused check each)

1. **Acquisition and lease (K27, Review Focus 1).** I checked `JobStore.cs:13-30, 34-94`, `JobExecutor.cs:43-85` and
   the tests at `JobStoreTests.cs:39-163` and `JobExecutorTests.cs:250-307`.
   - **Acquisition.** The `due` CTE locks the rows it takes with `FOR UPDATE SKIP LOCKED`, and the UPDATE leases them
     in the same statement. Eight parallel acquisitions over 100 jobs return 100 distinct ids (`:84-97`).
   - **Expiry and timeout.** An expired lease makes a job due again (`:72-81`). The constructor refuses
     `HandlerTimeout >= LeaseDuration` (`JobExecutor.cs:54-60`), and nothing renews a lease.
   - **Reschedule.** A reschedule by a worker whose lease ran out returns `false` and writes nothing
     (`JobStoreTests.cs:100-111`).
   - **Completion is not lease-fenced, by design.** A late `CompleteJob` or `FailJob` is fenced only by the instance
     state: the token no longer waits, so the command is stale.
   - **Review Focus 1.** The test really overlaps, and the token advances once (version 2, one `after` task).
   - **What is left.** The worker that finishes first decides the job, even if its lease ran out. That is harmless
     for a completion, but not for a last-attempt `FailJob` (M2).
   - **Pass.**
2. **Handler semantics (K29, K31, K32, CONTRACT 6 and 9).** I checked `JobExecutor.cs:118-203`.
   - **Outside any transaction.** The handler runs with no transaction open: the processor opens its own only for
     the commit.
   - **Context.** `ServiceTaskContext.JobId` is the job id, documented as the idempotency key
     (`IServiceTaskHandler.cs:6-12`). `Attempt` is `Attempts + 1`.
   - **Re-parse (K32).** The result is rebuilt with `JsonNode.Parse(result.ToJsonString())` (`:171`).
   - **Backoff (K29).** `Backoff.Exponential(10 s, 10 min, Attempts + 1)` gives 10 s, then 20 s. The test asserts
     T0+10 s and then T0+30 s (`JobExecutorTests.cs:68-86`).
   - **`FailJob` (CONTRACT 6).** It is sent only when `Retries <= 1`.
   - **Missing handler (K31).** It is a failed attempt with the brief's message (`:161`, `JobExecutorTests.cs:107-117`).
   - **Timeout.** It works only for a handler that observes its token (I1).
   - **Pass, except I1.**
3. **Error classes (P11, K30, F18, P10).** I checked `JobExecutor.cs:88-116, 136-151, 181-185`, against the
   `ExecutionErrorCode` list.
   - **`CompleteJob` failures.** `InvalidVariables` and `StateTooLarge` are caught by code and become failed attempts.
     No other `ExecutionErrorCode` can come from a `CompleteJob` for a bad result. Both cases are tested on the retry
     path and on the last attempt (`JobExecutorTests.cs:155-211`).
   - **Engine failures.** Every other exception reaches `RunAsync`'s catch. It is logged at Error with the exception
     (F18) and rescheduled with no retry consumed.
   - **P10.** On the next acquisition the whole job runs again, handler included. The test sees two handler calls
     with the same job id (`:310-331`).
   - **Sanitize (P11).** The failure text goes through `StorableText.Sanitize` before the log and before `FailJob`
     (`:150`). The test shows `a�b` in the incident (`:180-188`).
   - **Pass.**
4. **Loop robustness (F4, F11).** I checked `JobExecutorService.cs:17-48`, `JobExecutor.cs:104-115, 206-220`, and the
   tests at `:394-411` and `:456-487`.
   - **F4.** No exception other than shutdown cancellation leaves `ExecuteAsync`: a failed round is logged and
     followed by the poll wait.
   - **F11.** The failed fallback is logged at Warning with the exception.
   - **Shutdown.** The in-flight job keeps its lease, with attempts 0 and no incident, and is taken again when the
     lease ends, so no job is lost.
   - **Two weaknesses.**
     - A handler that ignores its token stalls the round, the loop and shutdown (I1).
     - A misconfigured backoff makes the catch block itself throw and fault the round (M4).
   - **Pass, except I1.**
5. **Duplication and seams (F27, F3, F14).** I checked `JobExecutor.cs:223-224`, `RuntimeHarness.cs:126-128, 166-180`
   and `JobExecutorTests.cs:443-487`.
   - **F27.** Both backoffs go through the one `Backoff.Exponential`. No second copy exists.
   - **F3.** `RecordingHandler` is one instance, registered as a keyed singleton under `send-email`. `Calls` is
     thread-safe, and each call is recorded before `Behavior` runs (`RecordingHandler.cs:13, 19-23`).
   - **F14.** No test calls the constructor of `JobExecutor` or `JobExecutorService`:
     - `NewExecutor` and the constructor test use `ActivatorUtilities.CreateInstance`, the latter with
       `Options.Create`;
     - the service tests use `ActivatorUtilities` as well.

     `new JobStore(Db)` in `JobStoreTests` is not in F14's list.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

- **I1. A handler that ignores its cancellation token stalls the whole worker, and the timeout never fires**
  (`JobExecutor.cs:164-171`, together with `:80-83` and `JobExecutorService.cs:24`).
  - **What happens.** The handler timeout only signals a token: `await handler.HandleAsync(context, linked.Token)`
    waits for as long as the handler runs. Examples of a handler that ignores the token: blocking SMTP or HTTP I/O,
    or `Task.Delay` without the token. Review Focus 1 names exactly this as the most likely case.
  - **Effect on the worker.** `Parallel.ForEachAsync` finishes only when every body has finished, and
    `RunOnceAsync` awaits it. So the next acquisition, and with it every job and timer on this node, waits for that
    one handler. If the handler never returns, the worker stays stuck forever:
    - nothing is logged;
    - no failed attempt is recorded;
    - host shutdown also waits until its timeout.
  - **Effect on the cluster.** After 60 s the lease expires and another node takes the job. If that node's handler
    hangs as well, the nodes stall one after another.
  - **Why the tests miss it.** `Handler_timeout_is_a_failed_attempt` uses a handler that honours its token, so it
    cannot show this.
  - **Fix.**
    1. Start the handler with `Task.Run(() => handler.HandleAsync(context, linked.Token), CancellationToken.None)`,
       so that synchronous blocking before the handler's first `await` is covered too.
    2. Await it as `.WaitAsync(linked.Token)`. A timeout then throws `OperationCanceledException` and lands in the
       existing `when (timeout.IsCancellationRequested)` branch as a failed attempt. A shutdown lands in the
       rethrow branch.
    3. Attach a continuation to the abandoned task that observes its exception, logs it, and disposes the handler's
       scope only after the handler finishes.
  - **Cost of the fix.** The abandoned handler may still be running when the job is retried, 10 s later. Lease
    expiry already allows that, and the contract makes the job id the handler's idempotency key.
  - **Test to add.** A handler that waits on a `TaskCompletionSource` without its token. After
    `Time.Advance(30 s)`, `RunOnceAsync` returns and the job shows `retries 2, attempts 1`.

### Minor (Nice to Have)

- **M1. A round blocks on its slowest handler** (`JobExecutor.cs:77-85`). This is plan-mandated (the brief fixes the
  round as "acquire, then `Parallel.ForEachAsync`"), so it is a controller call.
  - **What happens.** Even with handlers that honour their token, one 30 s handler holds the round: no new jobs are
    acquired until it ends. Timers on this node then fire up to `HandlerTimeout` late.
  - **Why it matters.** K28 gives a p99 timer-drift target under 2 s.
  - **Options.** Record it for the Plan 5 load test, or make the loop continuous: acquire again as soon as a slot is
    free, for example with a `Channel` and `MaxConcurrency` workers.
- **M2. A worker whose lease ran out can still decide a job's last attempt** (`JobExecutor.cs:192-202`).
  - **What happens.** Completion commands are fenced by the instance state, not by the lease. On the last attempt,
    worker A's lease runs out and its handler fails. A then sends `FailJob` while worker B, which now holds the lease,
    is still running the handler. The incident is raised. B's success is then stale and dropped, so the instance
    waits in an incident for work that actually succeeded.
  - **How likely.** Rare under K27.
  - **Fix.** Fence the commit's consumed-job DELETE by the lease: `AND locked_by = … AND locked_until = …`, with a
    `RecordsAffected` check that gives the existing `JobGone` outcome (Task 8 adds it). Otherwise record the case as
    accepted.
- **M3. A handler's exception is logged without the exception itself** (`JobExecutor.cs:181-185, 191`,
  `Log.cs:8-13`).
  - **What happens.** `RunHandlerAsync` reduces the exception to `"{Type}: {Message}"`, and `JobAttemptFailed` takes
    only that string. The stack trace and inner exceptions of a failing handler never reach the log, which is what an
    operator needs to debug the handler.
  - **Fix.** Carry the exception to `FailAttemptAsync` and add an `Exception` parameter to `JobAttemptFailed`. Keep
    the sanitized message for the incident.
- **M4. `JobExecutorOptions` is validated only for `HandlerTimeout < LeaseDuration`** (`JobExecutor.cs:54-60`).
  - **What happens with bad values:**
    - **`BatchSize < 1`:** `AcquireAsync` throws every round. The error is logged forever, and no job ever runs.
    - **`MaxConcurrency` of 0:** `Parallel.ForEachAsync` throws, with the same effect.
    - **`RetryBackoffMax < RetryBackoffBase`:** worst of the three. `Backoff.Exponential` throws inside `RunAsync`'s
      catch block, so the first failing job faults `Parallel.ForEachAsync`. That cancels its sibling bodies, which
      keep their leases. The round fails, breaking the brief's "one job's failure never ends the round".
  - **Fix.** Validate all of these in the constructor next to the timeout check, as Task 6 M3 suggests for
    `CommandProcessorOptions`.
- **M5. Two of the added tests are weaker than their names** (`JobExecutorTests.cs:414-440, 471-487`).
  - **`Concurrency_is_bounded_and_every_job_runs`.** Its handler only does `Task.Yield()`, so even unbounded
    parallelism seldom overlaps more than two bodies. The `peak ≤ 2` assertion would rarely fail without the bound.
    - **Fix:** hold every call on a shared gate until two have entered, assert that a third never enters within a
      short real-time window, then release.
  - **`Service_loop_survives_a_failing_round`.** It renames the column back right after the start. Whether any round
    actually failed is left to timing, and nothing asserts that one did. If no round failed, the test passes without
    testing F4.
    - **Fix:** assert at least one `JobRoundFailed` through a recording logger before the repair.

## Assessment

**Task quality:** Needs fixes

**Reasoning:** Leasing, fencing, error classes, sanitizing and re-running the whole job all follow K27 to K32, P10,
P11 and F3, F4, F11, F14, F18 and F27, and the tests really overlap where they need to. One fault breaks the claim
that the handler timeout counts as a failed attempt. A handler that ignores its token is never timed out; it blocks
the round, the polling loop and shutdown on that node with nothing logged (I1). The fix is a few lines and one test.

Counts: Critical 0 / Important 1 / Minor 5.

## Re-review 1 (2f1aa07..1cef021)

Fix commit `1cef021`, diff `review-t7-r1.diff` (12 files, +622/−79). I read the diff once. Line numbers below are
in the files at `1cef021`, looked up read-only with `git show`. I re-ran no tests. The fix report names the covering
tests and gives their output:
- RED with the old behaviour put back: 18 of 41 failed.
- GREEN: 71/71 for `JobExecutorTests|JobStoreTests|EffectApplierTests`, and 914/226 for the whole solution.

The controller verified the same totals.

### Finding Verdicts

- **I1. A handler that ignores its token stalls the worker.** **ADDRESSED.**
  - **Start and wait.** The handler starts with `Task.Run(() => handler.HandleAsync(context, linked.Token),
    CancellationToken.None)` (`JobExecutor.cs:262`) and is awaited with `running.WaitAsync(linked.Token)` (`:266`).
  - **Timeout and shutdown.** A timeout lands in `when (timeout.IsCancellationRequested)` and becomes a failed
    attempt (`:273`). A shutdown is rethrown (`:269`).
  - **Abandoned handler.** The `finally` (`:282-298`) logs `JobHandlerAbandoned` when the handler has not ended. A
    continuation (`EndAbandonedAsync`, `:302-314`) observes the abandoned task: it reads `ended.Exception` and logs
    `AbandonedHandlerEnded` with the base exception. Only then does it release the scope and both token sources
    (`ReleaseAsync`, `:316-321`). A handler that ended in time is released in the same `finally`.
  - **Tests.** Both pass the 30 s fake-clock timeout within a 10 s real-time guard:
    - `Handler_that_ignores_its_token_is_abandoned_at_the_timeout` (`JobExecutorTests.cs:457-483`): a handler
      built on a `TaskCompletionSource` that never looks at its token;
    - `Handler_that_blocks_its_thread_is_abandoned_too` (`:486-506`): a handler that blocks synchronously before
      any `await`.
- **M1 → P12. Continuous acquisition.** **ADDRESSED.**
  - **Slots.** `JobExecutor.RunAsync` (`:75-135`) holds one `SemaphoreSlim(MaxConcurrency)` slot per running job.
    The loop:
    1. waits for one free slot (`:82`), then takes further free slots up to `BatchSize` without waiting (`:84`);
    2. acquires exactly that many jobs (`:92`) and gives back the slots it did not fill (`:107-110`);
    3. starts each job in its slot; the job gives the slot back in `RunInSlotAsync`'s `finally` (`:152-165`);
    4. waits `PollInterval` only when fewer jobs came back than it asked for (`:118-121`).
  - **Accounting.** I checked the slot count on every way out of the loop: a failed acquisition, a cancellation
    during acquisition, and a cancellation during either delay. In each case the slots go back correctly, and on
    shutdown the `finally` reclaims all of them before returning (`:124-133`).
  - **Service and test entry.** `JobExecutorService` runs `RunAsync`, logs a failure, waits, and starts it again
    (`JobExecutorService.cs:23-36`). `RunOnceAsync` is unchanged and stays the test entry (`:142-149`).
  - **Test.** `Slow_handler_does_not_delay_a_due_timer` (`JobExecutorTests.cs:566-598`) uses real time and the
    service. The timer completes while the service handler is still held, and the old round-based loop would fail
    it.
  - Gap: the production loop's own concurrency bound and shutdown drain are not tested (N1).
- **M2 → P13. A lease-fenced consumed-job delete.** **ADDRESSED.**
  - **Store.** With a lease, the delete is `DELETE … AND locked_by = $3 AND locked_until = $4`
    (`PostgresInstanceStore.cs:115-129`). The outcome is read in this order: the state guard gives `Conflict`, a
    lease delete of 0 rows gives `JobGone`, a key of 0 rows gives `DuplicateKey` (`:163-166`). Every outcome other
    than `Committed` rolls back.
  - **Processor.** `CommandProcessor` maps `JobGone` to `CommandStatus.JobGone` without a retry
    (`CommandProcessor.cs:255`).
  - **Executor.** `FireTimer`, `CompleteJob` and `FailJob` all go through `SendAsync` with
    `new JobLease(WorkerId, job.LockedUntil)` (`JobExecutor.cs:341-355`). `JobGone` is logged as `JobLeaseLost` and
    treated as stale.
  - **Unchanged path.** It stays unfenced, which is correct: the job is deleted only when no token waits for it any
    more.
  - **Tests.**
    - `Late_last_failure_after_lease_expiry_is_JobGone_and_the_new_lease_decides` (`JobExecutorTests.cs:522-563`):
      A's expired-lease `FailJob` gets `JobGone`, so there is no incident and the version stays 1. B's success then
      decides the job (`by = "b"`, task `after`, job gone).
    - `A_leased_consumed_job_is_deleted_only_under_its_lease` (`EffectApplierTests.cs:246-276`) covers the store
      level:
      - another worker's lease, or a renewed one, gives `JobGone` with nothing written;
      - a stale version gives `Conflict`, whatever the lease;
      - the right lease gives `Committed`.
- **M3. A handler's exception is not logged.** **ADDRESSED.**
  - `JobAttemptFailed` takes an `Exception?` (`Log.cs:12`).
  - `HandlerOutcome` carries it from the handler's catch and from the `InvalidVariables` and `StateTooLarge` refusals
    (`JobExecutor.cs:223, 227`), and it is passed to the log (`:326`). The incident still gets
    `StorableText.Sanitize(outcome.Failure!)` (`:231`).
  - Test: `Handler_exception_is_logged_with_the_attempt` (`JobExecutorTests.cs:509-519`).
- **M4. Options are not validated.** **ADDRESSED.**
  - `JobExecutor.Validated` (`JobExecutor.cs:378-400`) checks `BatchSize ≥ 1`, `MaxConcurrency ≥ 1`,
    `PollInterval > 0`, `HandlerTimeout > 0`, `HandlerTimeout < LeaseDuration`, `RetryBackoffBase > 0` and
    `RetryBackoffMax ≥ RetryBackoffBase`. `LeaseDuration` is positive by implication.
  - `CommandProcessor.Validated` (`CommandProcessor.cs:30, 335-354`) checks `MaxStateBytes ≥ 1`,
    `MaxConflictRetries ≥ 0`, `ConflictBackoffBase ≥ 0` (zero stays allowed for the harness) and
    `ConflictBackoffMax ≥ ConflictBackoffBase`.
  - Tests: `Every_option_is_checked` (6 cases) and `Every_command_processor_option_is_checked` (4 cases), both through
    `ActivatorUtilities` (`JobExecutorTests.cs:607-653`). Each asserts that the message names the option.
- **M5. Two added tests are weaker than their names.** **ADDRESSED.**
  - `Concurrency_is_bounded_and_every_job_runs` (`JobExecutorTests.cs:414-454`) holds every call on a
    `SemaphoreSlim(0)` gate and counts arrivals on a channel. It asserts `running == 2` before each release, then
    `peak == 2`, so unbounded parallelism now fails it. The report's RED run confirms this.
  - `Service_loop_survives_a_failing_round` now asserts at least one `JobRoundFailed` before the repair (`:692`).

### Implementer's concerns

- **Concern 1: one test polls on real time for up to 10 s.** Accepted.
  - `Handler_that_ignores_its_token_is_abandoned_at_the_timeout` waits with `Eventually` for a log entry that a
    thread-pool continuation writes (`JobExecutorTests.cs:480`). The fake clock has no hook for that.
  - It is a bounded wait for an event, not a fixed sleep, and it takes milliseconds in practice. Strictly, the Global
    Constraints reserve real-time polling for loop smoke tests. A waiter on `RecordingLoggerProvider` would turn it
    into an event-driven wait, such as `WaitForAsync(eventName)` backed by a `TaskCompletionSource`. Optional (N3).
- **Concern 2: an abandoned handler keeps its DI scope until it ends.** Accepted.
  - This is the right choice. Disposing a scope under a handler that is still running would break it in worse,
    silent ways.
  - The abandonment is logged at Warning, and so is its end. A handler that never ends leaks one scope, visibly.
  - Task 12 could count abandoned handlers in a metric, so that a leaking handler shows up on a dashboard.

### New Breakage in the Fix Diff

- **N1 (Minor). The production loop is not covered by the tests that check concurrency and shutdown**
  (`JobExecutor.cs:75-135`).
  - **What is tested.** The gate test checks the bound of `RunOnceAsync`, which uses `Parallel.ForEachAsync`. The
    only test that runs `RunAsync` is the real-time `Slow_handler_…`, which checks progress, not the bound. The loop
    tests only check that `StopAsync` returns.
  - **What is not.** The loop that production runs has its own `SemaphoreSlim` slot accounting, and nothing tests it.
    A mistake in it would show only as a fault in a fire-and-forget task, or as a restart of the service:
    - a release too many (`SemaphoreFullException`);
    - a slot never released (a silent loss of capacity).
  - **Test to add.** Drive `RunAsync(cts.Token)` on the fake clock with a gated handler and `MaxConcurrency = 2`, and
    assert:
    - at most two calls run at once;
    - a third runs as soon as one is released, with no clock advance needed;
    - after `cts.Cancel()`, `RunAsync` returns only once the running calls have ended, and their jobs keep their
      leases.
- **N2 (Minor). In one narrow case a handler that fails after its timeout leaves its exception unobserved**
  (`JobExecutor.cs:282-288`).
  - **When.** The handler ends after `WaitAsync` has thrown for the timeout, but before the `finally` checks
    `running.IsCompleted`.
  - **What happens.** That branch releases at once, never reads `running.Exception`, and logs no
    `AbandonedHandlerEnded`. A faulted handler then surfaces only as an `UnobservedTaskException`.
  - **Effect.** Harmless.
  - **Fix.** In that branch, when `running.IsFaulted`, read `running.Exception` and log it too.
- **N3 (Minor).** The real-time wait in concern 1, if the controller wants the test rule kept strictly.

### Out-of-Scope Observations

- `CommandStatus.JobGone` is a new public member of `IProcessEngine.cs`'s `CommandStatus`. Its docs say that only
  lease-bearing commands get it, so Plan 3's HTTP mapping never sees it from the API.
- F27: Task 9's shared poll-loop helper now has only one user, `OutboxDispatcherService`, as the report notes. The
  controller should adjust Task 9's brief.

### Verdict

**Fix round:** All findings addressed, no new Critical or Important breakage. N1 to N3 are Minor and go to the
ledger.

**Task quality:** Approved.
