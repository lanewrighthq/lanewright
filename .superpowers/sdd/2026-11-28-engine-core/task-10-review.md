# Task 10 review (8526d3b..23784f2)

The range has three commits: `25072d7` (the R41 join fix), `1ecccf5` (timers) and `23784f2` (R43). Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/Execution/` for tests.

I read the source hunks in full. For the tests I read the names and assertions, and these bodies in full:
- the interrupting boundary on a task
- the three-firing cycle and the late-firing cycle
- interrupting cancelling the other boundary timers
- the same-time tie-break
- cancel
- the join tests

I made one focused check outside the diff: `TimerSpec.ResolveFirst` and `ParseRepetitions` (`src/Engine.Core/Timers/TimerSpec.cs:68-93`, `:152-161`), to confirm the cycle arithmetic. I ran no tests. The report shows RED then GREEN for each commit, ending at 770/770 with `-warnaserror` clean.

### Spec Compliance

- ✅ Spec compliant. Every rule in the brief, the Task 10 notes, R41–R44, R15, R16, R36, R38 and R39 holds:
  - **Intermediate timer:** the token waits (`Timer`), `JobScheduled(Timer, DueAt)` is emitted, and `FireTimer` calls `Leave` (`Behaviors/IntermediateTimerBehavior.cs`, `Handlers/FireTimerHandler.cs`).
  - **Boundary timers:** scheduled when the activity is entered, recorded in `Token.Boundaries`, and cancelled when it leaves normally (through `LeaveVia`).
  - **Interrupting fire:** `CancelToken` on the activity, then a new token on the boundary, which leaves.
  - **Non-interrupting fire:** a new token on the boundary, and a cycle is rescheduled from the previous `DueAt` (`Behaviors/BoundaryTimerSupport.cs`, `Fire` and `Next`).
  - **Stale timer:** no-op (`FireTimerHandler.Resolve`, `IgnoredOnceEnded`).
  - **`TimerError`:** raised on the activity and resumes at `Enter`.
  - **R44:** `BoundaryTimerRef` gains `DueAt` and `Interval` as init properties, keeping the positional signature. The R11 round trip covers them.
  - **R43:** `BoundariesScheduled` is set by `Schedule`, makes `Resolve` skip, and is cleared by `LeaveVia`.
  - All six brief tests are present.
- ⚠️ Cannot verify from diff (Task 11): when an interrupting boundary on a **sub-process** fires, `CancelToken` is called on a token with `Wait = SubProcess`. That case falls through the switch today, so the child scope is not cancelled. This is out of scope here; Task 11 must add it to `CancelToken`.

**Risk checks**

1. **Interrupting boundaries.** `Fire` works in this order:
   - It removes the fired ref first, so no `JobCancelled` is ever emitted for the consumed job (R15).
   - It calls `CancelToken(activity)`. That emits `UserTaskCancelled` or `JobCancelled` for the activity, or calls `ResolveIncident` if it has one, then `JobCancelled` for every remaining ref, then `ElementCancelled`, then removes the token with no scope-completion check.
   - Only after that does `AddToken(boundary)` put the new token on the boundary event, in the same scope. The scope therefore never looks empty in between.
   - The new token's `BoundaryTimerBehavior` calls `Leave`, which gives `ElementActivated(b)` and `ElementCompleted(b)`.
   - `Interrupting_boundary_cancels_task` asserts this exact history: `ElementCancelled t`, `ElementActivated b`, `ElementCompleted b`, `ElementActivated escalate`.
   - The service-job, failed-job (`IncidentResolved`, no `JobCancelled`) and other-timers-cancelled cases each have a test.
   - **Staleness:** `FireTimerHandler.Resolve` searches the input state for a `Timer` wait or a held ref with that job id. If there is none it returns `null`, which means no clone. `IgnoredOnceEnded` handles the ended instance (R39). Tests: stale after completion (`Changed == false`), stale and unknown on an active instance (same reference), a service job id is not a timer, a timer on an ended instance.
   - Clean.
2. **Non-interrupting cycles.**
   - `ResolveFirst` gives a cycle `Interval = duration` and `RemainingRepetitions = Repetitions - 1`. Only a cycle gets an interval, and `ParseRepetitions` rejects `R0`, so remaining is never negative.
   - `Next` reschedules only when `Interval` is set and remaining is not 0, at `interval.AddTo(fired.DueAt)`, with remaining − 1. That equals the brief's "Cycle and remaining null or > 0".
   - For `R3`: 2 → 1 → 0 → stop, which is three firings. `Non_interrupting_cycle_fires_three_times` asserts three reminder jobs, the boundary due times +1 h, +2 h and +3 h, no fourth timer, and the task still open.
   - The new ref takes the fired one's list position and gets a new job id. The fired id is never re-emitted, and the harness R15 check passes on every `FireTimer`.
   - The late-firing test asserts the next due time counts from the due time, not the firing time, and checks the updated ref exactly, including `Interval`. One-off and endless cases have tests too.
   - Clean.
3. **Entry order and idempotency (R42 and R43).**
   - `UserTaskBehavior` and `ServiceTaskBehavior` call `BoundaryTimerSupport.Resolve` first. It resolves every occurrence in document order and returns `null` after raising `TimerError(Enter)` on the activity token. Only then is the assignment evaluated and the task or job created, and `Schedule` runs last.
   - Tests:
     - a boundary `TimerError` creates no task, job or refs, and leaves the flag `false`;
     - an assignment error schedules no boundary timers;
     - after a fix, a retry schedules everything.
   - R43: `Resolve` returns `[]` while `BoundariesScheduled` is set, so `Schedule` is a no-op.
   - `A_fired_one_off_boundary_is_not_scheduled_again_when_the_activity_is_retried` covers the controller's scenario: a non-interrupting PT1H fires, then `FailJob`, then `RetryIncident`. It gets exactly one new service job, no timer job, and no effects on the next hour.
   - `The_scheduled_mark_belongs_to_one_activity_instance` and `Leaving_a_node_clears_the_scheduled_mark` pin the reset.
   - Clean.
4. **Cleanup.**
   - On a normal leave, `LeaveVia` is still the only place that cancels refs, and it clears the list, so a later `CancelToken` finds nothing to cancel a second time. No other path cancels them on leave.
   - `CancelToken` now handles `Job or Timer` waits (`JobCancelled`) and then cancels and clears every ref.
   - `Cancel_cancels_timer_jobs` asserts `JobCancelled` for an intermediate timer and for a boundary timer, empty `OpenJobs`, and `ElementCancelled(timer)`.
   - `Completing_task_cancels_boundary_job` and `Completing_the_activity_ends_its_cycle` cover the leave path.
   - Clean.
5. **The R41 join.**
   - The arriving token's flow is skipped in the take-back loop. For every other flow, the earliest waiting token gets `TakeBackArrival`, `ElementCompleted(join)` and `RemoveToken`.
   - The arriving token then takes back its own arrival, has its wait cleared, and leaves through `LeaveAlongAll`, whose `LeaveVia` writes its `ElementCompleted(join)`.
   - The arriving token is the only one on its flow. A firing needs every flow ≥ 1, and before this arrival some flow was at 0, which must be the arriving one. So the take-back is exact.
   - `PutToken` is gone. The scope is never empty, because the arriving token stays in it throughout.
   - `Parallel_fork_and_join` now asserts two `ElementCompleted(join)` in order. `AssertJoinHistoryPairs` checks that activations equal completions plus waiting tokens in four join tests, including the surplus-token test and the last-tokens-in-scope test.
   - `The_token_whose_arrival_fires_the_join_continues_out` asserts that the surviving token is b's.
   - Clean.

### Strengths

- `BoundaryTimerSupport` separates resolve, schedule and fire, which makes R42's ordering a matter of where the two calls sit in each behavior. The intermediate event reuses `ResolveTimer`, so there is one `TimerError` path.
- Taking the fired ref off before calling `CancelToken` is the one ordering that makes R15 hold for interrupting timers without a special case. The code comments on it.
- Storing `DueAt` and `Interval` on the ref (R44) makes cycle rescheduling independent of the command and avoids re-evaluating expression-based cycles on every firing.
- R43 replaced a heuristic ("holds any ref") with explicit state, and the controller's exact failure scenario is pinned by a test.
- The R41 change removed code (`PutToken`) rather than adding it, and made the join's history pair up per token.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **`AssertJoinHistoryPairs` checks counts, not tokens** (`GatewayTests.cs`, helper). It compares the join's total activations with its total completions plus the waiting tokens. A bug that wrote two completions for one token and none for another would still pass. The tests that also assert the exact ordered history, such as `Parallel_fork_and_join`, cover the main path, so the gap is only in the surplus-token and scope tests. Fix: pair them per token. `HistoryRecorded` carries no token id, so this would mean asserting the exact ordered history in those two tests as well.
2. **A cycle whose next due date would overflow the calendar ends silently** (`BoundaryTimerSupport.cs`, `Next`, `catch (ArgumentOutOfRangeException)`). `ResolveFirst` turns the same overflow into `ExpressionEvaluationException`, and so into a visible `TimerError` (`TimerSpec.cs:85-88`). The rescheduling path drops the cycle with no history entry and no incident. The case is practically unreachable (year 9999), but the two paths disagree on whether it is an error. Fix: write a comment that names this as deliberate, or record a history entry so the stop is visible.

### Assessment

**Task quality:** Approved

**Reasoning:** Intermediate timers and interrupting and non-interrupting boundary timers match the brief and R41–R44. Every ordering that matters is correct and tested: the consumed ref comes off before the cancel, all timers are resolved before anything is created, and nothing is scheduled twice on a retry. Stale timers are no-ops before any clone, and the R41 join now pairs its history per token.
