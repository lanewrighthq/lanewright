### Task 2: İfade dili

**Files:**
- Create: `src/Engine.Core/Expressions/IExpressionCompiler.cs`
- Create: `src/Engine.Expressions/{Lexer,Parser,Ast,Evaluator,ExpressionCompiler}.cs`
- Test: `tests/Engine.Core.Tests/Expressions/ExpressionTests.cs`

**Interfaces:**
- Produces (Core):
  ```csharp
  public interface IExpressionCompiler { ICompiledExpression Compile(string source); } // throws ExpressionSyntaxException
  public interface ICompiledExpression { string Source { get; } object? Evaluate(EvaluationContext ctx); } // throws ExpressionEvaluationException
  public sealed record EvaluationContext(JsonObject Variables, DateTimeOffset Now);
  public abstract class ExpressionException(string message) : Exception(message);
  public sealed class ExpressionSyntaxException(string message, int position) : ExpressionException(message) { public int Position { get; } = position; }
  public sealed class ExpressionEvaluationException(string message) : ExpressionException(message);
  ```
- Produces (Expressions): `public sealed class ExpressionCompiler : IExpressionCompiler`.
- `Evaluate` dönüş tipleri yalnızca: `null`, `bool`, `decimal`, `string`, `DateTimeOffset`, `JsonObject`, `JsonArray`.

**Dil kuralları (sabit):**
- Öncelik (düşükten yükseğe): `||` < `&&` < `== !=` < `< <= > >=` < `+ -` < `* / %` < tekli `! -` < birincil.
- Literaller: sayı (`decimal`, `1`, `1.5`), string (`"..."` veya `'...'`, kaçışlar `\" \' \\ \n`), `true`, `false`, `null`.
- Tanımlayıcılar ve nokta erişimi: `order.amount`; olmayan değişken/alan → `null`.
- `&&`/`||` kısa devre; operandlar `bool` değilse `ExpressionEvaluationException`.
- `==`/`!=` her tipte (null dahil; sayı karşılaştırması decimal değerle). `< > <= >=` yalnızca sayı-sayı, string-string (ordinal), tarih-tarih; aksi halde hata.
- `+`: sayı+sayı veya string+string; `- * / %` yalnızca sayı; sıfıra bölme → hata.
- Fonksiyonlar: `date(string)` → `DateTimeOffset` (ISO 8601, geçersizse hata), `now()` → `ctx.Now`. Bilinmeyen fonksiyon → `ExpressionSyntaxException` (derleme anında).
- JSON sayıları `decimal`'e çevrilir; JSON string'leri string kalır (otomatik tarih çevirisi yok).
- **Sınırlar:** kaynak en fazla 4096 karakter, en fazla 64 iç içe seviye (parantez, tekli operatör, fonksiyon argümanı); aşılırsa derleme anında `ExpressionSyntaxException`. Sebep: özyinelemeli parser/evaluator'da StackOverflow .NET'te yakalanamaz ve tüm süreci düşürür.

- [ ] **Step 1: Failing testler**

```csharp
static object? Eval(string src, JsonObject? vars = null) =>
    new ExpressionCompiler().Compile(src).Evaluate(new(vars ?? [], DateTimeOffset.Parse("2026-01-01T00:00:00Z")));

[Theory]
[InlineData("1 + 2 * 3", 7)] [InlineData("(1 + 2) * 3", 9)] [InlineData("10 % 4", 2)] [InlineData("-2 + 5", 3)]
public void Arithmetic(string src, int expected) => Assert.Equal((decimal)expected, Eval(src));

[Fact] public void Decimal_has_no_float_error() => Assert.Equal(true, Eval("0.1 + 0.2 == 0.3"));
[Fact] public void Json_numbers_are_decimal() => Assert.Equal(true, Eval("amount > 1000", new() { ["amount"] = 1000.01 }));
[Fact] public void Logical_and_string_compare() => Assert.Equal(true, Eval("amount > 1000 && department == \"IT\"", new() { ["amount"] = 1500, ["department"] = "IT" }));
[Fact] public void Member_access() => Assert.Equal(42m, Eval("order.total", new() { ["order"] = new JsonObject { ["total"] = 42 } }));
[Fact] public void Missing_variable_is_null() => Assert.Equal(true, Eval("missing == null"));
[Fact] public void Short_circuit_skips_error() => Assert.Equal(false, Eval("false && (1 / 0 == 1)"));
[Fact] public void Dates_compare() => Assert.Equal(true, Eval("date(d) < now()", new() { ["d"] = "2025-12-31T23:00:00Z" }));
[Fact] public void Single_quoted_strings() => Assert.Equal("a'b", Eval("'a\\'b'"));

[Theory]
[InlineData("amount > \"abc\"")] [InlineData("missing > 1")] [InlineData("1 / 0")] [InlineData("1 && true")] [InlineData("date('nope')")]
public void Runtime_errors_throw_evaluation_exception(string src) =>
    Assert.Throws<ExpressionEvaluationException>(() => Eval(src, new() { ["amount"] = 5 }));

[Theory]
[InlineData("1 +")] [InlineData("(1")] [InlineData("foo(1)")] [InlineData("\"unterminated")] [InlineData("a $ b")]
public void Syntax_errors_throw_at_compile(string src) =>
    Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(src));

[Fact] public void Deep_nesting_rejected() =>
    Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(new string('(', 65) + "1" + new string(')', 65)));
[Fact] public void Nesting_at_limit_accepted() =>
    Assert.Equal(1m, Eval(new string('(', 64) + "1" + new string(')', 64)));
[Fact] public void Long_expression_rejected() =>
    Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(string.Join(" + ", Enumerable.Repeat("1", 2100))));
```

- [ ] **Step 2:** `dotnet test --filter FullyQualifiedName~ExpressionTests` → FAIL (tipler yok).
- [ ] **Step 3:** Core arayüzlerini, sonra Expressions'ta lexer → Pratt parser → AST → tree-walking evaluator'ı yaz. Derleme bir kez yapılır, `ICompiledExpression` değişmezdir ve thread-safe'tir (AST paylaşılır).
- [ ] **Step 4:** Aynı filtre → PASS.
- [ ] **Step 5:** Commit: `feat(expressions): sandboxed expression language with decimal semantics`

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

## Task 2 notes from the controller
- `JsonValue` nodes created in code (`JsonValue.Create(1000.01)`, or implicit conversions such as `new JsonObject { ["amount"] = 1000.01 }`) and nodes parsed from JSON text behave differently in `TryGetValue<decimal>`; number conversion must work for both (e.g. branch on `GetValueKind()` and convert culture-invariantly). Later tasks deserialize state from JSON, so both paths are real.
- Task 1 conventions are committed: central package versions in `Directory.Packages.props`, `global using Xunit` in the test project, analyzer exceptions only in `tests/.editorconfig`.
