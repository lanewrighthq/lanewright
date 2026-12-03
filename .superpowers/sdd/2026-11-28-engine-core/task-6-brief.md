### Task 6: Yürütme durumu, komutlar/efektler, executor çekirdeği ve test harness

**Files:**
- Create: `src/Engine.Core/Execution/{InstanceState,InstanceStateSerializer,Commands,Effects,ExecutionResult,ExecutionException,IIdGenerator,ProcessExecutor,ExecutionContext}.cs`
- Create: `src/Engine.Core/Execution/Behaviors/{IFlowNodeBehavior,StartEventBehavior,EndEventBehavior}.cs`
- Create: `tests/Engine.Core.Tests/Harness/EngineHarness.cs`
- Test: `tests/Engine.Core.Tests/Execution/BasicFlowTests.cs`, `tests/Engine.Core.Tests/Execution/StateSerializerTests.cs`

**Interfaces:**
- Consumes: Task 4 model.
- Produces:
  ```csharp
  public enum InstanceStatus { Active, Completed, Terminated, Cancelled }
  public enum WaitKind { None, UserTask, Job, Timer, SubProcess, Join, Incident }
  public sealed class Token { Guid Id; string ElementId; Guid ScopeInstanceId; string? ArrivedViaFlowId;
                              WaitKind Wait; Guid? WaitRefId; List<BoundaryTimerRef> Boundaries; }
  public sealed record BoundaryTimerRef(Guid JobId, string BoundaryId, int? RemainingRepetitions);
  public sealed class ScopeInstance { Guid Id; string? ElementId /*null=kök*/; Guid? ParentTokenId; }
  public sealed record IncidentRecord(Guid Id, Guid TokenId, string ElementId, Guid? JobId, string Code, string Message);
  public sealed class InstanceState {
      Guid InstanceId; string DefinitionKey; string? BusinessKey; InstanceStatus Status;
      JsonObject Variables; List<ScopeInstance> Scopes; List<Token> Tokens; List<IncidentRecord> Incidents;
      Dictionary<string, Dictionary<string, int>> JoinArrivals; // anahtar: $"{scopeInstanceId:N}/{gatewayId}" → flowId → sayı
      public InstanceState DeepClone();
  }
  public static class InstanceStateSerializer { byte[] Serialize(InstanceState s); InstanceState Deserialize(ReadOnlySpan<byte> utf8); } // STJ source-gen, camelCase
  public interface IIdGenerator { Guid NewId(); }
  public sealed class GuidV7IdGenerator(TimeProvider time) : IIdGenerator; // Guid.CreateVersion7(time.GetUtcNow())

  public abstract record EngineCommand;
  public sealed record StartInstance(Guid InstanceId, string? BusinessKey, JsonObject? Variables, string? StartEventId = null) : EngineCommand;
  public sealed record CompleteUserTask(Guid TaskId, JsonObject? Variables, string CompletedBy) : EngineCommand;
  public sealed record CompleteJob(Guid JobId, JsonObject? Variables) : EngineCommand;
  public sealed record FailJob(Guid JobId, string ErrorMessage) : EngineCommand;   // runtime, retry'lar bitince gönderir
  public sealed record FireTimer(Guid JobId) : EngineCommand;
  public sealed record RetryIncident(Guid IncidentId) : EngineCommand;
  public sealed record SetVariables(JsonObject Variables) : EngineCommand;
  public sealed record CancelInstance(string Reason) : EngineCommand;

  public abstract record EngineEffect;
  public sealed record UserTaskCreated(Guid TaskId, Guid TokenId, string ElementId, string? Assignee, IReadOnlyList<string> CandidateGroups, string? FormKey, DateTimeOffset CreatedAt) : EngineEffect;
  public sealed record UserTaskCompleted(Guid TaskId, string CompletedBy) : EngineEffect;
  public sealed record UserTaskCancelled(Guid TaskId) : EngineEffect;
  public enum JobKind { Service, Timer }
  public sealed record JobScheduled(Guid JobId, JobKind Kind, string ElementId, DateTimeOffset DueAt, string? HandlerType, int Retries) : EngineEffect;
  public sealed record JobCancelled(Guid JobId) : EngineEffect;
  public sealed record IncidentRaised(Guid IncidentId, string ElementId, Guid? JobId, string Code, string Message) : EngineEffect;
  public sealed record IncidentResolved(Guid IncidentId) : EngineEffect;
  public enum HistoryKind { InstanceStarted, ElementActivated, ElementCompleted, ElementCancelled, VariablesChanged, InstanceEnded }
  public sealed record HistoryRecorded(HistoryKind Kind, string? ElementId, DateTimeOffset At, JsonObject? Data) : EngineEffect;
  public sealed record InstanceEnded(InstanceStatus FinalStatus, DateTimeOffset At) : EngineEffect;

  public sealed record ExecutionResult(InstanceState State, IReadOnlyList<EngineEffect> Effects) { public bool Changed => Effects.Count > 0; }
  public enum ExecutionErrorCode { InstanceNotActive, InstanceAlreadyStarted, TaskNotFound, IncidentNotFound, UnknownStartEvent }
  public sealed class ExecutionException(ExecutionErrorCode code, string message) : Exception(message) { public ExecutionErrorCode Code { get; } = code; }

  public sealed class ProcessExecutor(TimeProvider time, IIdGenerator ids) {
      public const int MaxNodeEntriesPerCommand = 1000;
      public ExecutionResult Execute(ProcessDefinition definition, InstanceState? state, EngineCommand command);
  }
  internal interface IFlowNodeBehavior { void Enter(ExecutionContext ctx, Token token); }
  ```
