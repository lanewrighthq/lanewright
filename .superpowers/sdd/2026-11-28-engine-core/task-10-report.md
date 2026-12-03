# Task 10 report: intermediate and boundary timers (+ R41 join history)

Commits:
- `25072d7 fix(core): pair join history per token` (R41)
- `1ecccf5 feat(core): intermediate and boundary timers`

## R41: join history pairs per token (`25072d7`)
`ParallelGatewayBehavior` no longer creates a merged token. When a join fires:
- The arriving token stands for its own flow. Its arrival is taken back, its wait is cleared, and it continues
  through `LeaveAlongAll`, whose `LeaveVia` writes `ElementCompleted(join)`.
- For each other incoming flow, the earliest waiting token has its arrival taken back. It gets
  `ElementCompleted(join)` and is removed with `RemoveToken`. These removals never complete a scope, and the
  arriving token stays in the scope throughout.
- `RunContext.PutToken` had no caller left and was removed (`AddToken` is inline again).

Test changes in `GatewayTests`:
- New helper `AssertJoinHistoryPairs`: over the whole run, the join's activations equal its completions plus the
  tokens still waiting there. It is used in the fork/join, the one-token-per-flow, the last-tokens-in-scope and
  the continue-out tests.
- The fork/join history now has two `ElementCompleted(join)`.
- `The_merged_token_is_a_new_token` became `The_token_whose_arrival_fires_the_join_continues_out`: the surviving
  token is b's token.

RED: `--filter GatewayTests` → `Failed: 4, Passed: 18` (the history, pairing and continuing-token assertions).
GREEN: `dotnet build --no-incremental -warnaserror` → 0 warnings, 0 errors; `dotnet test` → 742/742.

Process note: one run made right before this commit printed `Passed: 527, Total: 527`. Test discovery was
incomplete because a build ran in the same command. I committed on that output by mistake. I re-ran right after
the commit and got 742/742. The committed content had already passed 742/742; the only change since that run was
a doc-comment line wrap.

## Timers (`1ecccf5`)
- `Behaviors/IntermediateTimerBehavior.cs`: resolves the timer (`ResolveFirst`). If that fails, it raises
  `TimerError` (`Enter`) and schedules no job. Otherwise the token waits (`Timer`, job id) and it emits
  `JobScheduled(Timer, DueAt, HandlerType = null, Retries = 0)`.
- `Behaviors/BoundaryTimerSupport.cs`:
  - `Resolve(ctx, token)`: returns no occurrences when the activity has no boundaries, or when the token already
    holds `Boundaries` (R40, idempotent on Enter retry). Otherwise it resolves every boundary timer in document
    order. The first failure raises `TimerError` on the activity token (`Enter`, message names the boundary) and
    returns `null` (R42).
  - `Schedule(ctx, token, occurrences)`: emits one timer job per occurrence and adds a `BoundaryTimerRef` with
    `DueAt` and `Interval`.
  - `ResolveTimer`: shared with the intermediate event.
  - `Fire(ctx, activity, jobId)`: first removes the fired ref, so the consumed job never gets `JobCancelled`
    (R15).
    - Interrupting: `CancelToken(activity)` cancels its task or job (or resolves its incident), records
      `ElementCancelled`, and cancels the other boundary jobs.
    - Non-interrupting: if the ref has an `Interval` and `RemainingRepetitions` is `null` or > 0, it schedules
      the next occurrence at `Interval.AddTo(previous DueAt)` with remaining − 1, in the same list position. If
      the calendar overflows, the cycle ends.
    - Either way, a new token is added on the boundary event (enqueued, so it gets its own activation and
      completion history).
- `Behaviors/BoundaryTimerBehavior.cs`: a token on a boundary event leaves at once (generic `Leave`).
- `UserTaskBehavior`: resolves boundaries first (R42), then the assignment, then creates the task, then schedules
  the boundary jobs. An assignment error therefore schedules no boundary timers.
- `ServiceTaskBehavior`: resolves boundaries, schedules its job, then schedules the boundary jobs.
- `Handlers/FireTimerHandler.cs`: `Resolve` on the input state finds the token waiting for this timer job, or the
  token holding a boundary ref with it. If neither exists the command is stale and returns
  `(inputState, [])`. `IgnoredOnceEnded = true` (R39). A token's own `Job` wait is never treated as a timer.
  `Apply`: an intermediate timer calls `Leave`; a boundary timer calls `BoundaryTimerSupport.Fire`.
- `RunContext.CancelToken` (R16): a `Timer` wait emits `JobCancelled`, and every `BoundaryTimerRef` emits
  `JobCancelled` before the list is cleared. Leaving an activity normally still cancels boundaries only in
  `LeaveVia` (R38).
- `IncidentCodes.TimerError` (resumes at `Enter`).
- **Deviation:** `BoundaryTimerRef` gains two non-positional init properties, `DueAt` and `IsoDuration? Interval`.
  The brief's positional signature is unchanged. The notes require "next due = `Interval.AddTo(previous DueAt)`",
  which state without these cannot provide: neither the command nor the ref carries the due time. Storing the
  interval also avoids re-evaluating an expression-based cycle on every firing. The R11 sample now sets both, and
  the round trip covers them.

## TDD evidence
- RED 1 (tests only): `dotnet build BpmnEngine.slnx` →
  - `CS0117: 'BoundaryTimerRef' does not contain a definition for 'DueAt'` / `'Interval'`
  - `CS0117: 'IncidentCodes' does not contain a definition for 'TimerError'`

  I added only the two properties and the constant.
