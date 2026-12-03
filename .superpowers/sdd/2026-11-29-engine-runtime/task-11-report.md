# Task 11 report

**Status:** DONE · **Commits:**
- `7e35e96 fix(runtime): Task 10 review follow-ups`
- `1483ed6 test(runtime): concurrency and crash-recovery suite with consistency checker`

---

## Commit 1: `7e35e96`, Task 10 review M1, M3 and M4 (M2 accepted as is)

- **M1: job acquisition backs off.**
  - `PollingLoop`'s failure counting is now the internal `FailureBackoff`. The wait doubles from the loop's interval up to 60 s, resets on success, and restarts after a round that ran for 60 s or more.
  - `JobExecutor.RunAsync` uses `FailureBackoff` for failed acquisitions, so the loop no longer retries at the flat `PollInterval`.
  - `PollingLoop` itself uses the same class, so the rule has one implementation.
- **M3: the maintenance options are checked in every role.**
  - The check is now `MaintenanceOptions.Validated()`, used by `EngineMaintenance` and by `DatabasePreparationService`.
  - An API host with `MonthsAhead` < 1 now fails at `StartAsync` with an `ArgumentException` naming the option, and prepares nothing.
- **M4: the hosts that only prepare the database run on a `FakeTimeProvider`** fixed at 2026-06-30T23:59Z.
  - The blocked-partition test also asserts that the next month is not named in the error, and the no-migration test checks the month two ahead.
  - The real-time smoke test reads the month once, before the host starts.
- **Tests:**
  - `RecordingTimeProvider` moved out of `PollingLoopTests` into `Infrastructure/`. It now also has `UntilWaitsAsync(n)`.
  - New: `JobExecutorTests.Failed_acquisitions_wait_longer_each_time` (waits 0.5, 1, 2, 4, 8, 16 s) and `HostingTests.An_api_host_with_too_few_months_ahead_does_not_start` (0 and −1).
- **TDD.** I wrote the fix before its tests. For the RED evidence I put HEAD's `JobExecutor.cs` and `DatabasePreparationService.cs` back: the 3 new cases failed. With the fix restored they passed.
  - The first attempt to swap the files did nothing, because zsh does not split a variable on spaces; it only showed GREEN. The second run, with explicit paths, gave the RED above.
- **Verification before the commit:** build 0 warnings, 0 errors; tests 914 + 331.

---

## Commit 2: `1483ed6`, Task 11

### `ConsistencyChecker.AssertAsync(harness)`

It first dispatches the outbox, then collects **every** violation and fails with one message that names the instance and the row, showing up to 50 problems.

Invariants:
1. **Side tables match each active instance's state.**
   - The `user_task` ids are exactly the `WaitRefId`s of the `UserTask` tokens.
   - The `job` ids, leaving out `TimerStart`, are exactly the `WaitRefId`s of the `Job`/`Timer` tokens plus all `Boundaries[].JobId`.
   - The `incident` ids are exactly `Incidents[].Id`.
2. **No row of these tables belongs to an instance that is not active.**
3. **No instance is both active and ended.**
4. **The history is whole.**
   - After dispatching, the outbox is **empty**. That includes set-aside rows: a test that sets a row aside has to fix it first.
   - Each instance, active or ended, has history.
   - Versions run 1, 2, … without a gap, and ordinals run 0, 1, … without a gap within each version.
   - No `(instance, version, ordinal)` appears twice. No history exists for an unknown instance.
   - Stricter than the brief: an active instance's last history version equals its `version`.

**`ConsistencyCheckerTests`** (10, not in the brief): one consistent database, and nine deliberate breaks. Each break is a single SQL statement, and the test expects the checker's message.
- This makes sure the checker's silence in the other suites means something.
- Together the breaks cover every invariant: a missing task row, a missing boundary job, an unknown task row, a row of an ended instance, both active and ended, an ordinal gap, a duplicate event, history behind the version, and a set-aside outbox row.

### The suites

Every test ends with `ConsistencyChecker.AssertAsync`. Per F6, `InstanceContentionTests` and `JobRaceTests` run in real time (`realTime: true`, real 5 ms conflict backoff, `Task.WhenAll`), and `CrashRecoveryTests` run on the fake clock.