- `ExecutionContext` (internal): definition, kopya state, efekt listesi, `Now`, `Evaluation` (`EvaluationContext`), `Leave(Token)` (çıkış akışlarını izler), `Raise incident(token, code, message)`, scope tamamlama, sayaç.
- Produces (test) `EngineHarness`:
  ```csharp
  static EngineHarness FromProcessBody(string body); static EngineHarness FromFixture(string file); // geçersizse hataları listeleyerek fırlatır
  FakeTimeProvider Time; InstanceState State; ExecutionResult Last; IReadOnlyList<EngineEffect> AllEffects;
  ExecutionResult Start(JsonObject? vars = null, string? startEventId = null);
  ExecutionResult CompleteTask(string elementId, JsonObject? vars = null, string by = "user");
  ExecutionResult CompleteJob(string elementId, JsonObject? vars = null); ExecutionResult FailJob(string elementId, string msg = "boom");
  void Advance(TimeSpan by);  // saati ilerletir, vakti gelen timer job'larını DueAt sırasıyla FireTimer'lar
  ExecutionResult RetryIncident(string elementId); ExecutionResult SetVariables(JsonObject v); ExecutionResult Cancel();
  ExecutionResult Execute(EngineCommand cmd);
  IReadOnlyList<string> ActiveElementIds;  // token'ların ElementId'leri, sıralı
  UserTaskCreated SingleOpenTask(string elementId); IReadOnlyCollection<UserTaskCreated> OpenTasks; IReadOnlyCollection<JobScheduled> OpenJobs;
  IReadOnlyList<IncidentRaised> OpenIncidents; InstanceStatus Status;
  ```
  Harness efektleri uygulayarak açık task/job/incident kümelerini tutar (Created/Scheduled ekler; Completed/Cancelled/Resolved siler).

