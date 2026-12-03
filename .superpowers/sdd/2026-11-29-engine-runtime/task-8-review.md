# Task 8 review: timer start events

Base `1cef021`, head `a35e600` (one commit), diff `review-t8-r0.diff` (13 files, +870/−32). I read the production
code in full and the race and failure tests in full, and skimmed the other tests by name and body.

Outside the diff I read only `src/Engine.Persistence/Definitions/DefinitionLock.cs`. It shows that both locks are
transaction-level advisory locks (`pg_advisory_xact_lock` / `pg_advisory_xact_lock_shared`), which risk 2 depends
on.

I re-ran no tests. The controller verified 0 warnings, Core 914/914 and Integration 257/257.

## Spec Compliance

- ✅ **Spec compliant.**
  - **API.** It matches the brief:
    - `ScheduledTimerStart`, `DeploymentResult.TimerStarts`;
    - `TimerStartPayload` with `From`, `ToCycle`, `ToJson` and `Parse`, serialized by STJ source generation in
      camelCase;
    - `NextTimerStart`, `TimerStartFire`;
    - `IInstanceStore.CommitTimerStartAsync`;
    - `TimerStartRunner.FireAsync`, with the brief's constructor.
  - **Deploy planning** (`DefinitionStore.cs:72-73, 98-101, 151-182`):
    - `ResolveFirst(new EvaluationContext([], now))` is called for each timer start event.
    - An `ExpressionEvaluationException` becomes `ParseError(id, InvalidTimer, …)`.
    - A `null` occurrence, or a one-off with `DueAt <= now`, is not scheduled.
    - A cycle's payload is `TimerStartPayload.From(cycle).ToJson()`.
  - **Replacing the jobs** (`DefinitionStore.cs:123, 184-202`). Under the exclusive lock, after the definition
    INSERT, the deploy deletes the key's timer-start jobs and inserts the planned ones. An identical redeploy returns
    before any of this.
  - **Firing** (`TimerStartRunner.cs:792-834` in the diff).
    - It loads the job's own definition and calls `PrepareStart` with a new `ids.NewId()` on every call.
    - The next time is `TryFirstAfter(max(now, DueAt))` on the payload's grid.
    - `false` stops the cycle with a warning. A `null` next time means the repetitions are used up.
  - **The firing's transaction** (`PostgresInstanceStore.cs`, diff 374-401). In order: `DefinitionLock.Shared`, then
    the `DELETE` of the fired job by `(tenant, id)`, then the instance commit's statements, then the next job's
    INSERT. A fired-job row count other than 1 rolls back and returns `JobGone`.
  - **Executor.** `JobExecutor` takes `TimerStartRunner` in its constructor and sends `TimerStart` jobs to it.
  - **Tests.** All 11 brief tests are present.
- **Extra.**
  - Outside the file list:
    - `Pg.NullableJsonb`;
    - two `[LoggerMessage]` methods (F12 allows it);
    - the removal of Task 7's placeholder test, whose behaviour this task replaces.
  - The ~19 extra tests are in scope. The deterministic versions of both race orders are particularly good.
  - `AppendCommit`/`RunAsync` is shared between `CommitAsync` and `CommitTimerStartAsync`, as F27 rules.
- ⚠️ **Cannot verify from this diff:**
  - **Task 12.** It must route timer starts through the metrics helpers (F24), and its `TimerStartRunner` change must
    keep the runner DI-resolved (F14).
  - **Task 12.** A timer start that fails every time (see risk 4) is visible only as repeated Error logs until
    `engine.commands{outcome=failed}` exists.

## Strengths

- **The lock protocol is right, and both orders are pinned deterministically.**
  - `Deploy_waits_for_a_firing_and_removes_the_job_it_inserted` holds the shared lock in a raw transaction with the
    next job already inserted, and confirms the deploy is waiting through `pg_locks`.
  - `A_firing_waits_while_a_deployment_holds_the_lock` covers the reverse.
  - `A_new_version_deployed_before_the_firing_commits_makes_it_JobGone` covers a cancellation that comes first.
  - The 20-round race test additionally asserts that an instance exists exactly when the firing returned
    `Committed`.
- **The explicit `IsolationLevel.ReadCommitted` on deploy is documented with its reason:** the deploy's statements
  must see the job a firing it waited for inserted. The report is candid that the mutation back to the old
  constructor survived, because the old code was already read committed, and that the misleading theory was removed.
- **The cycle-stopped warning is logged only after a successful commit,** so a firing that is `JobGone` or fails does
  not claim the stop.
- **`TimerStartPayload` keeps `Start`'s offset,** so month and year grids stay right. `Parse` rejects a missing,
  unknown or non-positive member, so a zero interval can never reach `TimerCycle`.
- **Timer errors are returned only after the dedup check** (`DefinitionStore.cs:93-101`). Redeploying the latest
  document, even one whose timer can no longer be computed, stays a no-op, and the schedule is kept.

## Task-specific risks (one focused check each)

