# Task 6 report: execution state, commands/effects, executor core, test harness

Commit: `8ae5eec feat(core): execution state, commands, effects and executor core`

## What was built
- `Execution/InstanceState.cs`: `InstanceStatus`, `WaitKind`, `Token`, `BoundaryTimerRef`, `ScopeInstance`,
  `IncidentRecord`, `IncidentCodes` (`NoOutgoingFlowTaken`, `ConditionError`, `LoopLimitExceeded`; later tasks add
  theirs here, like `ParseErrorCodes`), `InstanceState` (R5: mutable `{ get; set; }`, collections initialized empty;
  `ElementId` / `DefinitionKey` are `required`). `DeepClone()` copies by hand: variables via `JsonNode.DeepClone`,
  tokens / scopes cloned, the immutable record lists (`Boundaries`, `Incidents`) copied as lists, `JoinArrivals`
  copied per inner dictionary (comparers kept).
- `InstanceStateSerializer.cs`: STJ source-generated `InstanceStateJsonContext` (internal), camelCase,
  `UseStringEnumConverter = true` (R17), `RespectNullableAnnotations = true` (a `null` non-nullable member such as
  `variables` is a `JsonException`); `Deserialize` of JSON `null` throws `JsonException`. Dictionary keys
  (`JoinArrivals`, variable names) are not renamed.
- `Commands.cs`, `Effects.cs`, `ExecutionResult.cs`, `ExecutionException.cs` (+ `ExecutionErrorCode`),
  `IIdGenerator.cs` (+ `GuidV7IdGenerator`): exactly the brief's signatures.
- `ProcessExecutor.cs`: argument checks; `StartInstance` with a state → `InstanceAlreadyStarted`; other commands on a
  non-active state → `InstanceNotActive` (checked before the command is looked at); one `DeepClone` per non-start
  command. `StartInstance` resolves the start event (R6: none start, or a named start event of the root scope —
  none or timer; anything else, or no none start, → `UnknownStartEvent`), deep-clones the command's variables,
  creates the root scope, records `InstanceStarted`, puts a token on the start event and runs. Non-start commands
  go through `Apply(ctx, command)`, which for now throws `NotSupportedException`; Tasks 7–11 turn it into a switch
  with one arm per command.
- `RunContext.cs` (R12) — see run loop below. Public surface for behaviors/handlers: `Definition`, `State`, `Now`,
  `Evaluation`, `NewId()`, `NodeOf(token)`, `Emit`, `RecordHistory`, `AddToken`, `Run`, `Leave`,
  `LeaveVia(token, flows)` (for Task 9's gateways: they choose the flows, the context moves tokens),
  `Consume(token)`, `RaiseIncident(token, code, message, jobId?)`, `EndInstance(status)` (for Task 7 cancel / Task 11
  terminate), `ToResult()`.
- `Behaviors/IFlowNodeBehavior.cs`: the interface plus `FlowNodeBehaviors.For(node)` — a static
  `FrozenDictionary<Type, IFlowNodeBehavior>` of stateless singletons; later tasks add one line per behavior. A node
  type with no behavior → `NotSupportedException` (a bug/unfinished feature, not an incident).
- `StartEventBehavior` (→ `Leave`), `EndEventBehavior` (→ `Consume`; a terminate end throws `NotSupportedException`
  until Task 11).
- `tests/.../Harness/EngineHarness.cs`: the brief's API. Deterministic sequential ids, `FakeTimeProvider` at
  2026-01-01Z, fixed `InstanceId`. Applies effects strictly (an effect that removes an unknown task/job/incident or
  adds a duplicate throws — that is an engine bug). R15: drops the job named by `CompleteJob`/`FailJob`/`FireTimer`
  after every successful Execute. `Advance` fires due timer jobs earliest first, setting the clock to each job's
  `DueAt` before firing (so jobs scheduled by a firing inside the window fire too), stops if the instance ended,
  then sets the clock to the target. A throwing `Execute` changes nothing in the harness.

## Run loop design
- **Work queue (R13):** a FIFO `Queue<Token>`. `AddToken` appends a new token to state + queue; `Run` dequeues,
  skips tokens removed in this run (lazy `HashSet<Token>`), records `ElementActivated`, calls the node's behavior.
  Behaviors never call `Enter` themselves, so there is no recursion.
- **Leave (R9):** evaluates every outgoing flow's condition **before** moving anything (an error on a later flow
  leaves no partial split). Absent or `true` → taken; `ExpressionEvaluationException` or a non-boolean value →
  incident `ConditionError` naming the flow; none taken → `NoOutgoingFlowTaken`. Then `LeaveVia`: `ElementCompleted`,
  the token itself moves along the first flow (Wait/WaitRefId reset), each further flow gets a new token, enqueued
  in XML order. Only `ExpressionEvaluationException` is caught.
