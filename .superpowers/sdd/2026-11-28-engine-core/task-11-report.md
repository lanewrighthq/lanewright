# Task 11 report: embedded sub-process and terminate end (+ Task 10 leftovers)

Commits:
- `76e4101 test(core): exact join histories; document cycle overflow stop` (Task 10 review leftovers)
- `6cbf8c4 feat(core): embedded sub-process and terminate end`

## Task 10 leftovers (`76e4101`)
- `Join_waits_for_one_token_per_incoming_flow` now asserts the exact history of the firing command: `Completed b,
  Activated join, Completed join, Completed join, Activated after`. It also asserts the join's whole-run history:
  three activations, two completions, and one token still waiting.
- `A_join_whose_tokens_are_the_last_in_the_scope_does_not_complete_it_early` asserts the exact ordered history of
  the start command.
- The `AssertJoinHistoryPairs` helper remains in the other two join tests.
- `BoundaryTimerSupport.Next` has a comment explaining why a cycle whose next due date overflows the calendar
  stops on purpose without an incident: nothing the activity token waits for has failed.
- These were test-only and comment-only changes: `dotnet build -warnaserror` gave 0 warnings and 0 errors, and
  `dotnet test` gave 770/770.

## What was built (`6cbf8c4`)
- `Behaviors/SubProcessBehavior.cs`: on entry it calls `BoundaryTimerSupport.Resolve` first (R42). A
  `TimerError` puts an incident on the sub-process token and opens no scope. Otherwise it calls
  `ctx.OpenScope(token)`, adds a token on the sub-process's `StartEventId` in the child scope, and calls
  `BoundaryTimerSupport.Schedule`. That call sets `BoundariesScheduled` (R43). Registered in `FlowNodeBehaviors`.
- `EndEventBehavior`: a terminate end calls `ctx.Terminate(token)`. This replaces the interim
  `NotSupportedException`.
- `RunContext`:
  - `OpenScope(token)`: adds `ScopeInstance(ElementId = sub-process, ParentTokenId = token.Id)`. The token
    waits with `Wait = SubProcess` and `WaitRefId = scope id`; the `WaitRefId` doc was updated.
  - `CompleteScopeIfEmpty`: when the scope has no tokens left, it removes the scope. For a child scope, it finds
    the parent token (`InvalidOperationException` if none waits for this scope) and calls `Leave(parent)`. That
    goes through `LeaveVia` (R38), which cancels the sub-process's boundary jobs. A failed leave raises an
    incident that resumes at `Leave`. For the root scope, it ends the instance. A private overload carries the
    root end status. This replaces the interim `NotSupportedException`.
  - `Terminate(token)`: records `ElementCompleted(end)`, then `RemoveToken`, then `CancelTokensIn(scope)`, then
    completes the scope with root status `Terminated`. Inside a sub-process, the scope therefore completes
    normally and the sub-process moves on. At the root, the instance gets `Status = Terminated` and
    `InstanceEnded(Terminated)`.
  - `CancelTokensIn(scopeId)`: cancels every token directly in a scope, working from a snapshot and skipping
    tokens already removed in this run.
  - `CancelToken` (R16) for `Wait = SubProcess`: cancels the child scope's tokens recursively through
    `CancelToken` itself (tasks, jobs, boundary jobs, incidents, joins, nested sub-processes), then removes the
    scope. After that come the sub-process token's own boundary jobs and `ElementCancelled(sp)`.
  - `CancelAllAndEnd` skips tokens already removed by a recursive cancel, so nothing is cancelled twice. The
    harness would fail on a duplicate `UserTaskCancelled`.

## TDD evidence
- RED: `dotnet test BpmnEngine.slnx` → `Failed!  - Failed: 15, Passed: 770, Total: 785`:
  - 13 × `'sp' cannot run: SubProcess nodes do not run yet`
  - 1 × `'outer' cannot run: SubProcess nodes do not run yet`
  - 1 × `'term' cannot run: terminate end events do not run yet`

  These were expected. (The four brief tests and the other new tests compiled against existing types, so there
  was no compile RED.)
- GREEN:
  ```
  dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution" -> Passed! Failed: 0, Passed: 161
  dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~RunContextTests"           -> Passed! Failed: 0, Passed: 15
  dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
  dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
  dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 786, Total: 786
  ```
  786 = 770 + 15 sub-process tests + 1 RunContext test, so the count matches.
- The RunContext guard test (`Completing_a_child_scope_nobody_waits_for_is_a_programming_error`) was added after
  the implementation and passed the first time. It covers the guard written with it.

## Tests (`SubProcessTests.cs`, 15)
- The four brief tests: `Subprocess_runs_and_returns`, `Boundary_on_subprocess_cancels_inner_scope`,
  `Terminate_in_subprocess_ends_only_subprocess`, `Terminate_at_root_terminates_instance`. The root fork lists
  `t1` first (R13).
- Added:
  - child scope fields and entry history
  - completion waits for the last token of the scope
  - nested sub-processes
  - a failed leave out of the sub-process gives a `Leave` incident, and a retry after the fix moves on
  - an interrupting boundary cancels everything inside: a service job, that job's own boundary timer, and a
    nested sub-process with its task
  - completing the sub-process cancels its boundary job
  - a non-interrupting boundary leaves it running
  - a boundary `TimerError` opens no scope; a retry after the fix opens it and sets `BoundariesScheduled`
  - terminate at the root cancels a running sub-process and a waiting join token (`JoinArrivals` ends empty)
  - cancel cancels a running sub-process exactly once
  - a failed job inside a sub-process can be retried and continues
- `RunContextTests`: completing a child scope whose parent token is missing throws `InvalidOperationException`.

## Files changed
- `76e4101`: `Behaviors/BoundaryTimerSupport.cs` (comment), `tests/.../Execution/GatewayTests.cs`.
- `6cbf8c4`:
  - Created: `Behaviors/SubProcessBehavior.cs`, `tests/.../Execution/SubProcessTests.cs`.
  - Modified: `Behaviors/{EndEventBehavior,IFlowNodeBehavior}.cs`, `Execution/{InstanceState (doc),RunContext}.cs`,
    `tests/.../Execution/RunContextTests.cs`.

## Self-review findings
- There is one cancellation path (R16). Instance cancel, interrupting boundaries and terminate all use
  `CancelToken`, directly or through `CancelTokensIn`. No interim `NotSupportedException` is left in the core.
  Unregistered node types and commands still have theirs: every parsed node type and every command now has a
  handler, so those can only be reached by a future model type.
- Tokens a terminate cancels while they are still queued (`Wait = None`) record no `ElementCancelled` and never
  enter their node (they are skipped through `_removed`).
- Scope lookups scan the scope list. An instance holds few scopes.

## Concerns
- **`Subprocess_runs_and_returns` deviates from the plan.** The plan says `Start → [inner]`. The test asserts
  `["inner", "sp"]`, because the sub-process token is a real token that waits (`Wait = SubProcess`), and
  `ActiveElementIds` lists every token. I kept the harness definition unchanged; if the controller wants waiting
  sub-process tokens hidden there, that is a harness change.
- A terminate end records its own `ElementCompleted` before the others' `ElementCancelled`. The brief does not fix
  this order.

## Analyzer rules turned off (R4)
None.
