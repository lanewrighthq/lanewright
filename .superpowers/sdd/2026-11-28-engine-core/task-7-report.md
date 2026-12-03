# Task 7 report: user tasks, variables, cancellation

Commit: `9242ded feat(core): user tasks, variables and cancellation`

## What was built
- `Behaviors/UserTaskBehavior.cs`: evaluates `Assignee` (`EvaluateString`) and `CandidateGroups`
  (`EvaluateStringList`, `[]` if absent). `ExpressionEvaluationException` only → incident `AssignmentError`
  (`ResumeAt = Enter`, so a retry re-evaluates; the message names the attribute and element), no task. Otherwise
  `TaskId = NewId()`, token waits (`UserTask`, task id), `UserTaskCreated` (token id, element, assignee, groups,
  form key, `Now`). Registered in `FlowNodeBehaviors`.
- `IncidentCodes.AssignmentError` (documented with its resume phase).
- `Execution/Handlers/` (new folder, namespace `Engine.Core.Execution.Handlers`): one class per command, registered
  in `ProcessExecutor.Handlers` (R36 pattern):
  - `CommandHandler<TCommand>`: typed base over `ICommandHandler`, so handlers don't cast.
  - `CompleteUserTaskHandler`: `Resolve` finds the token with `Wait = UserTask` and `WaitRefId = TaskId` on the
    input state, else `TaskNotFound` (before any clone; there is no stale case for tasks). A finished instance is
    rejected earlier by `Execute` (`InstanceNotActive`). `Apply`: `MergeVariables(vars, elementId)` (R38) →
    `UserTaskCompleted` → `Leave` (R38; a `Leave` incident resumes at `Leave`).
  - `SetVariablesHandler`: instance-wide, `MergeVariables(vars, null)`; no token moves.
  - `CancelInstanceHandler`: `CancelAllAndEnd(Cancelled, { "reason": Reason })`.
- `RunContext`:
  - `CancelToken(token)` (R16, user-task case): `UserTaskCancelled`, `ElementCancelled` history (skipped for a
    token with `Wait = None`, i.e. queued and never activated), `RemoveToken` (no scope completion). Tasks 8/10/11
    extend it.
  - `CancelAllAndEnd(status, data?)`: cancels every token (list order), clears `Scopes` and `JoinArrivals`,
    `EndInstance`. Meant for `CancelInstance` now and root terminate in Task 11. `EndInstance` takes optional
    history `data`.
  - `WaitFor(token, kind, refId)` (static): behaviors and `RaiseIncident` set a token's wait only through it,
    keeping the class's "behaviors change the state only through this class" rule.
  - `CompleteScopeIfEmpty` with an unknown scope id → `InvalidOperationException` naming the id (checked before the
    token scan). (Task 6 re-review Minor.)

## TDD evidence
RED 1 (tests only): `dotnet build BpmnEngine.slnx` → `error CS0117: 'IncidentCodes' does not contain a definition
for 'AssignmentError'`. Added just that constant.

RED 2: `dotnet test BpmnEngine.slnx` → `Failed!  - Failed: 27, Passed: 665, Total: 692`:
26 × `NotSupportedException : 't'/'t1' cannot run: UserTask nodes do not run yet.`, 1 × `Assert.Throws() Failure:
Exception type was not an exact match` (the unknown-scope test got `ArgumentOutOfRangeException`). Expected.

RED 3 (only `UserTaskBehavior` added, so that the handler tests fail for their own reason):
`dotnet test BpmnEngine.slnx` → `Failed: 20, Passed: 672`: 10 × `CompleteUserTask commands do not run yet`,
4 × `CancelInstance commands do not run yet`, 3 × `SetVariables commands do not run yet`, 3 × `Assert.Throws`
type mismatch (the same missing handlers/guard seen through `Assert.Throws`). Expected.

GREEN:
```
dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution"  -> Passed! Failed: 0, Passed: 68
dotnet build BpmnEngine.slnx --no-incremental -warnaserror                          -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                                                          -> Passed! Failed: 0, Passed: 692, Total: 692
```
(`WaitFor` was introduced after the focused GREEN run; the final full build and test above ran after it.)

## Tests
`UserTaskTests.cs`: all eight brief tests (`Assert.Equal` on string lists written with an explicit
`IEnumerable<string>` type argument, R4 syntax only), plus: wait state / effect fields / history on entry; task
without assignment; array candidate groups; completion effect order; no variables → no `VariablesChanged`; t1→t2
and parallel tasks; conditions see completion variables; a `Leave` incident after completion (task stays
completed, `ResumeAt = Leave`, second completion → `TaskNotFound`); token id is not a task id; assignment error
for assignee and for candidate groups (theory) and only for its own token; cancel history/reason/incident token;
commands after cancel → `InstanceNotActive`; `SetVariables` replaces nested values, moves nothing, empty →
`Changed == false`; **`Input_state_is_not_mutated_by_completing_a_task`** (controller note: two independent
executors with identically seeded ids run the same `CompleteUserTask` on one input state; input bytes unchanged,
result states and effects equal; effects compared as type name + JSON because their records compare lists/JSON by
reference). `RunContextTests`: `Completing_an_unknown_scope_is_a_programming_error`.
`SequentialIds` got an optional start offset so those executors can't collide with ids already in the state.

## Files changed
Created: `src/Engine.Core/Execution/Behaviors/UserTaskBehavior.cs`,
`src/Engine.Core/Execution/Handlers/{CommandHandler,CompleteUserTaskHandler,SetVariablesHandler,CancelInstanceHandler}.cs`,
`tests/Engine.Core.Tests/Execution/UserTaskTests.cs`.
Modified: `Execution/{InstanceState,ProcessExecutor,RunContext}.cs`, `Behaviors/IFlowNodeBehavior.cs`,
`tests/.../Execution/RunContextTests.cs`, `tests/.../Harness/SequentialIds.cs`.

## Self-review findings
- Only `ExpressionEvaluationException` is caught; command variables enter state only through `MergeVariables`
  (deep clone); no LINQ in the resolve/apply paths (`FindIndex` and one `ToArray` on cancel).
- The brief lists the handlers under "Modify: ProcessExecutor.cs"; they are separate classes in `Handlers/`
  (registered there) so the executor doesn't grow with every command.
- `CancelInstance.Reason` has no field in `InstanceEnded`, so it is kept as `Data.reason` on the
  `InstanceEnded` history entry (not asked for by the brief; otherwise the input would be silently dropped).

## Concerns
- **Cancel leaves open incidents** in `State.Incidents` (and emits no `IncidentResolved`): the user-task case is
  the only one Task 7 creates (R16); Task 8 must extend `CancelToken` for incidents and jobs. Assignment and
  condition incidents can exist today.
- A token stopped by `LoopLimitExceeded` never activated its element, yet gets `ElementCancelled` on cancel (it has
  `Wait = Incident`). Distinguishing it would need extra state; left as is.
- Boundary timers attached to a user task are still ignored (Task 10).

## Analyzer rules turned off (R4)
None.
