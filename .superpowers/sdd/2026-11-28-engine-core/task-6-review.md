# Task 6 review (29c1646..8ae5eec)

Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/` for tests. I read the diff in two passes. I ran no tests; the report shows RED, then GREEN (652/652, `-warnaserror` clean).

### Spec Compliance

- ✅ Spec compliant. Every type and signature in the brief's Interfaces block is present and matches, with `ExecutionContext` → `RunContext` per R12 and R5 property shapes. The execution rules hold:
  - `DeepClone` once per command (`ProcessExecutor.cs:491`).
  - `InstanceAlreadyStarted` and `InstanceNotActive` (`:476-490`).
  - The root scope, start token and `InstanceStarted` history (`:500-519`).
  - The R6 start-event choice (`:521-534`).
  - The generic `Leave` with no partial split, `NoOutgoingFlowTaken` and `ConditionError` (`RunContext.cs:638-666`, `:718-741`).
  - `ElementActivated` on every entry (`:629`) and `ElementCompleted` on every leave or consume (`:674`, `:690`, R14).
  - Root completion → `Completed`, history `InstanceEnded`, then the effect `InstanceEnded(Completed)` (`:708-713`, `:778-789`).
  - The loop guard plus R34: an incident on the tripping token and on every queued, non-removed token. Waiting tokens are never in the queue, so they are untouched (`:621-625`, `:745-757`).
  - `FrozenDictionary<Type, IFlowNodeBehavior>` (`Behaviors/IFlowNodeBehavior.cs:65-75`), and every harness member the brief lists.
  - R10: the loop test is correctly left for Task 9. R11: the round trip populates every field, including `0.1m` (`StateSerializerTests.cs:157-218`). R17: camelCase and string enums (`InstanceStateSerializer.cs:437-442`).
- ⚠️ Cannot verify from diff: the brief's `Input_state_is_not_mutated`, "execute the same state twice", cannot be written yet, because no non-start command runs in Task 6 (`ProcessExecutor.cs:497`). The refused-command half of the test (`BasicFlowTests.cs:983-988`) goes down a path that throws before the state is touched, so it does not exercise the clone. `DeepClone_shares_nothing_that_can_change` covers clone independence directly. **The controller should make sure Task 7 adds the real variant**: complete the same task twice on one input state and compare that input's serialized bytes before and after.

**Risk checks**

1. **Purity.**
   - Start clones the command's variables (`ProcessExecutor.cs:509`). Every other command clones the state once before anything runs (`:491`).
   - `DeepClone` copies every mutable part: variables by `JsonNode.DeepClone`, tokens and scopes cloned, `Boundaries` and `Incidents` (immutable records) as new lists, `JoinArrivals` per inner dictionary (`InstanceState.cs:388-409`).
   - Effects carry no `JsonNode` yet: every `HistoryRecorded.Data` is null.
   - Conditions return `bool`, so no context node escapes.
   - The test asserts that the command's object keeps no parent and that two starts share nothing (`BasicFlowTests.cs:975-981`). Clean.
2. **Determinism.**
   - FIFO `Queue<Token>`. `LeaveVia` puts the moving token first, then one new token per further flow, in `Outgoing` order (`RunContext.cs:672-685`), and `Outgoing` is in XML order (Task 4). The test asserts the order (`BasicFlowTests.cs:877-882`).
   - History is appended in the order of execution.
   - Ids come only from `IIdGenerator`, and `Now` is read once per command (`ProcessExecutor.cs:491`, `:514`). There is no `DateTime.Now` in the diff.
   - The harness uses sequential ids and a fixed clock. Clean.
3. **Exception discipline.**
   - Only `ExpressionEvaluationException` is caught (`RunContext.cs:725`), and a non-boolean result becomes an incident explicitly (`:736`).
   - I checked whether arithmetic faults escape as other exception types: `Evaluator.cs:287-294` maps `DivideByZeroException` and `OverflowException` to `ExpressionEvaluationException`.
   - `NotSupportedException` and `KeyNotFoundException` propagate.
   - The five codes match the brief.
   - A failure leaves the caller's state untouched: start builds a fresh state, other commands work on the clone, and the harness assigns only after success (`EngineHarness.cs:1386-1388`). Clean.
4. **Extensibility.** I checked against the Interfaces blocks of Tasks 7–11:
   - Task 7 can use `Evaluation`, `RaiseIncident`, `Emit`, `Leave` and `EndInstance`. `CancelToken` (R16) can be built on `RemoveToken` plus `_removed`, which already keeps cancelled queued tokens from entering (`:616`, `:752`).
   - Task 9 can use `LeaveVia(token, flows)`.
   - Task 11 replaces the child branch of `CompleteScope` (`:783-786`) and the terminate throw.
   - No restructuring is needed. Three seams need small additions; see Minor 1–3.
5. **Hot-path cost.**
   - One clone per command, stateless singleton behaviors, a frozen type lookup, and a reused `_taken` buffer.
   - Each node entry allocates its `HistoryRecorded` effects and nothing else.
   - `Consume` scans all tokens (`HasTokens`, `List.Remove`, `RunContext.cs:759-776`). That is O(T) per removal, bounded by the 1000-entry guard, and acceptable at Task 6 sizes.
   - The serializer is source-generated. Round-trip fidelity is asserted at the JSON level and field by field, `0.1m` included (R11).
   - One avoidable cost: Minor 4.

### Strengths

- The `RunContext` loop is small and has no recursion: behaviors only enqueue. `_removed` makes cancellation of queued tokens safe ahead of R16.
- `Leave` evaluates every condition before it moves anything, so a failing second condition leaves no half-split (`RunContext.cs:638-666`). `Condition_that_cannot_be_decided_raises_incident` pins this for three failure kinds.
- The loop guard has boundary tests at exactly 1000 entries (completes) and 1002 (incidents on both the tripping and the queued token), using only Task 6 elements (`BasicFlowTests.cs:1063-1093`).
- The serializer is strict on bad input: `RespectNullableAnnotations` and `required` reject incomplete JSON (`StateSerializerTests.cs:1233-1240`). Dictionary keys are not camel-cased, and the test covers it.
- The harness applies effects strictly and fails loudly on an unknown removal or a duplicate add. It also implements R15.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **`LeaveVia` does not clear `Token.Boundaries`** (`RunContext.cs:672-679`).
   - It resets `Wait` and `WaitRefId` but carries the boundary job refs onto the next node.
   - Task 10 must cancel them "when the activity ends normally" (plan, Task 10). With this shape, every activity behavior has to remember to do it before calling `Leave`.
   - If `Leave` then raises an incident (`NoOutgoingFlowTaken` after a task completes), the boundaries would already be cancelled while the token still sits on the activity.
   - Fix: make `LeaveVia`, the single point where a token leaves its node, the place that cancels and clears boundaries (a no-op now), or at least assert `Boundaries` is empty there.
2. **Incidents raised by `Leave` say "entered", but retry must not re-enter.**
   - Task 8 defines retry as "re-enter the token's node".
   - A `NoOutgoingFlowTaken` or `ConditionError` incident raised by the generic `Leave` after a user task is completed (Task 7) would, if re-entered, create a **second user task**.
   - `LoopLimitExceeded` tokens, in contrast, never entered (`RunContext.cs:621-624`), so for them re-entering is right.
   - The phase can be recovered from `IncidentRecord.Code`, so no restructuring is needed. Still, Task 6 is where the codes are defined, and their doc comments (`InstanceState.cs:341-355`) should say which phase each resumes, so Task 8 dispatches by code: Leave-phase codes re-run `Leave`, the rest re-enter.
3. **`RemoveToken` is private, and the only public removal is `Consume`** (`RunContext.cs:688-696`, `:759`).
   - `Consume` records `ElementCompleted` and completes the scope when it becomes empty.
   - Task 9's join must remove the arrived tokens *and* add the merged one. If it does that through `Consume` in that order, the scope completes early when the join's tokens are the last ones in it.
   - Expose a removal without the completion check, or document that callers must add before they consume.
4. **A stale or unknown command will pay for a full clone.** `Execute` clones before `Apply` (`ProcessExecutor.cs:491-493`). Under at-least-once delivery, duplicate `CompleteJob` and stale `FireTimer` messages are common, and Tasks 8 and 10 make them effect-free no-ops. Recommend that Tasks 7, 8 and 10 resolve the target (task, job or incident) on the input state before cloning. For a no-op they can return the input state with no effects, and `TaskNotFound` / `IncidentNotFound` can be thrown before the clone.
5. **`Evaluation` is captured once from `state.Variables`** (`RunContext.cs:574`).
   - `InstanceState.Variables` has a public setter (R5), and only a doc comment says it is "changed in place, never replaced" (`InstanceState.cs:372`).
   - A handler that assigns `State.Variables = merged` would silently evaluate against the old object.
   - Fix: derive `Evaluation` on demand, or keep the merge helper in `RunContext` so no handler assigns `Variables`.
6. **No check that the state belongs to the definition** (`ProcessExecutor.cs:471-495`). If `state.DefinitionKey != definition.Key`, the run fails with a `KeyNotFoundException` from `NodeOf`, or runs against the wrong graph. A one-line `ArgumentException` would make the runtime's pairing bug obvious.
7. **The harness is loose in two places** (`EngineHarness.cs`):
   - `NextDueTimer` breaks ties between timers due at the same moment by dictionary enumeration order (`:1426-1429`), which is not scheduling order once jobs have been removed. Tie-break on an insertion counter.
   - Nothing asserts R15's other half: that the executor never emits `JobScheduled` or `JobCancelled` for the consumed job. Today such a `JobCancelled` is silently absorbed (`:1396-1406`). Assert it, so Tasks 8 and 10 cannot regress it unnoticed.
8. **`Input_state_is_not_mutated` uses `GuidV7IdGenerator(TimeProvider.System)` and `Guid.NewGuid()`** (`BasicFlowTests.cs:965-967`). The test is non-deterministic where the harness's fixed ids would do.

### Assessment

**Task quality:** Approved

**Reasoning:** The executor core is pure, deterministic and strict about exceptions. It satisfies the brief, R12–R17 and R34, and it can be extended by Tasks 7–11 without restructuring. The Minor items are seams that later tasks must handle correctly (boundary cleanup on leave, retry phase by incident code, join removal, clone-before-lookup); they are best settled now as notes in the briefs of Tasks 7–10.

## Re-review 1 (8ae5eec..0f6393c)

Paths: `src/Engine.Core/Execution/` (shortened to `Execution/`) for source, `tests/Engine.Core.Tests/` for tests. I ran no tests. The fix report names the covering tests and shows RED (17 failures, each explained), then GREEN (665/665, `-warnaserror` clean).

### Finding Verdicts

1. **`LeaveVia` is the single exit and cancels boundaries**: ADDRESSED. After `ElementCompleted`, `LeaveVia` emits one `JobCancelled` per `BoundaryTimerRef` and clears the list (`RunContext.cs:319-338`). `Leave` reaches it only once a flow has been chosen, and both incident paths return before it, so their boundaries are kept (`:297-308`). Tests: `RunContextTests.cs:789-814`, one each for the leave and incident cases.
2. **R37 `ResumeAt`**: ADDRESSED.
   - `IncidentResume { Enter, Leave }` is defined, and `IncidentRecord` gains `ResumeAt` (`InstanceState.cs:66-82`).
   - `RaiseIncident` requires the argument, with no default (`RunContext.cs:411`).
   - `NoOutgoingFlowTaken` and both `ConditionError` paths set `Leave` (`:300-304`, `:438-456`). `LoopLimitExceeded` sets `Enter` for both the tripping and the queued tokens (`:467`, `:490`).
   - Each code is documented (`InstanceState.cs:84-109`).
   - The R11 sample uses the non-default `Leave`, and the JSON test asserts `"resumeAt":"Leave"` (`StateSerializerTests.cs:932`, `:954`). The flow tests assert the value on all three paths (`BasicFlowTests.cs:526`, `:548`, `:620`).
3. **Removal without scope completion**: ADDRESSED. `RemoveToken` is public and only removes and marks the token (`RunContext.cs:353-362`). Completion runs only through `Consume` and the explicit `CompleteScopeIfEmpty` (`:345-385`), and `Consume` documents it. Tests: `RunContextTests.cs:816-858`, including that a removed queued token does not enter its node.
4. **R36 resolve before clone**: ADDRESSED.
   - Handlers are looked up in a `FrozenDictionary` (`ProcessExecutor.cs:158-159`, `:224-226`). The table is empty for now.
   - `Run` calls `Resolve` on the input state. An unknown target throws from `Resolve`; a stale one returns `ExecutionResult(state, [])` with no clone. Only then come `DeepClone`, `Apply` and `Run` (`:207-220`).
   - `CommandTarget.TokenIndex` relies on `DeepClone` keeping list order, which `ConvertAll` does (`ICommandHandler.cs:39-49`).
   - Tests cover the stale (same instance, no effects), unknown (state bytes unchanged) and resolved (runs on a copy) cases (`ExecutorPipelineTests.cs:692-729`).
5. **`Evaluation` on demand, one merge helper**: ADDRESSED.
   - `Evaluation` is re-derived whenever `State.Variables` is a different object (`RunContext.cs:274-277`).
   - `MergeVariables` deep-clones every value. Its `VariablesChanged` history gets a separate clone, so state and effect share no node (`:393-406`). Null or empty input records nothing.
   - I grepped `Execution/` for `Variables =`: the only hits are the initializers at instance creation (`InstanceState` default, `DeepClone`, `Start`). No reassignment remains.
   - Tests: `RunContextTests.cs:860-914`.
6. **Definition-key check**: ADDRESSED. `ArgumentException` (`ParamName = "state"`) is thrown before the status check and the clone (`ProcessExecutor.cs:187-191`). Test: `ExecutorPipelineTests.cs:731-743`.
7. **Harness**: ADDRESSED.
   - Timers due at the same moment now break ties on an insertion sequence (`EngineHarness.cs:981-983`, `:1065`, `:1084`).
   - A result that schedules or cancels the consumed job now throws before any harness state changes (`:1019-1030`).
   - The two cancel paths now also update the sequence map (`:1088-1092`, `:1114`).
   - Neither check is exercised until Tasks 8 and 10 (disclosed).
8. **Deterministic ids in `Input_state_is_not_mutated`**: ADDRESSED. The test uses `SequentialIds` and `EngineHarness.InstanceId` (`BasicFlowTests.cs:563-566`). It now also runs **the same waiting state twice** through a resolving handler, and checks that the input keeps its one token and its serialized bytes (`:583-592`). This closes the round-0 ⚠️ the brief asked for.

### New Breakage in the Fix Diff

- Critical: none. Important: none.
- **Minor: `CompleteScopeIfEmpty` is public but trusts its argument** (`RunContext.cs:376-378`). Given a scope id that is not in `State.Scopes` (unknown, or already completed), `FindIndex` returns -1 and the call fails with an `ArgumentOutOfRangeException` that names nothing. Task 9's join and Task 11's terminate will call it directly, so a guard with a clear message would help (or `UnreachableException`, since this would be an engine bug).

### Out-of-Scope Observations

- R37 replaces the plan's six-member `IncidentRecord` with seven members, and later task briefs and tests that build one should use the new shape (disclosed in the report).

### Verdict

**Fix round:** All findings addressed, no new Critical/Important breakage.

**Task quality:** Approved
