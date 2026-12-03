### Task 4: Süreç modeli, moddle sözleşmesi ve BPMN parser

**Files:**
- Create: `modeler/ext-moddle.json`
- Create: `src/Engine.Core/Model/{ProcessDefinition,FlowNodes,SequenceFlow}.cs`, `src/Engine.Core/Parsing/{BpmnParser,ParseResult}.cs`
- Create: `tests/Engine.Core.Tests/Harness/BpmnXml.cs`, `tests/Engine.Core.Tests/Fixtures/bpmnjs-leave-request.bpmn`
- Test: `tests/Engine.Core.Tests/Parsing/BpmnParserTests.cs`

**Interfaces:**
- Consumes: Task 2–3 (`IExpressionCompiler`, `ValueTemplate`, `TimerSpec`).
- Produces:
  ```csharp
  public sealed class ProcessDefinition {
      public string Key { get; }                 // <process id>
      public string? Name { get; }
      public IReadOnlyDictionary<string, FlowNode> Nodes { get; }        // tüm kapsamlar düz
      public IReadOnlyDictionary<string, SequenceFlow> Flows { get; }
      public string NoneStartEventId { get; }    // kök kapsamdaki none start
      public IReadOnlyList<StartEvent> TimerStartEvents { get; }
      public IReadOnlyList<BoundaryTimerEvent> BoundariesOf(string activityId);
      public IReadOnlyList<FlowNode> NodesInScope(string? scopeId);  // null = kök
  }
  public abstract record FlowNode(string Id, string? Name, string? ScopeId) {
      public IReadOnlyList<string> Incoming { get; init; } = [];    // flow id'leri, XML sırasıyla
      public IReadOnlyList<string> Outgoing { get; init; } = [];
  }
  public sealed record StartEvent(...) : FlowNode   { public TimerSpec? Timer { get; init; } }
  public sealed record EndEvent(...) : FlowNode     { public bool IsTerminate { get; init; } }
  public sealed record UserTask(...) : FlowNode     { public ValueTemplate? Assignee; public ValueTemplate? CandidateGroups; public string? FormKey; }
  public sealed record ServiceTask(...) : FlowNode  { public required string HandlerType; public int Retries = 3; }
  public sealed record ExclusiveGateway(...) : FlowNode { public string? DefaultFlowId; }
  public sealed record ParallelGateway(...) : FlowNode;
  public sealed record IntermediateTimerCatchEvent(...) : FlowNode { public required TimerSpec Timer; }
  public sealed record BoundaryTimerEvent(...) : FlowNode { public required string AttachedToId; public bool CancelActivity = true; public required TimerSpec Timer; }
  public sealed record SubProcess(...) : FlowNode { public required string StartEventId; }
  public sealed record SequenceFlow(string Id, string SourceId, string TargetId, ICompiledExpression? Condition);
  public sealed record ParseError(string? ElementId, string Code, string Message);
  public sealed record ParseResult(ProcessDefinition? Definition, IReadOnlyList<ParseError> Errors) { public bool Success => Definition is not null; }
  public sealed class BpmnParser(IExpressionCompiler compiler) { public ParseResult Parse(string xml); }
  ```
- Produces (test): `BpmnXml.Wrap(string processBody, string processId = "p") : string` — `definitions` + `process` elemanlarını BPMN ve `ext` namespace'leriyle sarar.

**Eşleme kuralları:**
- `ext:assignee`, `ext:candidateGroups`, `ext:formKey` → userTask; `ext:type` (zorunlu), `ext:retries` (int, varsayılan 3) → serviceTask. Öznitelik olarak okunur.
- `timerEventDefinition` içindeki `timeDuration` / `timeDate` / `timeCycle` metni → `TimerSpec`.
- `conditionExpression` metni (xsi:type yok sayılır) → derlenmiş ifade; metin `${...}` ile sarılıysa içi derlenir.
- `boundaryEvent` için `cancelActivity` yoksa `true`.
- Süreç seçimi: tek `process` varsa o (bpmn-js varsayılanı `isExecutable="false"` — kabul edilir). Birden fazlaysa `isExecutable="true"` olan tam bir tane olmalı.
- Yok sayılanlar: `bpmndi:*`, `documentation`, `laneSet`, `textAnnotation`, `association`, `group`, `extensionElements`, `collaboration`/`participant`/`messageFlow` dışındaki `definitions` çocukları da yok sayılır.

