# Task 8 report: timer start events

**Status:** DONE_WITH_CONCERNS · **Commit:** `a35e600 feat(runtime): timer start events scheduled at deploy and fired on the cycle grid`

## What was built

### `Engine.Persistence`

- **`ScheduledTimerStart`** and **`DeploymentResult.TimerStarts`**: empty when no new version is made.
- **`Jobs/TimerStartJobs.cs`**
  - `TimerStartPayload`:
    - Its members, `From`, `ToCycle`, `ToJson` and `Parse` are as the brief gives them.
    - It is serialized with STJ source generation in camelCase.
    - It keeps the **offset** of `Start`, because a grid of months or years is counted in that offset.
    - `Parse` throws `JsonException` for `null`, a missing member (`RespectRequiredConstructorParameters`) or an unknown member. It also throws for an interval that is not positive; a zero interval would divide by zero in `TimerCycle`.
  - `NextTimerStart`.
  - An internal `TimerStartJobs` with the two statements: delete the timer-start jobs of every version of `(tenant, key)`, and insert one.
- **`DefinitionStore.DeployAsync`**
  - **Planning, before the transaction.** For each timer start event it calls `Timer.ResolveFirst(new EvaluationContext([], now))`.
    - An `ExpressionEvaluationException` becomes `ParseError(startEvent.Id, InvalidTimer, message)`.
    - A `null` result (a cycle with nothing left) is not scheduled, and neither is a one-off timer with `DueAt <= now` (R47, K35).
  - **These results count only for a new version.** The errors are returned after the dedup check, so redeploying the latest document stays a no-op even if its timer can no longer be computed.
  - **On a new version,** under the existing exclusive lock, one batch deletes the key's timer-start jobs and inserts the planned ones: `retries 0`, with `payload` only for a cycle.
  - The deploy transaction now names `IsolationLevel.ReadCommitted`. Behaviour is unchanged, because Npgsql already sends `READ COMMITTED` for `BeginTransactionAsync()`. The code depends on it (see Self-review).
