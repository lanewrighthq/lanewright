### Task 3: Değer şablonları ve ISO 8601 timer'lar

**Files:**
- Create: `src/Engine.Core/Expressions/ValueTemplate.cs`, `src/Engine.Core/Timers/IsoDuration.cs`, `src/Engine.Core/Timers/TimerSpec.cs`
- Test: `tests/Engine.Core.Tests/Expressions/ValueTemplateTests.cs`, `tests/Engine.Core.Tests/Timers/TimerSpecTests.cs`

**Interfaces:**
- Consumes: Task 2 `IExpressionCompiler`, `EvaluationContext`.
- Produces:
  ```csharp
  public sealed class ValueTemplate {
      public static ValueTemplate Parse(string raw, IExpressionCompiler compiler); // "${expr}" tamamı ifadeyse derler, değilse literal
      public bool IsExpression { get; }
      public object? Evaluate(EvaluationContext ctx);   // literal → string
      public string? EvaluateString(EvaluationContext ctx);           // null/string kabul; diğer tipler ExpressionEvaluationException
      public IReadOnlyList<string> EvaluateStringList(EvaluationContext ctx); // virgülle ayrılmış string veya JsonArray<string>; boşluklar kırpılır
  }
  public readonly record struct IsoDuration(int Years, int Months, int Days, TimeSpan Time) {
      public static IsoDuration Parse(string s);         // PnYnMnDTnHnMnS, PnW; FormatException
      public DateTimeOffset AddTo(DateTimeOffset start); // takvim aritmetiği: önce yıl/ay, sonra gün, sonra süre
  }
  public enum TimerKind { Duration, Date, Cycle }
  public sealed class TimerSpec {
      public TimerKind Kind { get; }
      public ValueTemplate Value { get; }
      public static TimerSpec Create(TimerKind kind, string raw, IExpressionCompiler compiler); // literal ise burada doğrular → FormatException
      public TimerOccurrence ResolveFirst(EvaluationContext ctx); // Duration: now+d; Date: tarih; Cycle: start(veya now)+d
  }
  public readonly record struct TimerOccurrence(DateTimeOffset DueAt, int? RemainingRepetitions, IsoDuration? Interval);
  // Cycle biçimleri: "R/PT1H" (sonsuz → RemainingRepetitions=null), "R3/PT1H" (3 → ilk tetikleme sonrası 2 kalır),
  // "R3/2026-01-01T00:00:00Z/PT1H". Cron 2. aşamada; tanınmazsa FormatException.
  ```

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public void Literal_template_returns_text() => Assert.Equal("ali", ValueTemplate.Parse("ali", C).EvaluateString(Ctx()));
[Fact] public void Expression_template_reads_variable() => Assert.Equal("veli", ValueTemplate.Parse("${initiator}", C).EvaluateString(Ctx(new() { ["initiator"] = "veli" })));
[Fact] public void Candidate_groups_from_csv() => Assert.Equal(["hr", "it"], ValueTemplate.Parse("hr, it", C).EvaluateStringList(Ctx()));
[Fact] public void Candidate_groups_from_array_var() => Assert.Equal(["a", "b"], ValueTemplate.Parse("${groups}", C).EvaluateStringList(Ctx(new() { ["groups"] = new JsonArray("a", "b") })));
[Fact] public void Non_string_assignee_throws() => Assert.Throws<ExpressionEvaluationException>(() => ValueTemplate.Parse("${n}", C).EvaluateString(Ctx(new() { ["n"] = 5 })));

[Theory]
[InlineData("PT5M", "2026-01-01T00:05:00Z")] [InlineData("P1D", "2026-01-02T00:00:00Z")]
[InlineData("P1M", "2026-02-01T00:00:00Z")] [InlineData("P2W", "2026-01-15T00:00:00Z")]
public void Duration_adds_calendar_aware(string d, string expected) =>
    Assert.Equal(DateTimeOffset.Parse(expected), IsoDuration.Parse(d).AddTo(DateTimeOffset.Parse("2026-01-01T00:00:00Z")));

[Fact] public void Cycle_with_count() {
    var o = TimerSpec.Create(TimerKind.Cycle, "R3/PT1H", C).ResolveFirst(Ctx());
    Assert.Equal(DateTimeOffset.Parse("2026-01-01T01:00:00Z"), o.DueAt); Assert.Equal(2, o.RemainingRepetitions);
}
[Fact] public void Cycle_infinite() => Assert.Null(TimerSpec.Create(TimerKind.Cycle, "R/PT1H", C).ResolveFirst(Ctx()).RemainingRepetitions);
[Fact] public void Duration_from_variable() => Assert.Equal(DateTimeOffset.Parse("2026-01-01T00:10:00Z"),
    TimerSpec.Create(TimerKind.Duration, "${wait}", C).ResolveFirst(Ctx(new() { ["wait"] = "PT10M" })).DueAt);

[Theory] [InlineData("5 minutes")] [InlineData("PT")] [InlineData("0 0 * * *")]
public void Invalid_literal_rejected_at_create(string raw) => Assert.Throws<FormatException>(() => TimerSpec.Create(TimerKind.Duration, raw, C));
```
(`C` = `new ExpressionCompiler()`, `Ctx(vars)` = `new EvaluationContext(vars ?? [], 2026-01-01T00:00Z)`.)

- [ ] **Step 2:** Testleri çalıştır → FAIL.
- [ ] **Step 3:** Implement. İfade şablonundan gelen timer değeri yanlışsa `ResolveFirst` `ExpressionEvaluationException` fırlatır (FormatException'ı sarar) — executor bunu incident'e çevirir.
- [ ] **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): value templates and ISO 8601 timer specs`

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
- **R23** One strict ISO 8601 date-time parser for the whole engine: move the date parsing that Task 2 put in `Engine.Expressions` (`Evaluator`, used by `date()`: shape regex + `TryParseExact`, `AssumeUniversal` when no offset; accepts `yyyy-MM-dd` and `yyyy-MM-ddTHH:mm[:ss[.f{1,7}]]` with optional `Z` or `±HH:mm`) into Core as `public static class IsoDateTime { public static bool TryParse(string? text, out DateTimeOffset value); }` in `src/Engine.Core/Timers/IsoDateTime.cs`. The expression `date()` function and `TimerSpec` (TimerKind.Date values and the start date of `Rn/start/duration` cycles) both use it. Existing `date()` tests must keep passing unchanged; move/add the format tests next to `IsoDateTime`.

## Task 3 notes from the controller
- Task 2 is committed: `IExpressionCompiler`, `ICompiledExpression` (`Source`, `Evaluate(EvaluationContext)`), `EvaluationContext(JsonObject Variables, DateTimeOffset Now)`, `ExpressionSyntaxException(message, position)`, `ExpressionEvaluationException(message)` in `Engine.Core.Expressions`; `ExpressionCompiler` in `Engine.Expressions`. Follow its conventions (tests in `tests/Engine.Core.Tests/<Folder>/`, culture-invariant parsing, no analyzer suppressions so far).
