# Task 11 review (23784f2..6cbf8c4)

The range has two commits: `76e4101` (the Task 10 leftovers) and `6cbf8c4` (embedded sub-process and terminate end). Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/Execution/` for tests.

I read the source hunks in full. For `SubProcessTests.cs` I read the test names and assertions, and both terminate tests in full. I ran no tests. The report shows RED (15 expected `NotSupportedException` failures) and GREEN at 786/786 with `-warnaserror` clean. 786 = 770 + 16 new tests.

### Spec Compliance

- ✅ Spec compliant. Every rule in the brief, the Task 11 notes, R45 and R46 holds:
  - **Sub-process entry:** opens a `ScopeInstance(ElementId = sp, ParentTokenId = token.Id)`, the token waits with `Wait = SubProcess` and `WaitRefId = scope`, a token starts on `StartEventId` in the child scope, and boundaries are resolved before the scope opens and scheduled after (`Behaviors/SubProcessBehavior.cs`, `RunContext.OpenScope`).
  - **Empty child scope:** the scope is removed and the parent token calls `Leave` (`CompleteScopeIfEmpty`).
  - **Terminate end:** cancels everything else in its scope instance and nested scopes, then the scope completes normally. At the root this gives `Terminated` and `InstanceEnded(Terminated)` (`RunContext.Terminate`).
  - **Interim exceptions:** both of Task 6's interim `NotSupportedException`s are gone.
  - **R16:** `CancelToken` now handles `Wait = SubProcess`.
  - **R45:** `Subprocess_runs_and_returns` expects `["inner", "sp"]`.
  - **R46:** `ElementCompleted(term)` comes before the `ElementCancelled` entries it causes. Both terminate tests assert this order.
  - **R13:** the root fork lists `t1` first.
  - All four brief tests are present.

**Risk checks**

1. **Recursive cancel.** The new `SubProcess` case in `CancelToken` runs in this order:
   - `CancelTokensIn(childScope)`: a snapshot of every token **directly** in that scope, each sent through `CancelToken` itself. A nested sub-process token recurses into its own scope. Tokens already removed in this run are skipped, which matters because the snapshot still holds nested tokens the recursion has already removed.
   - Then the child scope is removed (`ScopeIndexOf` throws on an unknown scope).
   - Then the sub-process token's own boundary jobs, `ElementCancelled(sp)`, and `RemoveToken`.

   Every inner token kind goes through the existing cases: task and job cancelled, incident resolved, join arrival taken back. No scope or token is left behind.

   `CancelAllAndEnd` now skips tokens already removed by a recursive cancel. `Cancel_cancels_a_running_subprocess_once` asserts exactly one `UserTaskCancelled` and one `ElementCancelled(inner)`, and the harness would fail on a duplicate anyway.

   `Boundary_on_subprocess_cancels_everything_inside_it` cancels an inner service job, that job's own boundary timer, and a nested sub-process with its task. It then asserts that `OpenJobs` is empty, one scope remains and only `timeout` is active. Clean.
2. **Scope completion.**
   - `Consume`, then `CompleteScopeIfEmpty`: when the scope has no tokens it is removed. A child scope then finds its parent token, which must have `Wait = SubProcess` and a `WaitRefId` equal to the scope (anything else throws `InvalidOperationException`), and calls `Leave(parent)`. That goes through `LeaveVia`, which cancels the sub-process's boundary jobs (`Completing_a_subprocess_cancels_its_boundary_timer`).
   - A failed leave puts a `Leave`-phase incident on the parent after the scope is already gone, so a retry only re-runs `Leave` (`Failing_to_leave_a_subprocess_raises_a_leave_incident_on_its_token`).
   - The scope is removed before `Leave` runs, so no path completes it twice.
   - Cancellation removes the scope directly in `CancelToken` and never calls `CompleteScopeIfEmpty`, and `RemoveToken` never completes a scope. So an empty scope caused by cancellation does not trigger a normal completion, and an interrupting boundary does not make the parent leave.
   - `A_subprocess_completes_only_when_its_last_token_ends` and `Nested_subprocesses_run_and_return` cover the normal path. The RunContext test covers the missing-parent guard. Clean.
3. **Terminate.** `Terminate` records `ElementCompleted(end)` (R46), removes its token, calls `CancelTokensIn(scope)` and then the private `CompleteScopeIfEmpty(scope, Terminated)`.
   - **Inside a sub-process:** the child scope empties, so the parent leaves. `Terminate_in_subprocess_ends_only_subprocess` asserts the exact history: `ElementCompleted term`, `ElementCancelled b`, `ElementCompleted sp`, `ElementActivated after`. Status stays Active and there is no `InstanceEnded`.
   - **At the root:** `Status = Terminated` and `InstanceEnded(Terminated)` as the last effect, with tokens, scopes and open tasks all empty. `Terminate_at_root_cancels_running_subprocesses_and_joins` adds a running sub-process and a waiting join token, and `JoinArrivals` ends empty.
   - **Queued tokens:** tokens queued in the terminated scope (`Wait = None`) get no `ElementCancelled` and are skipped by `Run` through `_removed`.
   - **Shared routine:** `CancelInstance` (`CancelAllAndEnd`) and an interrupting boundary on a sub-process (`BoundaryTimerSupport.Fire` → `CancelToken`) reach the same `CancelToken` and `CancelTokensIn`. Clean.
4. **Entry rules.**
   - R42: `SubProcessBehavior` calls `BoundaryTimerSupport.Resolve` before `OpenScope`. A `TimerError` opens no scope and schedules nothing, and the retry after the fix opens it (`A_boundary_timer_error_keeps_the_subprocess_from_starting`).
   - R43: `Schedule` sets `BoundariesScheduled`, which the same test asserts after the retry. A sub-process token can only be Enter-retried after a `TimerError` (flag not set) or a `LoopLimitExceeded` (never entered), so no double scheduling is possible.
   - The non-interrupting boundary leaves the sub-process running (two scopes, three active elements). Clean.
5. **Task 10 leftovers.**
   - `Join_waits_for_one_token_per_incoming_flow` now asserts the firing command's exact ordered history and the join's whole-run sequence of three activations and two completions.
   - `A_join_whose_tokens_are_the_last_in_the_scope_does_not_complete_it_early` asserts the start command's exact history.
   - `BoundaryTimerSupport.Next` has the comment explaining the deliberate stop on calendar overflow.
   - Clean.

### Strengths

- Recursion is used only for the scope tree: `CancelToken` ↔ `CancelTokensIn`. The token run stays queue-driven, and the snapshot plus `_removed` skip makes the cancel order-independent and duplicate-free.
- Completion and cancellation are kept apart by construction: only `Consume` and `Terminate` reach `CompleteScopeIfEmpty`, and cancellation removes scopes itself. So an interrupted sub-process can never leave normally.
- Terminate reuses the normal completion path with a different root status, through one private overload, rather than a second implementation. Inside a sub-process this gives the brief's "completes as normal" for free.
- `CompleteScopeIfEmpty` checks the parent token's wait and its `WaitRefId` against the scope. A corrupted state fails loudly instead of moving the wrong token.
- The tests assert exact history order for every terminate and boundary path, and check that cancellation happens exactly once.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **No test for a terminate inside a sub-process that contains a running nested sub-process** (`SubProcessTests.cs`). The two existing paths each have a test: terminate at the root cancelling a sub-process, and an interrupting boundary cancelling a nested sub-process. A terminate in an inner scope that recursively cancels a nested scope, after which the outer sub-process leaves, uses the same code, but no test pins it. Fix: add one test in which `sp` holds `a → term` and a running `nested` with a task, and assert that the nested task and scope are cancelled, `sp` completes, and `after` is active.

### Assessment

**Task quality:** Approved

**Reasoning:** Embedded sub-processes and terminate end are built on the single `CancelToken` routine and on the existing completion path. Recursive cancellation leaves no orphaned token, scope, job, incident or join arrival, and an empty scope caused by cancellation never triggers a normal completion. R42, R43, R45 and R46 hold, and the Task 10 leftovers are closed.