- **`IInstanceStore.CommitTimerStartAsync(TimerStartFire)`** runs one transaction and one batch, in this order:
  1. `DefinitionLock.Shared`;
  2. `DELETE job` by `(tenant, id)`;
  3. the instance commit's statements;
  4. the next job's `INSERT`.
  - If the delete does not affect exactly one row, it rolls back and returns `JobGone` (**P13: reuses Task 7's outcome**).
  - It throws `ArgumentException` unless the commit is at version 0 with no consumed job and no idempotency key.
- **F27:** `CommitAsync` and `CommitTimerStartAsync` share `AppendCommit` (statements (1)–(5) of Task 5) and `RunAsync` (transaction, outcome from row counts, rollback).
- **`Pg.NullableJsonb`** is added.

### `Engine.Runtime`

- **`Jobs/TimerStartRunner.FireAsync(job)`**
  1. `definitions.GetAsync(tenant, job.DefinitionId)`.
  2. `commands.PrepareStart(def, new StartInstance(ids.NewId(), null, null, job.ElementId))`. **P11:** every attempt gets a new instance id.
  3. The next firing:
     - no payload means there is none;
     - otherwise `cycle.TryFirstAfter(max(now, job.DueAt))` runs on the grid;
     - `false` means the cycle stops, with a Warning logged **only after the commit succeeds**, so a firing that is `JobGone` or fails does not claim it;
     - `null` means the repetitions are used up;
     - otherwise the new job gets the old payload unchanged.
  4. `CommitTimerStartAsync`.
  - It is resolved from DI only (F14).
  - F24 (metrics) stays Task 12's. The runner is a single class with one entry point.
- **`JobExecutor`** takes `TimerStartRunner` in its constructor and sends `TimerStart` jobs to it. `JobGone` is logged (`TimerStartJobGone`, 1009).
  - Engine failures follow Task 7's backoff: no retry is used up, and there is no incident.
- **Logs:** `TimerStartCycleStopped` (1008, Warning) and `TimerStartJobGone` (1009).
- **DI:** `TryAddSingleton<TimerStartRunner>()`.

### Tests
- **`InterceptingInstanceStore`** implements `CommitTimerStartAsync`. It runs the same `BeforeCommit` hook on `fire.Start`, and the call counts in `CommitCalls`.
- **Removed** Task 7's `Timer_start_jobs_are_not_run_yet`: it described the placeholder this task replaces. `A_failing_firing_backs_off_and_the_retry_starts_a_new_instance_id` now covers the engine-failure path for timer-start jobs.

## TDD evidence

**RED.** The tests and API were written first, with the new members stubbed:
- `CommitTimerStartAsync`, `TimerStartRunner.FireAsync` and the `TimerStartPayload` methods threw `NotImplementedException`;
- deploy did not schedule anything yet.

`dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~TimerStartTests"`
```
Failed!  - Failed:    26, Passed:     4, Skipped:     0, Total:    30
```
The 4 that passed assert that no job is scheduled, which is trivially true before the feature exists.

**GREEN.** `TimerStartTests|DefinitionStoreTests` gave 45/45 on the first run.

**Final:**
- `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
- `dotnet test BpmnEngine.slnx`: Engine.Core.Tests 914/914, Engine.Integration.Tests 257/257.
- The integration suite was green on 3 runs.

**Mutation checks** (each reverted):

| Mutation | Result |
|---|---|
| no shared lock in the firing | `A_firing_waits_while_a_deployment_holds_the_lock` fails |
| the fired-job row count ignored | the two-workers, new-version-first and lost-job-log tests fail (3) |
| next time counted from `job.DueAt` only | `Missed_occurrences_coalesce_into_one_start` fails |
| deploy at `RepeatableRead` | `Deploy_waits_for_a_firing_and_removes_the_job_it_inserted` fails |
| deploy back to the parameterless `BeginTransactionAsync()` | **survived** (see below) |

The surviving mutation showed that my worry was unfounded: the old code was already read committed. At first I had written the deploy-wait test as a theory with the database default set to `repeatable read`. That part proved nothing, so I removed it; the test is now a plain `[Fact]`. The comment in `DefinitionStore` is reworded to match.

## Tests (`TimerStartTests`)

All the tests in the brief are there.
- The race test, `Deploy_racing_with_a_firing_never_leaves_the_old_timer_running`, runs 20 rounds on fresh databases. Each round also asserts that an instance exists exactly when the firing returned `Committed`.

Added:
- **Deterministic versions of both race orders:**
  - `Deploy_waits_for_a_firing_and_removes_the_job_it_inserted`: a raw transaction holds the shared lock and has inserted the next job, and the deploy waits (seen in `pg_locks`);
  - `A_firing_waits_while_a_deployment_holds_the_lock`;
  - `A_new_version_deployed_before_the_firing_commits_makes_it_JobGone`.
- **Deploy:**
  - two timer start events;
  - a future `timeDate` with `+03:00`, stored and reported in UTC;
  - past-date cases, including `DueAt == now` and a finished cycle;
  - a rejected new version keeps the old schedule;
  - other processes and tenants are left alone;
  - redeploying a version whose timer can no longer be computed changes nothing.
- **Firing:**
  - an engine failure backs off, and the retry uses a new instance id (P11);
  - a cycle whose next time cannot be computed stops with a warning;
  - a lost job is logged by the executor;
  - an instance that ends in its first command;
  - the payload round-trip, with offset and calendar interval;
  - unreadable payloads (6 cases).

## Files changed

- Created:
  - `src/Engine.Persistence/Jobs/TimerStartJobs.cs`
  - `src/Engine.Runtime/Jobs/TimerStartRunner.cs`
  - `tests/Engine.Integration.Tests/Runtime/TimerStartTests.cs`
- Modified:
  - `src/Engine.Persistence/Definitions/{DefinitionStore,DeployedDefinition}.cs`
  - `src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`
  - `src/Engine.Runtime/Jobs/JobExecutor.cs`
  - `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`
  - `tests/Engine.Integration.Tests/Infrastructure/InterceptingInstanceStore.cs`
- Outside the brief's list:
  - `src/Engine.Persistence/Pg.cs`: `NullableJsonb`.
  - `src/Engine.Runtime/Log.cs`: the two new messages (F12 allows it).
  - `tests/Engine.Integration.Tests/Runtime/JobExecutorTests.cs`: removed the placeholder test.

## Self-review

- **Both sides of the lock.**
  - Deploy takes the exclusive lock as its first statement and runs read committed, so its later statements see the next job that a firing it waited for has inserted.
  - The firing takes the shared lock before touching the job row, so both sides lock in the same order (advisory lock, then rows) and cannot deadlock.
  - Two firings of one job are serialized by the row lock of the `DELETE`. The loser then affects 0 rows and rolls back.
- All SQL is constant text with parameters, and every statement filters by tenant. Every time goes through `Pg.Timestamp`.
- A firing writes within the row budget: the instance commit, plus one job `DELETE` and at most one `INSERT`.
- No analyzer rule was turned off, and there is no `[SuppressMessage]`.

## Concerns

1. **The timer-start job's delete is not fenced by the lease.**
   - It deletes by `(tenant, id)`, as the brief gives the statement.
   - P13 fences executor *job commands*, so that a late worker cannot decide a job's last attempt. A timer-start job has no attempts to decide: whoever deletes the row first starts the one instance, and the other gets `JobGone`.
   - Fencing would need the worker id, which `FireAsync(AcquiredJob)`'s fixed signature does not carry. If the controller wants it anyway, the change is small.
2. **A one-off timer start due exactly now is silently not scheduled,** including `timeDuration` `PT0S`. This follows the brief's rule (cycle-less and `DueAt <= now`). `PT0S` is a legal but odd model, and the only sign is that `TimerStarts` is empty.

## Disputed findings

None.
