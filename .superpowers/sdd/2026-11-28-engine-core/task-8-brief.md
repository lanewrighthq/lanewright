### Task 8: Service task, job'lar, incident ve retry

**Files:**
- Create: `src/Engine.Core/Execution/Behaviors/ServiceTaskBehavior.cs`
- Modify: `ProcessExecutor.cs` (`CompleteJob`, `FailJob`, `RetryIncident`)
- Test: `tests/Engine.Core.Tests/Execution/ServiceTaskTests.cs`

**Interfaces:**
- Consumes: Task 6.
- Kurallar: giriş → `JobScheduled(Kind=Service, DueAt=Now, HandlerType, Retries)`, token `Wait=Job`. `CompleteJob` → değişken birleştir, `Leave`. Bilinmeyen/bayat `JobId` için `CompleteJob`/`FailJob` → **efektsiz, aynı state** (hata değil; job'lar en az bir kez teslim edilir). `FailJob` → `IncidentRecord` + `IncidentRaised(Code="JobFailed", JobId)`, token `Wait=Incident`. `RetryIncident` → incident silinir, `IncidentResolved`, token'ın düğümüne yeniden girilir (service task için yeni job; gateway/assignment incident'leri için koşul yeniden değerlendirilir). Bilinmeyen incident → `IncidentNotFound`.

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public void Schedules_job_and_waits() { /* JobScheduled Kind=Service, HandlerType="send-email", Retries=3, DueAt == h.Time.GetUtcNow() */ }
[Fact] public void Custom_retries_from_attribute() { /* ext:retries="5" → Retries==5 */ }
[Fact] public void Complete_job_continues_with_variables() { /* CompleteJob("svc", {sent:true}) → Completed, sent==true */ }
[Fact] public void Duplicate_complete_job_is_noop() {
    /* CompleteJob iki kez aynı JobId ile (Execute(new CompleteJob(id,null))) → ikinci sonuç Changed==false, State aynı içerik */
}
[Fact] public void Fail_job_raises_incident_and_retry_reschedules() {
    var h = EngineHarness.FromProcessBody(SvcBody); h.Start();
    h.FailJob("svc", "smtp down");
    var inc = h.OpenIncidents.Single(); Assert.Equal("JobFailed", inc.Code);
    Assert.Empty(h.OpenJobs);
    h.RetryIncident("svc");
    Assert.Empty(h.OpenIncidents); Assert.Single(h.OpenJobs);
    h.CompleteJob("svc"); Assert.Equal(InstanceStatus.Completed, h.Status);
}
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): service task jobs, incidents and retry`

---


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

## Task 8 notes from the controller
- Build on the hooks: R36 (resolve the job / incident on the input state before cloning — a stale or unknown `JobId` for `CompleteJob` / `FailJob` → `ExecutionResult(inputState, [])`; unknown incident → `IncidentNotFound` before the clone), R15 (the command's own job is consumed by the caller; the harness now fails the test if a result has `JobScheduled` / `JobCancelled` for it — this is its first real exercise), R37 (`RetryIncident` re-runs `Leave` for `ResumeAt = Leave`, re-enters the node for `ResumeAt = Enter`; `JobFailed` resumes at `Enter`, i.e. a new job), R38.
- Extend the single `CancelToken` (R16) for jobs and incidents: a waiting service-task token → `JobCancelled`; a token with an open incident → the `IncidentRecord` is removed and `IncidentResolved` emitted. A token whose incident is `LoopLimitExceeded` never activated its element, so cancelling it emits no `ElementCancelled` (Task 7 review Minor 1). Extend `Cancel_removes_a_token_that_has_an_incident` to assert `IncidentResolved` and an empty `State.Incidents`.
- Task 7 review Minor 2: `Unknown_task_on_active_instance_throws_TaskNotFound` uses a fixed GUID instead of `Guid.NewGuid()`.
