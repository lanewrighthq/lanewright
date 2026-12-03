# Task 11 review: concurrency and crash-recovery suites (with the Task 10 follow-ups)

Base `b7ac6f1`, head `1483ed6`, two commits: `7e35e96` (Task 10 M1, M3, M4) and `1483ed6` (Task 11). Diff
`review-t11-r0.diff`.

I read the production changes and the four new suites, the checker and the infrastructure changes in full. I skimmed
`ConsistencyCheckerTests` by its break statements and expected messages.

Outside the diff I read only the pre-flight rulings F6, F10 and F19 (`preflight.md`), to check them against the tests.
For the mutation reasoning in risk 1, I relied on `JobExecutor`/`JobStore`/`CommandProcessor` as I reviewed them in
Tasks 6 to 8.

I re-ran no tests. The controller verified 0 warnings, Core 914/914 and Integration 359/359, and the implementer
reports three green runs.

## Spec Compliance

- ✅ **Spec compliant.**
  - **`ConsistencyChecker.AssertAsync(harness)`** checks all four of the brief's invariants and adds two more: "an
    active instance's history ends at its version" and "no history for an unknown instance". It collects every
    violation into one message that names the instance and the row (`ConsistencyChecker.cs`, diff 1135-1227).
  - **The brief's 13 tests are present**, and every test ends with `ConsistencyChecker.AssertAsync`.
  - **F6.** `InstanceContentionTests` and `JobRaceTests` build their harness with `realTime: true`, and therefore with
    the real 5 ms conflict backoff. `CrashRecoveryTests` use the fake clock.
  - **F10 as amended by P16.** A `BEFORE INSERT` row trigger raises P0001 on ordinal 4 of the last of 20 instances.
    The test asserts `RaiseException`, 20 `history` rows in the outbox and an empty history. After `DROP TRIGGER` it
    asserts 100 events, all distinct (diff 633-664).
  - **F19.** `ServiceThenTask(retries: 1)`, with `BeforeCommit` throwing on the commit that holds an `IncidentRaised`.
    After the first run there is no incident, retries are still 1, and the job is due at T0+10 s. After
    `AdvanceAsync(10 s)`, the handler has seen the same JobId twice and there is exactly one `JobFailed` (diff
    523-556).
  - **F26.** No Core or production file changed in the Task 11 commit, and the report names no Core defect.
- **Extra, all in scope:**
  - `ConsistencyCheckerTests`: nine deliberate one-statement breaks, plus a clean pass. These make the checker's
    silence in the other suites mean something.
  - Tests for P10 (keyed and job variants), P13 + P10, P15 replay, keyed parallel repeats, and failing handlers under
    four workers.
- **Changes to the test infrastructure:**
  - `max_connections=500` on the test container, and `TestDatabase.MaxPoolSize = 30`.
  - These are justified by the `53300` failure the report describes. They change test plumbing only.

## Strengths

- **The checker is built to be trusted.** It dispatches first, compares exact id sets per active instance in both
  directions, and treats a set-aside outbox row as a failure. Each of its nine breaks has a test that expects the
  checker's own message (`ConsistencyCheckerTests.cs`, diff 345-461).
- **The race tests assert outcomes per instance, not in aggregate.**
  - `Completion_racing_with_its_boundary_timer_has_exactly_one_winner` pairs each completion result with its
    `FireTimer` result. It requires either Completed+Unchanged with no task, or TaskNotFound+Applied with
    `[escalate]`. It also requires that the instance has no job rows.
  - `Instances_do_not_interfere` pins zero conflicts as exactly 400 commits.
- **The P10 tests store the commit through a real `PostgresInstanceStore` inside the hook, then throw.** That is an
  honest model of "COMMIT succeeded, the reply was lost". The keyed client retry gets `Duplicate`, and the worker's
  fenced give-back finds the job gone. In both cases the handler or command runs exactly once.
- **`Two_dispatchers_and_two_executors_keep_history_consistent` runs the way production does:**
  - two `OutboxDispatcherService` loops;
  - two workers in `RunAsync` (P12);
  - a client completing tasks as they appear;
  - all at the same time, with a clean shutdown checked.
