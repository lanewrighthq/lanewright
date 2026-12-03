# Task 9 review (4c1c3b1..8526d3b)

Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/Execution/` for tests. I read the source hunks in full and the test hunks by test name and assertion, with the bodies of the scope, loop-guard and R34 tests read fully. I ran no tests; the report shows RED (compile error, then 25 behavioural failures, each explained), then GREEN (742/742, `-warnaserror` clean).

### Spec Compliance

- ✅ Spec compliant. Every rule in the brief and the Task 9 notes holds:
  - **Exclusive gateway**: walks the flows in XML order, skips the default, counts a flow without a condition as true, takes the first true flow, otherwise the default, otherwise raises `NoMatchingCondition`. An evaluation error raises `ConditionError` with the flow id in the message. Several incoming flows just pass through (`Behaviors/ExclusiveGatewayBehavior.cs:13-50`).
  - **Parallel gateway**: counts arrivals per flow with `Wait = Join`. When every incoming flow has ≥ 1, it takes one count and one waiting token per flow, then splits one new token along all outgoing flows. With `N == 1` it forks at once (`Behaviors/ParallelGatewayBehavior.cs:12-40`).
  - **R9**: both gateways bypass the generic `Leave`, and every exit still goes through `LeaveVia`.
  - **R10**: `Loop_without_wait_state_raises_incident` is here.
  - **R13**: the fork order is the XML order (`RunContext.cs`, `LeaveAlongAll`).
  - **R37**: gateway incidents resume at `Enter`.
  - **Notes**: the join mechanics, the cleanup of `JoinArrivals`, and the `EnterAgain` guard.
  - All five brief tests are present.

**Risk checks**

1. **Join semantics.** I traced `Join_waits_for_one_token_per_incoming_flow` through the code. `join` has incoming `[fm, fb]`.
   - Completing `a` sends a token through `m` to `join` via `fm`. `RecordArrival` gives `{fm:1}`; `fb` is 0, so the token waits.
   - Completing `a2` gives `{fm:2}`, and it waits. Active elements are `[b, join, join]` ✓.
   - Completing `b` arrives via `fb`, giving `{fm:2, fb:1}`, so every flow has ≥ 1.
     - For `fm`, `WaitingToken` returns the first waiting `fm` token, and `TakeBackArrival` gives `fm:1`. It is removed.
     - For `fb`, it returns the arriving token, and `TakeBackArrival` drops `fb`. It is removed.
   - `PutToken` puts the merged token on the gateway, and `LeaveAlongAll` sends it to `after`. Result: `[after, join]`, one `after` task, `{fm:1}` ✓.
   - The test asserts all of this, including `fb` gone and the survivor's `ArrivedViaFlowId = fm`.
   - Each firing consumes exactly one token per incoming flow (one `WaitingToken` and one `RemoveToken` per flow in the second loop) and emits one merged token. The surplus token keeps its count and waits for the next firing.
   - The first loop reads the live count dictionary before the second loop changes it, and the second loop iterates `gateway.Incoming`, not the dictionary. Clean.
2. **Scope safety.** The join does `RemoveToken` twice, then `PutToken`, then `LeaveAlongAll` → `LeaveVia`. None of these checks for scope completion, so no check runs between removing and adding.
   - `A_join_whose_tokens_are_the_last_in_the_scope_does_not_complete_it_early` builds exactly that case: a fork straight into a join. It asserts the instance is active, the scope is still there, and there is no `InstanceEnded`.
   - `TakeBackArrival` removes a flow's count when it reaches 0 and the gateway's entry once it is empty.
   - `A_join_in_a_loop_keeps_no_empty_entries` checks for empty entries after each of three rounds, and `Parallel_fork_and_join` checks `JoinArrivals` is empty at the end.
   - `CancelToken`'s new `Join` case takes back the arrival, and a RunContext-level test checks it one token at a time. Clean.
3. **Exclusive choice.**
   - The default flow is compared by id and skipped during the scan.
   - `EvaluateCondition(…, IncidentResume.Enter)` gives `null` (stop: incident raised), `false` (continue) or `true` (take). A flow without a condition is taken as true.
   - `Leave` passes `IncidentResume.Leave` to the same method, so the two phases share one evaluator.
   - Only `ExpressionEvaluationException` is caught, and a non-boolean result is turned into the incident explicitly (`RunContext.cs`, `EvaluateCondition`).
   - Retry: `EnterAgain` → `ElementActivated` → choose again with `Evaluation`, which is derived from the current variables. `Exclusive_no_match_no_default_raises_incident_then_retry_after_fix` goes through `SetVariables(2000)` → `RetryIncident` → `high`.
   - The tests also cover:
     - the first true flow winning over a later one;
     - an unconditioned flow beating the default;
     - a condition error stopping the gateway even when a later flow would hold;
     - type error, missing variable and non-boolean (theory, `ResumeAt = Enter`, message names the flow);
     - a retry before the fix raising a new incident.
   - Clean.
4. **Loop guard.**
   - `Loop_without_wait_state_raises_incident` (the brief's `x ↔ x2` body) asserts:
     - a single `LoopLimitExceeded`;
     - status Active;
     - exactly 1000 `ElementActivated`;
     - the token on an incident with `ResumeAt = Enter`.
   - R34: `A_looping_fork_gives_every_queued_token_its_own_incident` uses a fork that adds a token on every pass. It asserts more than one token, every token on an incident, and one `LoopLimitExceeded` incident per token. The `StopRun` code is unchanged from Task 6. Clean.
5. **`EnterAgain` guard.** It throws `InvalidOperationException` naming the token unless `Wait == None` (`RunContext.cs`, `EnterAgain`). Tests:
   - `Entering_again_a_token_that_waits_is_a_programming_error` (`UserTask` / `Incident` / `Join`): asserts the throw, the id in the message, and no effects.
   - `A_token_that_waits_for_nothing_enters_again`: asserts the positive path.
   - Clean.

### Strengths

- The two exit helpers, `LeaveVia(token, flow)` and `LeaveAlongAll`, reuse the `_taken` buffer and still go through the one `LeaveVia(token, flows)`. R38's single exit holds and the hot path does not allocate.
- Making `EvaluateCondition` take `resumeAt` puts the R37 phase decision at the call site, so the same evaluator serves `Leave` and the gateway with no duplicated try/catch.
- `RecordArrival` and `TakeBackArrival` are the only code that touches `JoinArrivals`. An inconsistent count, or a join token without `ArrivedViaFlowId`, throws `InvalidOperationException` instead of corrupting state.
- `PutToken` versus `AddToken` makes "put on the node without entering it" explicit. The merged token skips a second activation, and it is not counted against the loop guard.
- The tests reached a real modeling pitfall: the first loop test accidentally made `fork` a join. The fix, an exclusive merge, now documents that a parallel gateway with two incoming flows is a join.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **The join's history has unpaired activations** (`Behaviors/ParallelGatewayBehavior.cs:21-39`).
   - Every arriving token records `ElementActivated(join)`, because `Run` records it before calling the behavior. One firing records one `ElementCompleted(join)`, from `LeaveVia` on the merged token.
   - The consumed tokens get neither `ElementCompleted` nor `ElementCancelled`. A two-flow join therefore writes two activations and one completion, and a surplus token adds an activation that stays open until a later firing.
   - That matches "one firing", but a history consumer that pairs activations with completions per element will see dangling entries.
   - Fix: either record `ElementCompleted(join)` for each consumed token, or document that join activations are per arrival and its completion is per firing. The brief's "every leave writes `ElementCompleted`" does not settle which.

### Assessment

**Task quality:** Approved

**Reasoning:** The exclusive choice and the parallel join match the brief exactly, including the surplus-token join arithmetic. Scopes cannot complete early, `JoinArrivals` cleans itself up, and gateway incidents re-evaluate on retry as R37 requires. The loop guard, R34 and the `EnterAgain` guard each have a meaningful test.
