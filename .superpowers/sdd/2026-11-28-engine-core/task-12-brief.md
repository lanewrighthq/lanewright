### Task 12: bpmn-js uçtan uca senaryolar

**Files:**
- Create: `tests/Engine.Core.Tests/Fixtures/bpmnjs-purchase-order.bpmn`
- Test: `tests/Engine.Core.Tests/Scenarios/BpmnJsScenarioTests.cs`

**Interfaces:**
- Consumes: tüm önceki task'ler, `EngineHarness.FromFixture`.

- [ ] **Step 1:** `bpmnjs-purchase-order.bpmn` fixture'ı (bpmndi + 2 lane + `isExecutable="false"`): start → userTask `request` → xor `${amount > 10000}` → (evet) parallel fork → `financeApproval` + `managerApproval` (ikisinde de interrupting boundary `P2D` → **terminate** end `expired`) → join → serviceTask `createPo` (`ext:type="erp.create-po"`) → end; (default) → serviceTask `createPo`.
- [ ] **Step 2: Failing testler**

```csharp
[Fact] public void Leave_request_approved_path() { /* FromFixture("bpmnjs-leave-request.bpmn"); Start(manager=ali) → task assignee ali; Complete(approved=true) → job send-email; CompleteJob → Completed */ }
[Fact] public void Leave_request_rejected_path() { /* approved=false → default → Completed, job yok */ }
[Fact] public void Purchase_small_amount_skips_approvals() { /* amount=500 → doğrudan createPo job */ }
[Fact] public void Purchase_big_amount_needs_both_approvals() { /* amount=20000 → [financeApproval, managerApproval]; ikisi de → createPo */ }
[Fact] public void Purchase_approval_expires_after_two_days() {
    /* amount=20000; CompleteTask("managerApproval") → token join'de bekler;
       Advance(TimeSpan.FromDays(2)) → financeApproval boundary tetiklenir → terminate end "expired":
       AllEffects içinde financeApproval için UserTaskCancelled; Status == Terminated; OpenJobs boş */
}
```

- [ ] **Step 3:** → FAIL (fixture yoksa) / bulunan hataları düzelt. **Step 4:** `dotnet test` → tüm testler PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `test(core): bpmn-js end-to-end scenarios`

---

## Controller rulings (binding; they override the plan text wherever they differ)

