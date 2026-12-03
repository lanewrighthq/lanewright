# Task 7 review (0f6393c..9242ded)

Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/Execution/` for tests. I read the whole diff in one pass. I ran no tests; the report shows RED (compile error, then two behavioural rounds), then GREEN (692/692, `-warnaserror` clean).

### Spec Compliance

- ✅ Spec compliant. Every rule in the brief and the controller's notes holds:
  - Entering a user task evaluates `Assignee` and `CandidateGroups`. A failure raises `AssignmentError` and creates no task. Otherwise it emits `UserTaskCreated` with `TaskId = NewId()`, and the token waits with `Wait = UserTask, WaitRefId = TaskId` (`Behaviors/UserTaskBehavior.cs:12-37`).
  - Completing a task does a shallow merge with `VariablesChanged` and `Data` = the incoming variables, then `UserTaskCompleted`, then `Leave`, in that order (`Handlers/CompleteUserTaskHandler.cs:18-24`, asserted at `UserTaskTests.cs:527-544`).
  - `CancelInstance` removes every token, emits `UserTaskCancelled` per open task, sets `Status = Cancelled` and emits `InstanceEnded(Cancelled)` (`RunContext.cs`, `CancelAllAndEnd`).
  - `SetVariables` is a shallow merge.
  - R16: one `CancelToken`. R36: resolve before the clone. R37: `AssignmentError` resumes at `Enter`. R38: the merge helper and `Leave`.
  - The two controller-note tests exist.
  - All eight brief tests are present.
- ⚠️ Cannot verify from diff: per the agreed scope, cancellation does not resolve incidents. A cancelled instance whose token had an incident keeps that `IncidentRecord` in `State.Incidents`, and no `IncidentResolved` is emitted. `Cancel_removes_a_token_that_has_an_incident` (`UserTaskTests.cs`) asserts only that tokens are empty. **Task 8 must extend `CancelToken`** to resolve the token's incident and to cancel its job, and should add that assertion to this test.

**Risk checks**

1. **R36 ordering.**
   - `Execute` rejects a finished instance (`InstanceNotActive`) before it looks up the handler.
   - `CompleteUserTaskHandler.Resolve` finds the token with `Wait = UserTask` and `WaitRefId = TaskId` on the **input** state and throws `TaskNotFound` otherwise (`Handlers/CompleteUserTaskHandler.cs:8-16`). `ProcessExecutor.Run` clones only after `Resolve` returns.
   - Tests:
     - The unknown task keeps the same state reference and identical bytes (`Unknown_task_on_active_instance_throws_TaskNotFound`).
     - A duplicate completion keeps the same reference (`Completing_task_twice_throws_TaskNotFound`).
     - A finished instance gives `InstanceNotActive`.
     - A token id is not accepted as a task id.
     - A task whose `Leave` failed cannot be completed again.
   - Clean.
2. **Variables.**
   - Both handlers change variables only through `MergeVariables` (`CompleteUserTaskHandler.cs:21`, `SetVariablesHandler.cs:9`). It deep-clones values, and `VariablesChanged` gets its own copy (R38, Task 6).
   - The incoming object keeps its children (`SetVariables_replaces_nested_values_and_moves_nothing`), and a merge with nothing records nothing.
   - `Conditions_after_a_task_see_the_variables_it_was_completed_with` passes because `Evaluation` is derived on demand. Clean.
3. **Assignment.**
   - `EvaluateString` and `EvaluateStringList` throw `ExpressionEvaluationException` for any other type. I checked `Expressions/ValueTemplate.cs:45-63`: a string must be a string; a list is a comma string or a `JsonArray`, never a `ToString` fallback.
   - Only `ExpressionEvaluationException` is caught. The message names the failing attribute, and `ResumeAt = Enter`.
   - The theory covers a number given as assignee and as candidate groups. It checks that no `UserTaskCreated` is emitted, the token's incident wait, and that history stops at `ElementActivated`. Another test checks that only the faulty token is stopped. Clean.
4. **Cancellation.**
   - `CancelAllAndEnd` copies the token list and calls `CancelToken` on each, clears `Scopes` and `JoinArrivals`, then calls `EndInstance(Cancelled, {reason})`.
   - `CancelToken` emits `UserTaskCancelled` for a task wait and `ElementCancelled` for any token that has entered its node, then calls `RemoveToken` with no scope completion.
   - `Cancel_cancels_open_tasks` asserts the effects and history in order.
   - An instance with zero open tasks is covered by `Cancel_removes_a_token_that_has_an_incident`, and later commands give `InstanceNotActive`.
   - It is clean within the agreed user-task-only scope; Minor 1 is the one gap.
5. **Tests.**
   - `Input_state_is_not_mutated_by_completing_a_task`: two independent executors with identical id seeds (`SequentialIds(100)`, clear of ids already in the state) run the same completion on one input state. The completion splits into two new tasks and changes variables. The test asserts:
     - the input's bytes are unchanged,
     - the two result states are distinct objects but byte-identical,
     - the two effect lists are equal as type plus JSON.
   - `Completing_an_unknown_scope_is_a_programming_error`: asserts `InvalidOperationException`, the id in the message, and that nothing changed (`RunContextTests.cs`). The guard now runs before the token scan.
   - Both tests are meaningful.

### Strengths

- `CommandHandler<TCommand>` removes casts from every handler, and one handler class per command keeps `ProcessExecutor` from growing with each task.
- `CancelToken` decides whether to record `ElementCancelled` from `Wait != None`, so a token queued mid-run (one Tasks 10 and 11 will cancel) gets no history for an element it never entered.
- `WaitFor` makes "behaviors change state only through `RunContext`" true, not just documented.
- The Leave-incident-after-completion test pins the R37 behaviour the Task 6 review asked for: the task stays completed, `ResumeAt = Leave`, and it cannot be completed again.
- Keeping the cancel reason in history `Data` avoids silently dropping the command's input.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **A `LoopLimitExceeded` token gets `ElementCancelled` for an element it never entered** (`RunContext.cs`, `CancelToken`, the `Wait != None` check).
   - Its `Wait` is `Incident`, so the heuristic counts it as entered. The history then shows a cancellation with no activation.
   - The token's incident already says so: `LoopLimitExceeded` is the only incident raised before entry. When Task 8 adds incident resolution to `CancelToken`, it can skip `ElementCancelled` for that code, or the token can carry a flag.
   - Disclosed by the implementer; the cost is a wrong history row in a rare case.
2. **`Unknown_task_on_active_instance_throws_TaskNotFound` uses `Guid.NewGuid()`** (`UserTaskTests.cs`). It is the only non-deterministic id in the suite. A fixed GUID would match the rest of the suite.

### Assessment

**Task quality:** Approved

**Reasoning:** User tasks, variable merging and cancellation are built on Task 6's hooks without bypassing them, and they meet R16 and R36–R38. Rejected commands leave the caller's state reference and bytes intact, and the two required tests are real. The one carried gap, incident cleanup on cancel, is Task 8's scope.
