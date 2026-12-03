# Task 8 review (9242ded..4c1c3b1)

Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/Execution/` for tests. I read the source hunks in full and the test hunks by test name and assertion. I ran no tests; the report shows RED (compile error, then two behavioural rounds), then GREEN (716/716, `-warnaserror` clean).

### Spec Compliance

- ✅ Spec compliant. Every rule in the brief, the Task 8 notes and R39 holds:
  - **Service task**: entering it emits `JobScheduled(Service, DueAt = Now, HandlerType, Retries)` and makes the token wait (`Behaviors/ServiceTaskBehavior.cs:11-17`).
  - **`CompleteJob`**: merges variables, then calls `Leave` (`Handlers/CompleteJobHandler.cs:8-13`).
  - **Unknown or stale job**: no effects and the same state (`Handlers/JobCommandHandler.cs:12-17`).
  - **`FailJob`**: an `IncidentRecord` plus `IncidentRaised(JobFailed, JobId)`, with the token waiting for the incident (`Handlers/FailJobHandler.cs:9-15`).
  - **`RetryIncident`**: removes the incident, emits `IncidentResolved`, then follows `ResumeAt`; an unknown incident gives `IncidentNotFound` (`Handlers/RetryIncidentHandler.cs:10-32`).
  - **R39**: `CompleteJob` and `FailJob` on an ended instance return `(inputState, [])` through `IgnoredOnceEnded`. `RetryIncident` and every user-facing command still throw `InstanceNotActive` (`ProcessExecutor.cs`, `Execute`, status branch).
  - **The Task 7 leftovers**: `CancelToken` now covers jobs and incidents, a `LoopLimitExceeded` token gets no `ElementCancelled`, the cancel test is extended, and the fixed GUID is in place. All five brief tests are present.
- ⚠️ Cannot verify from diff (Task 10): an `Enter`-phase retry runs the activity's behavior again. Once Task 10 schedules boundary timers on activity entry, a retried service task, or a user task after `AssignmentError`, still holds its `Boundaries` and **must not schedule them a second time**. The implementer flagged this; the Task 10 brief should name it.

**Risk checks**

1. **At-least-once delivery.**
   - `JobCommandHandler.Resolve` looks on the **input** state for the token with `Wait = Job` and that job id. It returns `null` when there is none, so `Run` returns `(state, [])` without cloning.
   - An ended instance short-circuits in `Execute` before `Run`.
   - Tests: a duplicate completion while still active and after the instance ends (same instance, same bytes, duplicate variables not merged); an unknown job for both commands; a task id used as a job id; job commands after completion or cancellation; a failed job completed or failed again.
   - R15: no path emits `JobScheduled` or `JobCancelled` for the consumed job. `FailJob` deliberately cancels nothing, and `CancelToken` emits no `JobCancelled` for a `JobFailed` token. The harness check now runs on every job-command test. Clean.
2. **Retry phase.**
   - `Apply` resolves the incident first, then:
     - `Leave` → `ctx.Leave(token)` only.
     - `Enter` → `EnterAgain`, which queues the token so the run records `ElementActivated` and runs the behavior.
   - Tests:
     - `JobFailed` retry: history `[ElementActivated svc]`, exactly one new `JobScheduled` with a new id, `IncidentResolved` first.
     - Leave-phase retry after a service task: no `JobScheduled` and no `ElementActivated`. After a user task: no `UserTaskCreated`.
     - A Leave retry before the cause is fixed raises a new incident.
     - An assignment retry re-evaluates.
     - A loop-limit retry enters the node and completes.
     - Retrying a resolved incident gives `IncidentNotFound`, same reference and bytes. Retry on an ended instance gives `InstanceNotActive`.
   - Clean.
3. **Cancellation.**
   - `CancelToken` emits `UserTaskCancelled` for a task wait and `JobCancelled` for a job wait.
   - For an incident wait, `ResolveIncident` removes the record and emits `IncidentResolved`. `ElementCancelled` is then skipped only for `LoopLimitExceeded` (`RunContext.cs`, `CancelToken`).
   - Tests cover cancelling a waiting job, a failed job (no `JobCancelled`, incident resolved), and loop-limit tokens (two `IncidentResolved`, no `ElementCancelled`). The extended `Cancel_removes_a_token_that_has_an_incident` asserts `IncidentResolved` and empty `State.Incidents`. Clean.
4. **Idempotency inputs.** `JobScheduled` carries `JobId` (a fresh `ctx.NewId()`, so from `IIdGenerator` only), `Kind`, `ElementId`, `DueAt = ctx.Now`, `HandlerType` and `Retries`. The ids differ from the token id. `Schedules_job_and_waits` asserts every field, and `Custom_retries_from_attribute` checks `Retries`. Clean.
5. **Task 7 leftover.** `UserTaskTests` uses a fixed `UnknownTaskId`, and `grep -rn NewGuid tests/` finds nothing. Clean.

### Strengths

- `JobCommandHandler<T>` holds the at-least-once rule in one place: a sealed `Resolve` plus `IgnoredOnceEnded`. Task 10's `FireTimer` handler can derive from it unchanged.
- `ResolveIncident` is the single removal path for retry and cancel, which keeps "an incident exists exactly while a token waits for it" true by construction.
- `EnterAgain` re-enters through the queue rather than calling the behavior directly, so the loop guard, history and FIFO order all apply to retries.
- The tests check exact effect lists and history, not just presence (`Failed_job_leaves_the_token_waiting_for_the_incident` asserts the single effect). Each R37 phase has a test that would catch a second task or job.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **`EnterAgain` trusts its caller** (`RunContext.cs`, `EnterAgain`).
   - It queues any token. A token that still waits for something, or one already in the queue, would enter its node again: a duplicate task or job, or a doubled join arrival in Task 9.
   - Today the only caller passes a token that `ResolveIncident` has just set to `Wait = None`.
   - Tasks 9–11 add more callers, so a guard would turn a misuse into a clear failure instead of a silent second entry: throw `InvalidOperationException` unless `token.Wait == WaitKind.None`.

### Assessment

**Task quality:** Approved

**Reasoning:** Service jobs, failure incidents, phase-aware retry and job and incident cancellation are built on the R36, R37 and R16 hooks with no bypass. Duplicate and stale job commands never clone and never touch the consumed job, and R39 is implemented exactly as ruled.