- **R1** Task 1 Step 2 (`git init`) is already done: the repo exists and you are on branch `feat/engine-core`. Skip it.
- **R2** Task 1 smoke test: instead of `Assert.True(true)`, assert that `Assembly.Load("Engine.Core")` and `Assembly.Load("Engine.Expressions")` succeed (a real wiring check).
- **R3** Namespaces follow folders: `Engine.Core.Expressions`, `Engine.Core.Timers`, `Engine.Core.Model`, `Engine.Core.Parsing`, `Engine.Core.Execution`, `Engine.Core.Execution.Behaviors`, `Engine.Expressions`; tests `Engine.Core.Tests.<Folder>`.
- **R4** Analyzer friction: a CA/IDE/xUnit rule that conflicts with a plan-mandated signature, shape or assertion may be turned off — for `src/` in the root `.editorconfig` or with a scoped `[SuppressMessage(..., Justification = "...")]`, for tests in `tests/.editorconfig` — each with a one-line justification, and each listed in your report. Test code may change syntax to satisfy the compiler/analyzers (e.g. collection-expression overload ambiguity in `Assert.Equal`) as long as what is asserted stays the same. Never change a plan-mandated public signature to please an analyzer.
- **R5** Plan shorthand fields (`public T X;`, `= v`, `required`) mean properties: model records use `{ get; init; }` (with `required` / defaults as shown); state classes (`InstanceState`, `Token`, `ScopeInstance`) use mutable `{ get; set; }` with collections initialized empty.
- **R6** Start events: the root scope needs ≥ 1 start event, at most one none start, any number of timer starts. `ProcessDefinition.NoneStartEventId` is `string?` (null for timer-only processes); `StartInstance` without `StartEventId` on such a definition throws `ExecutionException(UnknownStartEvent)`. Sub-process: exactly one none start, no timer start. `MissingStartEvent` = root with zero start events, or a sub-process without a none start; `MultipleNoneStartEvents` = more than one none start in one scope.
- **R7** At `definitions` level only `process` elements are interpreted; everything else (collaboration / participant / messageFlow, bpmndi, message / signal / error definitions) is ignored. Inside process / subProcess: the plan's ignore list is ignored; any other element in the BPMN model namespace → `UnsupportedElement`; elements in foreign namespaces are ignored.
- **R8** Task 4 adds `tests/Engine.Core.Tests/Harness/Fixtures.cs`: `public static class Fixtures { public static string Read(string fileName); }` reading `Fixtures/{fileName}` from the test output directory. Task 6's `EngineHarness.FromFixture` uses it.
- **R9** Task 6's "Aktivite olmayan düğümden ayrılış" is a typo: the generic `Leave` rule (follow every outgoing flow whose condition is absent or true; none taken → incident `NoOutgoingFlowTaken`; condition evaluation error → incident `ConditionError`) applies to every node except exclusive and parallel gateways, which get their own selection in Task 9.
- **R10** `Loop_without_wait_state_raises_incident` belongs to Task 9 (it needs exclusive gateways), not Task 6. Task 6 still implements `MaxNodeEntriesPerCommand` and the `LoopLimitExceeded` incident path.
- **R11** Task 6 `State_roundtrips_through_serializer`: build an `InstanceState` by hand with every field populated (a token with Wait / WaitRefId / ArrivedViaFlowId / Boundaries, a child scope with ParentTokenId, an incident, a JoinArrivals entry, nested variables including `0.1`) and assert it is JSON-equal after Serialize → Deserialize.
- **R12** The internal `ExecutionContext` is named `RunContext` (file `Execution/RunContext.cs`; `IFlowNodeBehavior.Enter(RunContext ctx, Token token)`) so it does not shadow `System.Threading.ExecutionContext`.
- **R13** RunContext advances tokens through a FIFO work queue; tokens created by a split are enqueued in the node's XML outgoing-flow order.
- **R14** Consuming a token at an end event emits `ElementCompleted` for that end event.
- **R15** The job named by `CompleteJob` / `FailJob` / `FireTimer` is consumed by the caller: the runtime deletes its row; `EngineHarness` removes it from `OpenJobs` after any successful Execute of those commands (stale or not). The executor emits effects only for other jobs (new ones, or `JobCancelled` for cancelled ones).
- **R16** One `CancelToken(token)` routine in RunContext handles all cancellation: created in Task 7 (user tasks), extended in Task 8 (jobs, incidents), Task 10 (timers, boundary jobs), Task 11 (sub-process → recursive child scopes). CancelInstance, interrupting boundaries and terminate end all use it.
- **R17** State JSON (STJ source generation): camelCase, enums as strings (`UseStringEnumConverter = true`).
- **R18** Task 12 purchase scenarios pass `amount` at Start and complete `request` with no variables before the asserted step.
- **R19** Temporary target framework: the .NET 10 SDK is not installed (highest is 9.0.203). Use `global.json` `{"sdk":{"version":"9.0.203","rollForward":"latestFeature"}}` and `TargetFramework=net9.0`; everything else stays as written. Use no .NET 10- or C# 14-only APIs. The controller retargets to `net10.0` in a separate commit once the SDK is installed.
- **R23** One strict ISO 8601 date-time parser for the whole engine: `Engine.Core.Timers.IsoDateTime.TryParse` (done in Task 3), used by `TimerSpec` and the expression `date()` function.
- **R24** The BPMN parser trims leading/trailing whitespace of timer element text (`timeDuration` / `timeDate` / `timeCycle`), `conditionExpression` text and `ext:*` attribute values before handing them to `TimerSpec` / `ValueTemplate` / the compiler (bpmn-js may pretty-print element text).
- **R25** A timer cycle interval must be at least `TimerSpec.MinimumCycleInterval` (1 s) — done in Task 3.
- **R26** `ValueTemplate` syntax-error `Position` is the index in the raw value (done in Task 3); deploy errors (`InvalidExpression`) can report it next to the raw attribute.
- **R27** A `default` attribute on any element other than an exclusive gateway is reported by the parser (Task 4) as `InvalidDefaultFlow` (phase 1 supports default flows only on exclusive gateways).
- **R28** `ParseErrorCodes` also contains Task 4's `MissingId` and `InvalidAttribute` codes.
- **R29** `BpmnParser.MaxElementDepth = 256`: deeper documents are rejected as `InvalidXml` while reading (Task 4).
- **R30** Whitespace anywhere in `id` / `sourceRef` / `targetRef` / `attachedToRef` / `default` → `InvalidAttribute` (Task 4).
- **R31** `InvalidExpression` positions refer to the raw attribute value / element text (Task 4).
- **R32** `MissingId` errors carry the enclosing container id in `ElementId`; element children inside condition or timer text → `InvalidExpression` / `InvalidTimer` (Task 4).
- **R33** A sequence flow targeting a start or boundary event, or sourced at an end event → `InvalidFlowConnection` on the flow (Task 5).
- **R34** When the loop guard trips, every token still in the work queue gets its own `LoopLimitExceeded` incident; waiting tokens are untouched (Task 6).
- **R35** (process) Tasks run in two persistent sessions ("Plan 1 · uygulayıcı" / "Plan 1 · inceleyici") re-tasked by the controller.
- **R36** Every command resolves its target on the input state before cloning: unknown → its `ExecutionException` before any clone; stale (already-consumed job, timer of a finished activity, …) → `ExecutionResult(inputState, [])` (Task 6 pattern; Tasks 7, 8, 10 plug in).
- **R37** `IncidentRecord.ResumeAt` (`Enter` | `Leave`): `RetryIncident` re-runs `Leave` for Leave-phase incidents (`NoOutgoingFlowTaken`, `ConditionError` raised by Leave) and re-enters the node otherwise (Task 6 field; Task 8 uses it).
- **R38** Handlers change variables only through RunContext's merge helper (values deep-cloned, `VariablesChanged` history); a token leaves its node only through `LeaveVia`, which cancels and clears its boundary timers once a flow was taken (Task 6).
- **R39** `CompleteJob` / `FailJob` / `FireTimer` against an ended instance are stale → `ExecutionResult(inputState, [])`; user-facing commands on an ended instance still throw `InstanceNotActive` (Task 8).
- **R40** Boundary timers are scheduled on activity entry idempotently: an Enter-phase retry (R37) of a token that still holds `Boundaries` must not schedule them a second time (Task 10).
- **R41** Join history pairs per token: the token whose arrival fires the join continues out (its `LeaveVia` writes `ElementCompleted`); every other token the firing consumes gets `ElementCompleted(join)`; no separate merged token (Task 9 behaviour, changed in Task 10).
- **R42** On activity entry, resolve every boundary timer occurrence first; a `TimerError` raises the incident on the activity token (`ResumeAt = Enter`) and creates no task/job; only then create the task/job and schedule the boundary jobs (idempotent, R40).
- **R43** `Token.BoundariesScheduled`: boundary timers are scheduled once per activity instance; Enter-phase retries skip scheduling while it is set; `LeaveVia` clears it (Task 10).
- **R44** `BoundaryTimerRef` also carries `DueAt` and `Interval` for cycle rescheduling (Task 10).
- **R45** `EngineHarness.ActiveElementIds` lists every token, including a parent token waiting on its sub-process (Task 11).
- **R46** A terminate end records its own `ElementCompleted` before the `ElementCancelled` of the tokens it terminates (Task 11).

## Task 12 notes from the controller
- Tasks 1–11 are committed; this task only adds fixtures and scenario tests (and fixes any core bug a scenario exposes — report each such fix separately, with its own failing test first).
- The purchase-order fixture must look like real bpmn-js output (as Task 4's leave-request fixture does): `bpmn:` prefixes, `bpmndi` shapes and edges for every element, two lanes, `isExecutable="false"`, `xmlns:ext="urn:bpmn-engine:ext:1.0"`. The `expired` end is a **terminate** end; both approval tasks have an interrupting `P2D` boundary to it.
- R18 (amount at Start, `request` completed with no variables), R45 (ActiveElementIds lists waiting sub-process tokens).
- Write each scenario test with exact assertions (`ActiveElementIds`, open tasks/jobs, `Status`, the key effects) — no comment-only stubs.
- **Also in this task (Task 11 review Minor):** add a `SubProcessTests` test where sub-process `sp` holds `a → terminate` and a running nested sub-process `nested` with a user task; completing `a` cancels the nested task and scope, `sp` completes and `after` becomes active.