1. **Exactly-once starts (K34, P11).** I checked `CommitTimerStartAsync` (diff 374-401) and `TimerStartRunner.FireAsync`.
   - **Two firings of one job.** The fired-job `DELETE` is a row lock, so two firings are serialized. The loser
     re-evaluates after the winner commits, deletes 0 rows, and rolls back with `JobGone`. This includes its
     instance INSERT and its next-job INSERT.
   - **New id per attempt.** Every `FireAsync` call makes a new instance id (`ids.NewId()` inside the call).
     `A_failing_firing_backs_off_and_the_retry_starts_a_new_instance_id` asserts two distinct ids.
   - **Test.** `Two_workers_firing_the_same_timer_start_start_one_instance` gives `{Committed, JobGone}`, one
     instance, one outbox row and one next job at T0+2h.
   - **The implementer's argument for not fencing the delete by the lease is sound.**
     - P13 exists because a service job's last attempt can be decided wrongly. A late `FailJob` turns into an
       incident although the new owner's handler succeeds. A timer-start job has no attempts and no handler
       outcome: whichever worker deletes the row first starts the single instance for that occurrence. The other
       worker gets `JobGone`, and its own fenced reschedule writes nothing.
     - A late worker that wins only makes the firing a little earlier than a backed-off retry would have. It never
       makes a second instance.
     - No change is needed. Optionally, the remark in `TimerStartRunner` could say why P13 does not apply.
   - **Pass.**
2. **Deploy interplay (K33, K34).** I checked `DefinitionStore.cs:75-129, 184-202` and `DefinitionLock.cs:10-11`.
   - **Deploy order.** The deploy takes `pg_advisory_xact_lock` as its first statement. It deletes the timer-start
     jobs of every version of `(tenant, key)` and inserts the new ones, all in its read-committed transaction.
   - **Firing order.** The firing takes `pg_advisory_xact_lock_shared` as the first statement of its batch, before
     it touches any row.
   - **Deploy commits first.** The firing waits on the lock. Its `DELETE` then runs on a newer snapshot, finds the
     old job gone, and the firing returns `JobGone`.
   - **Firing commits first.** The deploy waits, then its `DELETE` sees the firing's newly inserted job, whose
     `definition_id` belongs to the key, and removes it.
   - **No window.** A leased job that is not yet firing has no lock that would keep it from the deploy's delete. Its
     later firing gets `JobGone`, and its fenced reschedule hits 0 rows. So there is no window in which both
     versions fire.
   - **No deadlock.** Both sides take the advisory lock before any job row.
   - **Pass.**
3. **Grid and edge cases (R47, K35).** I checked `TimerStartRunner.NextFiring`, `PlanTimerStarts` and
   `TimerStartPayload`.
   - **Grid.** The next firing is `TryFirstAfter(max(now, DueAt))` on the payload's cycle, and the payload is carried
     on unchanged. `Missed_occurrences_coalesce_into_one_start` gives one instance after a 3.5 h gap, then T0+4h and
     T0+5h. The retry test is back on the grid at T0+2h.
   - **Past and uncomputable timers (K35).**
     - A past `timeDate` and a finished cycle are not scheduled, with `TimerStarts` empty.
     - An uncomputable first occurrence rejects the deploy with `InvalidTimer`, and nothing is written.
   - **`PT0S` / "due exactly now":** see M1. The current `<=` treats a one-off that is due now as missed. I
     recommend firing it rather than rejecting the deploy.
   - **Pass.**
4. **Failure paths (K30, F18, P11).** I checked `JobExecutor.cs` (diff 721-753) and the engine-failure path from
   Task 7.
   - **Engine path.** These all take Task 7's engine path:
     - a missing definition (`InvalidOperationException`);
     - an unreadable payload (`JsonException`);
     - a commit failure;
     - any `PrepareStart` exception.

     Each is logged at Error, and the job is rescheduled under its lease with `consumeRetry: false` (a timer-start
     job has `retries 0`). The backoff is capped at 10 min, so a persistent failure retries slowly, not in a hot
     loop. F18 accepts this cost.
   - **Process problems.** An expression error inside the process is the core's business: it raises an incident in
     the new instance's state, and the instance still starts.
   - **No duplicate starts.** The retry uses a new instance id (P11) and lands back on the grid.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1. A one-off timer start that is due exactly at deploy time is dropped silently**
  (`DefinitionStore.cs:171`, `occurrence.DueAt <= now`).
  - **What happens.** `timeDuration PT0S`, or a `timeDate` equal to the deploy instant, is never scheduled.
  - **Judgement.** Make it fire rather than refuse the deploy.
    - R47 and K35 drop *missed* firings. A firing that is due now has not been missed: the next poll would run it.
    - `PT0S` is legal BPMN, and "start once on deploy" is a plausible intent. Rejecting it as `InvalidTimer` would
      be a surprise, and the expression is computable.
    - The cost of firing is nil: the executor picks the job up within one `PollInterval`.
  - **Fix.** Change the comparison to `occurrence.DueAt < now`, and turn the `DueAt == now` case of
    `Past_date_timer_start_is_not_scheduled` into a "scheduled and fires once" test.
  - **If the controller keeps `<=`:** record it as a K35 clarification, so that it is a decision, not an accident.
- **M2. A test uses `now()` in SQL** (`TimerStartTests.cs`, `Deploy_waits_for_a_firing_and_removes_the_job_it_inserted`,
  diff 1281: `VALUES (…, now(), 0)`).
  - It is harmless here: that job's due time is never read.
  - The Global Constraints keep the server clock out of SQL. A parameter (`@at = T0`) keeps the test suite
    consistent with that rule.

## Assessment

**Task quality:** Approved

**Reasoning:** The exactly-once delete, the shared/exclusive advisory-lock pair and the grid-based rescheduling are
correct, and both race orders are pinned with deterministic tests. Failures go through Task 7's bounded backoff,
with a new instance id on every attempt. What remains is a boundary choice for one-off timers that are due now, and
a test-only `now()`.

Counts: Critical 0 / Important 0 / Minor 2.