- RED 2: `dotnet test BpmnEngine.slnx` → `Failed!  - Failed: 24, Passed: 743, Total: 767`:
  - 7 × `'timer' cannot run: IntermediateTimerCatchEvent nodes do not run yet`
  - 1 × `FireTimer commands do not run yet`
  - 8 × `Assert.Single` failures on boundary timer jobs that were never scheduled
  - 1 × `Sequence contains no matching element`
  - 7 × `Assert.Equal` / `Assert.Contains` failures (missing boundary scheduling and cancellation)

  All expected.
- GREEN:
  ```
  dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution" -> Passed! Failed: 0, Passed: 143
  dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 767, Total: 767
  ```

## Tests (`TimerTests.cs`)
All six brief tests. Added:
- Intermediate timers:
  - job fields and token wait
  - firing history, with no job effects for the fired job
  - `TimerError` on the intermediate event, and retry after the fix
- Boundary scheduling:
  - entry schedules boundary jobs after the task is created, and the ref holds `DueAt`
  - a boundary `TimerError` on the activity (no task or job, no refs), then retry after the fix
  - an assignment error schedules no boundary timers
  - an Enter retry of a failed service task schedules no second boundary job (R40)
- Firing and staleness:
  - stale and unknown timers return the same state on an active instance
  - a service job id is not a timer
  - a timer on an ended instance is a no-op
  - interrupting boundary on a service task (`JobCancelled`) and on a failed one (`IncidentResolved`)
  - an interrupting timer cancels the other boundary timers
  - timers due at the same moment fire in scheduling order (harness tie-break)
- Cycles:
  - a late firing reschedules from the due time (ref `RemainingRepetitions` 1, `Interval` 1 h); the activity is
    untouched; history pairs on b
  - an endless cycle keeps firing
  - a non-interrupting one-off fires once
  - completing the activity cancels the next cycle job
- Cancel cancels intermediate and boundary timer jobs.

## Files changed
- `25072d7`: `Behaviors/ParallelGatewayBehavior.cs`, `Execution/RunContext.cs`, `tests/.../Execution/GatewayTests.cs`.
- `1ecccf5`:
  - Created: `Behaviors/{IntermediateTimerBehavior,BoundaryTimerSupport,BoundaryTimerBehavior}.cs`,
    `Handlers/FireTimerHandler.cs`, `tests/.../Execution/TimerTests.cs`.
  - Modified: `Behaviors/{IFlowNodeBehavior,UserTaskBehavior,ServiceTaskBehavior}.cs`,
    `Execution/{InstanceState,ProcessExecutor,RunContext}.cs`, `tests/.../Execution/StateSerializerTests.cs`.

## Self-review findings
- Only `ExpressionEvaluationException` becomes `TimerError`. A calendar overflow in a cycle's next due time ends
  the cycle rather than crashing every retry of the job.
- `Resolve` does not allocate when an activity has no boundaries (it returns the empty array literal). There is
  one array per entry of an activity with boundaries.
- The R15 harness check passes for every `FireTimer` test: the fired job is never re-cancelled or rescheduled
  under its own id.

## Concerns
- **R40 idempotency is "the token holds any boundary ref".** If a non-interrupting one-off timer has fired, its ref
  is gone. An Enter retry of the activity after that (for example after `FailJob`) would schedule all its
  boundaries again. Telling these apart needs extra state; I left it as is.
- `BoundaryTimerRef`'s added `DueAt` / `Interval` (see Deviation).
- Boundary timers on a sub-process: scheduling and firing are written for any activity token, but `CancelToken`
  for `Wait = SubProcess` (recursive scope cancel) is Task 11.

## Analyzer rules turned off (R4)
None.

---

## Follow-up: boundary timers once per activity instance (R43)

Commit: `fix(core): schedule boundary timers once per activity instance` (see `git log`; follows `1ecccf5`)

- `Token.BoundariesScheduled` (new `bool`, cloned by `Token.Clone`, serialized as `boundariesScheduled`).
- `BoundaryTimerSupport.Resolve` skips when the flag is set, which replaces the "token holds any boundary ref"
  heuristic. `Schedule` sets the flag when it schedules at least one boundary. An activity without boundaries
  leaves it `false`.
- `RunContext.LeaveVia` clears the flag together with `Boundaries`. An interrupting firing puts a new token on the
  boundary event, and a new token starts with the flag off. A cancelled token is removed, so its flag does not
  matter.
- Tests:
  - `A_fired_one_off_boundary_is_not_scheduled_again_when_the_activity_is_retried`: the controller's scenario. A
    service task has a non-interrupting PT1H boundary. Advance 1 h, then `FailJob`, then `RetryIncident`: there is
    one new service job and no timer job, and another hour adds no effects.
  - `The_scheduled_mark_belongs_to_one_activity_instance`: t → t2 with their own boundaries; t2 schedules its
    timer after t is left.
  - `Leaving_a_node_clears_the_scheduled_mark`.
  - The boundary `TimerError` test asserts the flag stays `false`.
  - The R11 sample sets the flag; the round trip asserts it, including `false` on the second token.
- RED (`BoundariesScheduled` added as a bare property, nothing using it): `dotnet test BpmnEngine.slnx` →
  `Failed: 3, Passed: 767, Total: 770`:
  - the retry scenario: `Assert.DoesNotContain() Failure: Filter matched` (a second boundary job was scheduled)
  - `DeepClone_copies_everything`: `Assert.True() Failure` (the flag was not cloned)
  - the mark test: `Assert.True() Failure` (the flag was never set)

  All expected.
- GREEN:
  ```
  dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution" -> Passed! Failed: 0, Passed: 146
  dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 770, Total: 770
  ```
- This closes the R40 idempotency concern. `DueAt` / `Interval` are ruled fine (R44); the sub-process cancel stays
  in Task 11.