**`InstanceContentionTests`**
- All 5 tests of the brief are there.
- `Instances_do_not_interfere` asserts **400 commits for 200 starts plus 200 completions**, which means no conflict at all.
- Added `Parallel_keyed_repeats_of_one_completion_apply_once`: 20 tasks × 3 parallel keyed completions. Exactly one is `Applied` and the other two `Duplicate`, with the same instance, never `TaskNotFound`.

**`JobRaceTests`**
- The brief's 3 tests are there.
- `Two_dispatchers_and_two_executors_keep_history_consistent` runs the way the hosts do: two `OutboxDispatcherService` loops, two workers in **`RunAsync`** (continuous acquisition, P12), and a client completing the `after` tasks, all at once.
- Added `Failing_handlers_end_each_job_in_one_outcome`: 100 instances under 4 workers, with flaky handlers (retries 2).
  - Each job ends in exactly one outcome: `after` for two thirds of them, one `JobFailed` incident for the doomed third.
  - The handler is called exactly 200 times.

**`CrashRecoveryTests`**
- The brief's 5 tests are there.
- **F19** is the last-attempt variant: the `FailJob` commit crashes once. There is no incident, retries stay at 1, and the job is due again at T0+10 s. On the rerun the same JobId runs a second time, giving exactly one `JobFailed`.
- **P16** is the mid-batch dispatcher crash: a `BEFORE INSERT` row trigger raises `P0001` on ordinal 4 of the 20th instance. The whole batch rolls back (outbox 20, history 0). After `DROP TRIGGER`, there are 100 unique events.
- Added, to exercise the controller's rulings end to end:
  - **P10:** `A_commit_that_went_through_but_reported_failure_is_not_applied_twice`. The hook stores the commit through a real `PostgresInstanceStore` and then throws `NpgsqlException`. The keyed retry is `Duplicate`; still version 2, one `t2` task.
  - **P10 + P13:** `A_job_whose_commit_went_through_but_reported_failure_does_not_run_again`. The worker treats the error as an engine failure. Its fenced reschedule finds the job gone (`JobLeaseLost`), so the handler runs exactly once, even five minutes later.
  - **P15:** `A_refused_history_row_waits_aside_and_replays_after_the_fix`. A CHECK refuses one of three instances: 10 events are written and 1 row goes to `history_failed`. After the constraint is dropped and `kind` is reset to `history`, the checker's dispatch replays the row and the history is whole.

### Results
- **No production or Core defect was found** (F26 did not apply). No production file changed in the Task 11 commit.
- **The one red run came from the tests' own setup.** On the first run, three 100-way contention tests failed with `53300: sorry, too many clients already`.
  - Each test database had Npgsql's default pool of 100 connections, while the container allows 100 in total and the test classes run in parallel.
  - **The fix is in the test setup only:**
    - `PostgresFixture` starts PostgreSQL with `max_connections=500`;
    - `TestDatabase` caps each test's pool at `MaxPoolSize = 30`. A test that runs more commands at once now waits for a connection, as a node does at its pool limit.
- **Three runs of the concurrency suite in a row:** 18/18 each time, before the checker tests were added.
- **Final:**
  - `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
  - `dotnet test BpmnEngine.slnx`: Engine.Core.Tests 914/914, Engine.Integration.Tests 359/359.
  - The whole integration suite was green on 3 runs in a row; nothing was flaky.

### Files changed
- **Created:**
  - `tests/Engine.Integration.Tests/Infrastructure/ConsistencyChecker.cs`
  - `tests/Engine.Integration.Tests/Concurrency/{InstanceContentionTests,JobRaceTests,CrashRecoveryTests,ConsistencyCheckerTests}.cs`
- **Modified (test setup):** `tests/Engine.Integration.Tests/Infrastructure/{PostgresFixture,TestDatabase}.cs`.

## Concerns
1. **The test pool cap is not a production setting.** The connection-limit failure only shows that a node's `NpgsqlDataSource` (pool 100 by default) and PostgreSQL's `max_connections` have to be sized together for 4000 commands/s. That belongs to Plan 3's host configuration and Plan 5's load test.
2. **`Two_dispatchers_and_two_executors_keep_history_consistent` polls in real time for up to 60 s.** It uses `Eventually` to complete tasks as they appear. That is intended for this real-concurrency suite, and it took about a second in each run.

## Disputed findings
None.