- **The follow-ups are made at one point each.**
  - **`FailureBackoff`** is a single class used by both `PollingLoop` and `JobExecutor.RunAsync` (M1).
  - **`MaintenanceOptions.Validated()`** is called by both `EngineMaintenance` and `DatabasePreparationService` (M3).
  - **Hosting tests on a fixed clock (M4).** They use a `FakeTimeProvider` fixed at 2026-06-30T23:59Z, one minute
    before a month boundary. This proves the injected clock is the one being used.

## Task-specific risks (one focused check each)

1. **Real concurrency.** I reasoned through the mutations against the tests (diff 762-937 and 991-1111).
   - **Both suites really overlap.** They use `Task.Run` fan-outs over `Task.WhenAll` on the real clock, and every
     assertion is an invariant, so the outcome does not depend on scheduling.
   - **Strongest test: `Ten_parallel_completions_on_one_instance_all_apply`.**
     - Suppose the version guard is removed (`UPDATE … WHERE version = $3` dropped). All 10 commits succeed at
       their first attempt, each from the version-1 state, and the last writer wins.
     - The stored join then holds one arrival, and the state still waits for 9 tasks whose rows were deleted.
     - `tasks == [after]` fails, and the checker reports nine "waits for user_task … which has no row".
   - **Acquisition.**
     - Without the `locked_until` filter, jobs are acquired twice. `Four_executors_run_every_job_exactly_once` fails
       on `Handler.Calls == 200` with 200 distinct ids.
     - Without `SKIP LOCKED` (plain `FOR UPDATE`), workers block and re-check rather than double-acquire, so nothing
       fails. That is correct: `SKIP LOCKED` is for throughput, not correctness.
   - **Two gaps: R15 and P13 regressions are not caught here** (M1).
     - If the commit's consumed-job delete is removed, the job is not run twice. When its 60 s lease ends, the
       unchanged path (no waiting token) consumes it, so the race tests pass, only slower.
     - Leases never expire in these suites, so the P13 fence is never exercised.
     - The deterministic tests of Tasks 5 and 7 do cover both.
   - **Pass, with M1.**
2. **Crash recovery.** I checked `CrashRecoveryTests` (diff 505-705).
   - **The clock.** All tests use the fake clock (F6).
   - **Dead worker.** `AcquireAsync("dead")`, then `RunOnce` takes 0 jobs. `AdvanceAsync(60 s)` runs the handler once
     and gives `[after]`.
   - **Last attempt (F19).** Covered as described above. The brief's original success-path crash is Task 7's
     `Engine_failure_backs_off_without_consuming_retries`, which is the duplication F19 removed.
   - **Crash before commit.** The exception reaches the caller with version 1, the task open and no new outbox row;
     the retry is `Applied`.
   - **Mid-batch dispatcher crash (P16).** The whole batch fails, and replaying it gives 100 unique events.
   - **Timer start after a dead worker.** Zero instances until the lease ends, then one instance, with the next job at
     T0+2h.
   - **Pass.**
3. **ConsistencyChecker.** I checked `ConsistencyChecker.cs` and the break tests.
   - **Active instances.** Their side-table sets are compared both ways, and rows that appear twice are flagged:
     - tasks: the `UserTask` wait refs;
     - jobs: the Job/Timer wait refs plus all boundary job ids, leaving out `TimerStart`;
     - incidents.
   - **Orphans.** A row of a task, job or incident whose instance is not active is flagged.
   - **Active and ended.** An instance in both tables is flagged.
   - **History.** It is checked after dispatch, and the outbox must be empty, set-aside kinds included:
     - versions run 1…n and ordinals 0…k in each, with no duplicates;
     - an active instance's last version equals its `version`;
     - no history for an unknown instance.
   - **Orphans and missing rows both fail.** Breaks 1 to 4 show it.
   - **Pairing.** "History pairing" here means sequence integrity, as in the brief's invariant 4. Events are not
     matched to side-table rows, which the brief does not ask for.
   - **Pass.**