- **Scope completion:** `Consume` records `ElementCompleted` (R14), removes the token and, if its scope has no token
  left (plain loop over the instance's tokens, only at token removal), removes the scope; the root scope ending →
  `Status = Completed`, `HistoryRecorded(InstanceEnded)`, `InstanceEnded(Completed)`. A child scope completing throws
  `NotSupportedException` (no behavior creates one yet; Task 11 replaces this branch).
- **Loop guard:** a per-run counter of node entries. When a token would be entry number 1001, it gets
  `LoopLimitExceeded` and so does **every token still queued**, then the run returns its state (progress kept, status
  Active). Reason: otherwise those tokens would sit with `Wait = None` and nothing would ever move them; with an
  incident each can be retried (Task 8). In a single-token loop (Task 9's test) this is exactly one incident.

## TDD evidence
RED 1 (tests + harness only): `dotnet build BpmnEngine.slnx` → `error CS0234: The type or namespace name
'Execution' does not exist in the namespace 'Engine.Core'` (and CS0246 for each type). Expected: nothing existed.

RED 2 (public types with the brief's shapes; `DeepClone`, the serializer and `Execute` throwing
`NotImplementedException`):
`dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution"`
```
Failed!  - Failed:    26, Passed:     1, Skipped:     0, Total:    27
```
All 26 failures were `System.NotImplementedException` (counted). Expected: no behaviour existed. The one pass was
`IdGeneratorTests` (`GuidV7IdGenerator` is a one-liner written with the type declarations).

GREEN:
```
dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution"
Passed!  - Failed:     0, Passed:    27, Skipped:     0, Total:    27
```
Then a harness test (`Harness_loads_fixtures_and_lists_why_a_process_cannot_deploy`) was added; it passed first time
(it covers harness code written earlier). Final:
```
dotnet build BpmnEngine.slnx --no-incremental -warnaserror  -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                                 -> Passed!  Failed: 0, Passed: 652, Total: 652
```

## Tests (BasicFlowTests, StateSerializerTests, IdGeneratorTests)
- Brief: `Start_to_end_completes` (verbatim), `Implicit_split_from_start` (also asserts XML-order history),
  `Input_state_is_not_mutated` (see concerns), `Starting_twice_throws`, `State_roundtrips_through_serializer` (R11:
  every field populated, `0.1m`, nested object/array/null; JSON-equal after Serialize → Deserialize → Serialize,
  plus field-by-field checks). `Loop_without_wait_state_raises_incident` not added (R10).
- Added: history element ids / timestamps / final effect; business key + variables; conditional flows taken
  selectively; `NoOutgoingFlowTaken` incident (record, token wait, history stops at activation); `ConditionError`
  for type error, missing variable and non-boolean value, with no partial split; `InstanceNotActive`; named
  (timer) start event; `UnknownStartEvent` for unknown id / end event / sub-process start / timer-only process;
  loop guard at exactly 1000 entries (completes) and at 1002 (start event with 1001 end events: incidents on
  `e1000` and the queued `e1001`, 1000 activations kept, no `InstanceEnded`) — this tests the guard with Task 6
  elements only; camelCase / string enums / data keys kept; incomplete JSON rejected; `DeepClone` equality and
  independence; GUID v7 version / clock order / timestamp bits; harness fixture loading and error listing.

## Files changed
Created: `src/Engine.Core/Execution/{InstanceState,InstanceStateSerializer,Commands,Effects,ExecutionResult,
ExecutionException,IIdGenerator,ProcessExecutor,RunContext}.cs`, `src/Engine.Core/Execution/Behaviors/
{IFlowNodeBehavior,StartEventBehavior,EndEventBehavior}.cs`, `tests/Engine.Core.Tests/Harness/EngineHarness.cs`,
`tests/Engine.Core.Tests/Execution/{BasicFlowTests,StateSerializerTests,IdGeneratorTests}.cs`. Nothing modified.

## Self-review findings
- Checked: no `DateTime.Now`/`UtcNow` in core; time only via `TimeProvider`, ids via `IIdGenerator`; one `Now` per
  command; one `DeepClone` per command; behaviors stateless singletons; no LINQ in the run loop; the `Leave` flow
  buffer is reused; command variables are deep-cloned (asserted: the command's object keeps no parent and two
  starts from one command share nothing).
- `LeaveVia` requires at least one flow (callers guarantee it); not guarded beyond the index access.
- `IncidentCodes` lives in `InstanceState.cs` (no file for it in the brief's list); `RunContext` replaces the
  brief's `ExecutionContext.cs` per R12; `IdGeneratorTests.cs` is an extra test file.
- `InstanceStarted` / `InstanceEnded` history entries carry `ElementId = null`, `Data = null` (the instance-level
  facts are in the state and in `InstanceEnded`).

## Concerns
- **`Input_state_is_not_mutated` is weaker than the brief's wording.** "Execute the same state twice" needs a
  non-start command that advances a state; Task 6 has none (they all reach `NotSupportedException`). The test
  asserts what Task 6 can: two starts from one command share no JSON nodes with each other or the command, and a
  refused command leaves the given state byte-identical. Suggest Task 7 add the real variant (e.g. complete the
  same task on the same input state twice from two harness-free executions and compare the input's serialized
  bytes).
- Interim `NotSupportedException`s that later tasks replace: `ProcessExecutor.Apply` (all non-start commands),
  `FlowNodeBehaviors.For` (unregistered node types), terminate end, child scope completion.
- The loop guard raises an incident on every queued token, not only on the one that hit the limit (rationale
  above). If the controller wants only one, the queued tokens would need another way to be resumed.

## Analyzer rules turned off (R4)
None.

---

## Fix report — review round 1 (8 Minor findings)

Commit: `0f6393c refactor(core): executor hooks for leave, incidents and stale commands; stricter harness`

### What changed, per finding
1. **Boundaries on leave (R38).** `RunContext.LeaveVia` is the single leave point: after `ElementCompleted` it emits
   `JobCancelled` for every `BoundaryTimerRef` on the token and clears `Boundaries`. `Leave` calls it only once a
   flow was chosen, so a `Leave` that raises an incident keeps the boundaries. Tests (`RunContextTests`, hand-built
   state): `Leaving_cancels_and_clears_boundary_timers`, `Leave_that_raises_an_incident_keeps_boundary_timers`.
2. **Incident resume phase (R37).** New `public enum IncidentResume { Enter, Leave }`; `IncidentRecord` gained a
   last positional member `IncidentResume ResumeAt`. `RaiseIncident(token, code, message, resumeAt, jobId?)` takes
   it explicitly (no default, so every later caller must decide). `NoOutgoingFlowTaken` / `ConditionError` from
   `Leave` → `Leave`; `LoopLimitExceeded` → `Enter`; documented on `IncidentCodes` and on the enum. Tests: the
   `BasicFlowTests` incident tests assert it; the R11 sample uses `ResumeAt = Leave` (non-default) and the JSON
   test asserts `"resumeAt":"Leave"`.
3. **Removal without scope completion.** `RunContext.RemoveToken` is now public (on the internal class) and never
   completes a scope; `CompleteScopeIfEmpty(scopeInstanceId)` is the explicit check; `Consume` =
   `ElementCompleted` + `RemoveToken` + `CompleteScopeIfEmpty`, and its doc says it completes the scope. Tests:
   `Removing_a_token_does_not_complete_its_scope`, `A_scope_with_tokens_does_not_complete`,
   `A_removed_token_that_is_queued_does_not_enter_its_node` (also covers the queue's removed-token skip).
4. **No clone for stale/unknown commands (R36).** New `Execution/ICommandHandler.cs`: internal
   `ICommandHandler { CommandTarget? Resolve(InstanceState input, EngineCommand); void Apply(RunContext, EngineCommand, CommandTarget); }`
   and `readonly record struct CommandTarget(int TokenIndex)` (`Instance` = -1 for instance-wide commands,
   `TokenIn(state)` picks the token from the copy — `DeepClone` keeps list order). `Execute` checks
   (null / definition key / status), looks the handler up in a `FrozenDictionary<Type, ICommandHandler>` (empty
   now; Tasks 7, 8, 10 add one entry per command), then the internal `Run(definition, state, command, handler)`:
   `Resolve` on the **input** state — throws its `ExecutionException` for an unknown target, returns `null` for a
   stale one → `ExecutionResult(inputState, [])` — and only then `DeepClone`, `Apply`, `Run`. Tests
   (`ExecutorPipelineTests`, with an internal `StandInHandler` through `Run`): stale → same state instance, no
   effects, `Changed == false`; unknown → `IncidentNotFound`, state bytes unchanged; resolved → runs on a copy.
5. **Variables (R38).** `Evaluation` is derived on demand from the current `State.Variables` (cached while the
   object is the same). `RunContext.MergeVariables(incoming, elementId)`: null/empty → nothing; otherwise each
   top-level key set to a `DeepClone` of its value, and `VariablesChanged` history with a separate `DeepClone` of the
   incoming object as `Data`. Nothing in the core reassigns `Variables`. Tests: `Merging_variables_overwrites_top_level_keys_with_copies`,
   `Merging_nothing_records_nothing`, `Conditions_see_the_current_variables`, `Evaluation_follows_a_replaced_variables_object`.
6. **State/definition pairing.** `Execute` throws `ArgumentException` (`ParamName = "state"`) when
   `state.DefinitionKey != definition.Key`, before the status check and the clone. Test:
   `State_of_another_process_is_rejected`.
7. **Harness.** Open jobs carry an insertion sequence; `NextDueTimer` orders by `DueAt`, then sequence. `Execute`
   throws `InvalidOperationException` — before touching any harness state — when a result has `JobScheduled` or
   `JobCancelled` for the job the command consumed. Not exercised by a test yet: no command consumes a job until
   Task 8 and no timers exist until Task 10; both paths run there.
8. **Determinism.** `SequentialIds` moved to its own public file `Harness/SequentialIds.cs`, used by the harness and
   by `Input_state_is_not_mutated`, which also lost `Guid.NewGuid()` (uses `EngineHarness.InstanceId`). The test now
   also runs **the same waiting state twice** through `StandInHandler` (both runs complete; the input keeps its one
   token and its serialized bytes) — the variant the first round could not express.

### TDD evidence
RED 1: new tests before the types → `CS0246: 'CommandTarget' / 'ICommandHandler' could not be found`.
RED 2 (shells: `IncidentResume` field always `Enter`, `MergeVariables` / `CompleteScopeIfEmpty` / `TokenIn` /
`Run` throwing `NotImplementedException`, `RemoveToken` made public, no key check, no boundary cancel):
`dotnet test BpmnEngine.slnx` → `Failed!  - Failed: 17, Passed: 648, Total: 665`. Failures: 8 ×
`NotImplementedException`, 5 × `Assert.Equal` (ResumeAt `Enter` instead of `Leave`, boundaries not cancelled),
`Assert.Same`/`Assert.Empty` (boundaries kept / stale path), 2 × `Assert.Throws` type mismatch (no
`ArgumentException`). All expected.

GREEN:
```
dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Engine.Core.Tests.Execution" -> Passed!  Failed: 0, Passed: 41, Total: 41
dotnet build BpmnEngine.slnx --no-incremental -warnaserror                          -> 0 Warning(s) 0 Error(s)
dotnet test BpmnEngine.slnx                                                          -> Passed!  Failed: 0, Passed: 665, Total: 665
```

### Files
Modified: `src/Engine.Core/Execution/{InstanceState,ProcessExecutor,RunContext}.cs`,
`tests/Engine.Core.Tests/Execution/{BasicFlowTests,StateSerializerTests}.cs`, `tests/Engine.Core.Tests/Harness/EngineHarness.cs`.
Created: `src/Engine.Core/Execution/ICommandHandler.cs`, `tests/Engine.Core.Tests/Execution/{RunContextTests,ExecutorPipelineTests}.cs`,
`tests/Engine.Core.Tests/Harness/SequentialIds.cs`.

### Notes for later tasks
- `IncidentRecord`'s positional shape changed (7th member `ResumeAt`); the plan's 6-member signature is superseded by R37.
- `StartInstance` still sets the initial variables directly (a new state, no `VariablesChanged` history), not through `MergeVariables`.
- Analyzer rules turned off: none. Disputed findings: none.
