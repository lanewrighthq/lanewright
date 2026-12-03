# Task 9 report: exclusive and parallel gateways

Commit: `8526d3b feat(core): exclusive and parallel gateways`

## What was built
- `Behaviors/ExclusiveGatewayBehavior.cs`: walks the outgoing flows in XML order, skipping the default. A flow with
  no condition holds. For a flow with a condition it calls `ctx.EvaluateCondition(token, flow, Enter)`: `null`
  means a `ConditionError` incident was raised, so it stops; `false` goes on; `true` takes the flow. If no flow is
  taken it uses the default, else raises incident `NoMatchingCondition`. Both incidents resume at `Enter` (R37 /
  notes): re-entering chooses again with the current variables. A gateway with several incoming flows is a plain
  pass-through.
- `Behaviors/ParallelGatewayBehavior.cs`: with ≤ 1 incoming flow it forks at once (`LeaveAlongAll`). Otherwise it
  runs the join algorithm below.
- `IncidentCodes.NoMatchingCondition` (resumes at `Enter`). The `ConditionError` doc now names both phases.
- `RunContext` additions:
  - `EvaluateCondition(token, flow, resumeAt)` is now public. `Leave` passes `Leave`; the gateway passes `Enter`.
  - `LeaveVia(token, flow)` and `LeaveAlongAll(token)` reuse the `_taken` buffer, so they do not allocate. Every
    exit still goes through `LeaveVia(token, flows)` (R38).
  - `PutToken` adds a token without enqueueing it; `AddToken` is now `PutToken` plus enqueue.
  - `JoinKey(scope, gatewayId)` → `$"{scope:N}/{gatewayId}"`.
  - `RecordArrival(token)` counts the arrival, sets `Wait = Join` and returns the counts.
  - `TakeBackArrival(token)` decrements the count. A count that reaches 0 is removed, and so is a gateway entry
    left empty. It throws if no arrival is counted.
  - `CancelToken` (R16) handles `Join`: it calls `TakeBackArrival` and records `ElementCancelled`.
  - Task 8 review Minor: `EnterAgain` throws `InvalidOperationException`, naming the token, unless
    `Wait == None`.
  - `ArrivalFlowOf(token)` is private and throws if a join token has no `ArrivedViaFlowId`.

## Join algorithm
1. `RecordArrival`: `JoinArrivals[key][arrivedVia]++`, and the token waits (`Join`).
2. If any incoming flow has a count of 0, return.
3. Otherwise, for each incoming flow in XML order, take the first token in `State.Tokens` that waits at this
   gateway in this scope and arrived by that flow. Call `TakeBackArrival` on it, then `RemoveToken` (which never
   completes a scope).
4. `PutToken` a new merged token on the gateway (`ArrivedViaFlowId = null`), then `LeaveAlongAll` it (one
   `ElementCompleted`, outgoing flows in XML order).

No scope-completion check runs between removing and adding, so a join whose tokens are the last in a scope never
completes it early. Extra tokens on an already-satisfied flow keep waiting with their counts, and empty entries
are removed.

## TDD evidence
RED 1 (tests only): `dotnet build BpmnEngine.slnx` → `CS0117: 'IncidentCodes' does not contain a definition for
'NoMatchingCondition'`. I added just that constant.

RED 2: `dotnet test BpmnEngine.slnx` → `Failed!  - Failed: 25, Passed: 717, Total: 742`:
- 16 × `'x'/'m' cannot run: ExclusiveGateway nodes do not run yet`
- 6 × `'fork' cannot run: ParallelGateway nodes do not run yet`
- 3 × `Assert.Throws() Failure: No exception was thrown` (the `EnterAgain` guard theory)

All of these were expected.

First GREEN attempt on the execution tests: 1 failure, `A_join_in_a_loop_keeps_no_empty_entries`. The bug was in
the test: looping back into `fork` gave it two incoming flows, which made it a join. The fix was to loop through an
exclusive merge `m`. After that, and after rewriting the exclusive gateway to branch on the result of
`EvaluateCondition` instead of reading `token.Wait`:
```
dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution" -> Passed! Failed: 0, Passed: 118
dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
dotnet build BpmnEngine.slnx -warnaserror                   -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                                 -> Passed! Failed: 0, Passed: 742, Total: 742
```

## Tests
- `GatewayTests.cs` (the five brief tests, with string-list `Assert.Equal` written as
  `Assert.Equal<IEnumerable<string>>`, R4 syntax only). The brief tests also assert the history and the
  `ArrivedViaFlowId`. Added:
  - the first true flow wins over later true ones
  - an unconditioned flow beats the default
  - exclusive merge
  - retrying before the fix raises a new incident
  - type error, missing variable and non-boolean condition (theory, `ResumeAt = Enter`, message names the flow)
  - a condition error stops the gateway even when the default exists
  - fork order and join history; `JoinArrivals` counts during the join and empty after
  - the merged token is new
  - **a join whose tokens are the last in the scope does not complete the instance early**
  - a one-incoming parallel gateway forks at once
  - a join in a three-round loop keeps no empty entries
  - cancelling at a join (instance-level, and RunContext-level `CancelToken` taking back counts one by one)
  - `Loop_without_wait_state_raises_incident` (R10; also 1000 activations, `ResumeAt = Enter`)
  - a self-feeding fork gives every queued token its own incident (R34)
- `RunContextTests.cs`: `EnterAgain` throws for `UserTask` / `Incident` / `Join` and nothing runs; `EnterAgain`
  for `Wait = None` enters.

## Files changed
- Created: `Behaviors/{ExclusiveGatewayBehavior,ParallelGatewayBehavior}.cs`,
  `tests/.../Execution/GatewayTests.cs`.
- Modified: `Execution/{InstanceState,RunContext}.cs`, `Behaviors/IFlowNodeBehavior.cs`,
  `tests/.../Execution/RunContextTests.cs`.

## Self-review findings
- Only `ExpressionEvaluationException` is turned into an incident. Inconsistent join bookkeeping throws
  `InvalidOperationException`, because that is a bug.
- Hot paths do not allocate per pass: exclusive and fork reuse `_taken`, and the join only allocates its counts
  dictionary the first time a gateway receives a token in a scope.
- Picking the waiting token is a linear scan over the instance's tokens, done once per incoming flow per firing
  (instances hold few tokens).
- `RecordArrival` returns the live dictionary as `IReadOnlyDictionary`. The behavior reads it before changing
  anything through `TakeBackArrival`.

## Concerns
- Which waiting token a firing uses up is "first in `State.Tokens`". Token ids are not observable through tasks at
  a join, so this only affects which token id survives.
- A parallel gateway with zero incoming flows (only reachable if the validator allows it) forks like the
  one-incoming case.

## Analyzer rules turned off (R4)
None.