4. **Flakiness.** I checked every real-time wait and every exact count.
   - **Exact counts that do not depend on timing:**
     - 400 commits: each instance is touched by one worker only, so a conflict is impossible.
     - `{Applied, Unchanged}` for a duplicate fire: the row lock serializes it.
     - One Applied and two Duplicate for keyed repeats: the loser's reload by task id finds the task gone, and the
       key is committed with the winner.
     - 200 handler calls with flaky handlers: two attempts per job, either way.
   - **Real-time waits.**
     - `Eventually(…, 60 s)` in the end-to-end race takes about a second per the report.
     - The 10 s `WaitAsync` guards on the backoff tests use a `RecordingTimeProvider`, so no real waiting happens.
   - **Pool.** The pool cap of 30 against 100-way fan-outs makes commands queue for a few milliseconds, far inside
     Npgsql's 15 s connection timeout.
   - **Two loose ends:**
     - `RunUntilNoJobsAsync` has no bound of its own: a regression hangs until xUnit's timeout (M1).
     - The hosting smoke test still reads the wall-clock month in the fragile direction (M2).
   - **Pass, with M1 and M2.**
5. **Task 10 follow-ups.** I checked commit `7e35e96`.
   - **M1.** `JobExecutor.RunAsync` waits `backoff.Failed(started)` after a failed acquisition and calls
     `backoff.Succeeded()` after one that works (diff 94-125). `Failed_acquisitions_wait_longer_each_time` pins
     0.5, 1, 2, 4, 8, 16 s.
   - **M3.** `DatabasePreparationService` validates `MaintenanceOptions` in a field initializer, so an API host fails
     at `StartAsync` and prepares nothing. A theory covers `MonthsAhead` 0 and −1.
   - **M4.** The preparing-only hosts run on `FakeTimeProvider(FixedNow)`. The blocked test also asserts that the
     next month is not named in the error, and the no-migration test checks the month two ahead.
   - **Pass, except M2 for the real-time smoke test.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1. The job races cannot catch an R15 or P13 regression, and nothing bounds them in time**
  (`JobRaceTests.cs`, diff 979-986).
  - **What happens.**
    - `RunUntilNoJobsAsync` loops while any job row exists, with no time limit.
    - If the consumed-job delete regressed, each job would stay leased for 60 s. It would then be consumed by the
      unchanged path without a second handler call, so all three race tests would pass, just over a minute slower.
    - Leases never expire in these tests, so the lease fence of P13 is never under concurrent load.
  - **Fix.**
    1. Bound the loop well under the lease, e.g. `.WaitAsync(TimeSpan.FromSeconds(30), Ct)`. That turns an R15
       regression into a failure and a hang into a timeout.
    2. Add one race with a short lease (for example `LeaseDuration = 2 s`, `HandlerTimeout = 1 s`) and handlers that
       sometimes stall past the timeout. Its asserts: each job ends in exactly one outcome, and the checker passes.
- **M2. The hosting smoke test reads the month in the fragile direction**
  (`HostingTests.cs`, `Host_prepares_an_empty_database_and_runs_the_workers`).
  - **What happens.** The month is now read before `host.StartAsync`, with the comment "the real clock runs on". If
    the clock crosses a month boundary between that read and the host's `EnsureAsync`, the host prepares
    M+1 to M+3 and the test looks for M, which does not exist.
  - **Why the old order was safe.** Reading after start is the safe direction: the host prepared M to M+2, and a read
    in M+1 finds M+1. The window is tiny (UTC midnight at a month end), but the comment's reasoning is backwards.
  - **Fix.** Read the month after `StartAsync`, or assert that the partition of either the month before or the month
    after start exists.

The implementer's concerns:
1. **The production pool size.** Agreed: it belongs to Plan 3 and Plan 5.
2. **The 60 s `Eventually`.** Accepted: it is bounded, this suite runs on real time on purpose, and it took about a
   second.

## Assessment

**Task quality:** Approved

**Reasoning:** The suites assert invariants, not timings, on real concurrency where F6 asks for it and on the fake
clock for crashes. A checker whose own tests prove it detects each kind of inconsistency backs them. The amended F10
and F19 tests and the P10, P13 and P15 end-to-end tests exercise the rulings they name. The Task 10 follow-ups are
each made at one point. What remains is test strength: bound the job races and stress expired leases once, and fix
the direction of the smoke test's month read.

Counts: Critical 0 / Important 0 / Minor 2.