**Yürütme kuralları (bu task):**
- `Execute` girdi `state`'i değiştirmez (`DeepClone`). `StartInstance` için `state` null olmalı (değilse `InstanceAlreadyStarted`); diğer komutlarda `Status != Active` → `InstanceNotActive`.
- Start: kök `ScopeInstance` + `StartEventId ?? NoneStartEventId`'de token; `InstanceStarted` history.
- Aktivite olmayan düğümden ayrılış (`Leave`): koşulu olmayan veya true olan tüm çıkışlardan token (birden fazla = örtük paralel bölme). Hiçbiri seçilmezse incident `NoOutgoingFlowTaken`. Koşul değerlendirme hatası → incident `ConditionError`.
- None end: token silinir. Kapsamda token kalmazsa kapsam tamamlanır; kök tamamlanırsa `Status=Completed`, `InstanceEnded(Completed)`, `InstanceEnded` history.
- Her düğüm girişi `ElementActivated`, her ayrılış `ElementCompleted` history yazar.
- Komut başına düğüm girişi `MaxNodeEntriesPerCommand`'i aşarsa o token'da incident `LoopLimitExceeded`, yürütme durur, state yine de döner (kısmi ilerleme kaydedilir).

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public void Start_to_end_completes() {
    var h = EngineHarness.FromProcessBody("""<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""");
    var r = h.Start();
    Assert.Equal(InstanceStatus.Completed, h.Status);
    Assert.Contains(r.Effects, e => e is InstanceEnded { FinalStatus: InstanceStatus.Completed });
    Assert.Equal([HistoryKind.InstanceStarted, HistoryKind.ElementActivated, HistoryKind.ElementCompleted, HistoryKind.ElementActivated, HistoryKind.ElementCompleted, HistoryKind.InstanceEnded],
                 r.Effects.OfType<HistoryRecorded>().Select(x => x.Kind));
}
[Fact] public void Implicit_split_from_start() { /* s → e1, s → e2 → Completed, iki ElementActivated end */ }
[Fact] public void Input_state_is_not_mutated() { /* aynı state ile Execute iki kez → ilk state'in Tokens sayısı değişmez */ }
[Fact] public void Starting_twice_throws() => /* Execute(def, existingState, StartInstance) → ExecutionException InstanceAlreadyStarted */;
[Fact] public void Loop_without_wait_state_raises_incident() {
    var h = EngineHarness.FromProcessBody("""
      <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="x"/>
      <exclusiveGateway id="x"/><sequenceFlow id="f1" sourceRef="x" targetRef="x2"/>
      <exclusiveGateway id="x2"/><sequenceFlow id="f2" sourceRef="x2" targetRef="x"/>""");  // validator: x2 çıkışı var, geçerli
    h.Start();
    Assert.Equal("LoopLimitExceeded", h.OpenIncidents.Single().Code);
    Assert.Equal(InstanceStatus.Active, h.Status);
}
[Fact] public void State_roundtrips_through_serializer() { /* user task'te bekleyen state → Serialize → Deserialize → aynı token/variables (JSON eşitliği) */ }
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement (behavior'lar `Dictionary<Type, IFlowNodeBehavior>` ile seçilir). **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): execution state, commands, effects and executor core`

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

## Task 6 notes from the controller
- Tasks 1–5 are committed: read `src/Engine.Core/Model/` (`ProcessDefinition` with nullable `NoneStartEventId`, `BoundariesOf`, `NodesInScope`, node records), `src/Engine.Core/Expressions/` and `src/Engine.Core/Timers/` before designing the executor. Parse fixtures with `new BpmnParser(new ExpressionCompiler())`.
- JSON ownership: a `JsonNode` can have only one parent. Values merged from a command into `InstanceState.Variables` (and anything copied between trees) must be `DeepClone()`d — also any `JsonObject`/`JsonArray` returned by `ICompiledExpression.Evaluate`, which returns the context's own nodes.
- Incidents come from `ExpressionEvaluationException` only (condition, assignment, timer value errors). Any other exception is a bug and must propagate, not be swallowed into an incident.
- Performance matters (the runtime will run ~4000 commands/s): `DeepClone` the state once per command, keep behaviors stateless and allocated once, use the STJ source-generated context for (de)serialization, avoid LINQ-heavy hot loops over all tokens per step where a dictionary/index fits.
- R10: `Loop_without_wait_state_raises_incident` is Task 9's test — do not add it here; still implement `MaxNodeEntriesPerCommand` and `LoopLimitExceeded`. R11 governs the serializer round-trip test.