- [ ] **Step 1:** `modeler/ext-moddle.json` yaz: `{"name":"Ext","uri":"urn:bpmn-engine:ext:1.0","prefix":"ext","xml":{"tagAlias":"lowerCase"},"types":[...]}` — `UserTaskProps` (extends `bpmn:UserTask`; `assignee`, `candidateGroups`, `formKey` isAttr String) ve `ServiceTaskProps` (extends `bpmn:ServiceTask`; `type` String, `retries` Integer).
- [ ] **Step 2:** Fixture: bpmn-js'te çizilmiş gibi tam bir `bpmnjs-leave-request.bpmn` (bpmndi, laneSet, `isExecutable="false"`, `xmlns:ext="urn:bpmn-engine:ext:1.0"`): start → userTask `managerApproval` (`ext:assignee="${manager}"`) → xor `approved?` (default → end `rejected`; `${approved == true}` → serviceTask `notify` `ext:type="send-email"`) → end `done`.
- [ ] **Step 3: Failing testler**

```csharp
[Fact] public void Parses_bpmnjs_fixture() {
    var r = Parser.Parse(Fixture("bpmnjs-leave-request.bpmn"));
    Assert.True(r.Success, string.Join("\n", r.Errors));
    var d = r.Definition!;
    Assert.IsType<UserTask>(d.Nodes["managerApproval"]);
    Assert.True(((UserTask)d.Nodes["managerApproval"]).Assignee!.IsExpression);
    Assert.Equal("send-email", ((ServiceTask)d.Nodes["notify"]).HandlerType);
    Assert.NotNull(((ExclusiveGateway)d.Nodes["approved"]).DefaultFlowId);
}
[Fact] public void Boundary_defaults_to_interrupting() { /* boundaryEvent cancelActivity yok → CancelActivity == true; BoundariesOf("t") tek eleman */ }
[Fact] public void Subprocess_nodes_have_scope() { /* subProcess "sp" içindeki task'in ScopeId == "sp"; SubProcess.StartEventId doğru */ }
[Fact] public void Timer_start_event_listed() { /* timer start + none start → TimerStartEvents.Count == 1, NoneStartEventId set */ }
[Fact] public void Picks_single_executable_process_in_collaboration() { /* 2 process, biri isExecutable=true → Key o */ }
[Fact] public void Incoming_outgoing_keep_xml_order() { /* xor'un Outgoing listesi XML'deki sequenceFlow sırasıyla */ }
```

- [ ] **Step 4:** → FAIL. **Step 5:** Implement (`XDocument.Parse`, `LoadOptions.None`; `DtdProcessing.Prohibit` olan `XmlReader` üzerinden — XXE kapalı). **Step 6:** → PASS.
- [ ] **Step 7:** Commit: `feat(core): process model, ext moddle contract and BPMN parser`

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

## Task 4 notes from the controller
- Tasks 1–3 are committed. Use their types: `IExpressionCompiler` / `ICompiledExpression` / `ExpressionSyntaxException` (`Engine.Core.Expressions`), `ExpressionCompiler` (`Engine.Expressions`, tests only), `ValueTemplate.Parse(raw, compiler)`, `TimerSpec.Create(kind, raw, compiler)` (throws `FormatException` for invalid literals) and `TimerKind` (`Engine.Core.Timers`).
- R24 applies here: trim timer text, condition text and `ext:*` attribute values.
- Task 5 (next) adds `DefinitionValidator` and the error-code table; in this task the parser builds the model for valid input and the happy-path tests. Keep the parser structured so Task 5 can collect errors without a rewrite (e.g. parsing never throws for bad BPMN content; it can record problems).
- The bpmn-js fixture must look like real bpmn-js output: `bpmn:` prefixed elements, `bpmndi:BPMNDiagram` with shapes and edges, `isExecutable="false"`, a `laneSet`, `xmlns:ext="urn:bpmn-engine:ext:1.0"`.
