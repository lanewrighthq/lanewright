# BPMN Engine — Plan 1: Engine.Core Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** bpmn.io (bpmn-js) ile çizilmiş BPMN 2.0 XML'ini okuyup doğrulayan ve 1. aşama elemanlarını saf, IO'suz bir fonksiyonla çalıştıran `Engine.Core` kütüphanesi + ifade dili.

**Architecture:** `BpmnParser` XML'i değişmez bir `ProcessDefinition`'a çevirir (ifadeler deploy anında derlenir). `ProcessExecutor.Execute(definition, state, command)` mevcut `InstanceState`'i kopyalar, token'ları bekleme noktasına kadar ilerletir ve `ExecutionResult { State, Effects }` döner. Veritabanı, API, worker yok — onlar sonraki planlarda bu efektleri uygular.

**Tech Stack:** .NET 10, C# 14, System.Text.Json (Nodes + source generation), System.Xml.Linq, xUnit v3, Microsoft.Extensions.TimeProvider.Testing.

**Spec:** `docs/superpowers/specs/2026-11-28-bpmn-engine-design.md`

**Model/efor ataması ve yol haritası:** `docs/superpowers/plans/2026-11-28-roadmap.md`

**Plan serisi (bu plan 1/5):**
1. **Engine.Core + Expressions** ← bu plan
2. Engine.Persistence + Engine.Runtime (PostgreSQL, komut döngüsü, job executor, outbox, history)
3. Engine.Api + Engine.Host (Minimal API, JWT, yetkilendirme, tenant)
4. Modeler (bpmn-js + properties panel + deploy sayfası)
5. Yük testleri ve performans ayarı (NBomber, 4000 komut/sn hedefi)

## Global Constraints

- Hedef framework: `net10.0`; SDK `global.json` ile 10.0.x'e sabitlenir. **Makinede şu an en yüksek SDK 9.0.203 — .NET 10 SDK kurulmalı (Task 1 öncesi).**
- `Engine.Core` hiçbir NuGet paketine bağımlı değildir (sadece BCL). `Engine.Expressions` yalnızca `Engine.Core`'a bağımlıdır.
- `Nullable` açık, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`.
- Core'da `DateTime.Now`/`DateTimeOffset.UtcNow` yok; zaman `TimeProvider` ile, id'ler `IIdGenerator` ile enjekte edilir.
- Değişkenler JSON değerleridir (`JsonObject`); sayılar motor içinde `decimal`, tarihler ISO 8601 string.
- Keyfi C#/JS çalıştırma yok; ifadeler kendi sandbox'lı dilimizle.
- Uzantı namespace'i: prefix `ext`, URI `urn:bpmn-engine:ext:1.0`. BPMN model namespace: `http://www.omg.org/spec/BPMN/20100524/MODEL`.
- Desteklenmeyen eleman deploy'da hata listesiyle reddedilir; sessiz kabul yok.
- Her BPMN elemanı kendi `IFlowNodeBehavior` sınıfında.
- Değişken kapsamı 1. aşamada tektir: süreç kökü (sub-process aynı değişkenleri paylaşır). Değişken birleştirme sığdır (üst düzey anahtarlar üzerine yazılır).

## Review Focus

1. **Bekleme noktası olmayan döngü** (`a → xor → a` hep true) — motor asılmamalı; komut başına 1000 düğüm girişinde durup incident açmalı. → Task 6, `Loop_without_wait_state_raises_incident`.
2. **Parallel join'e aynı dal üzerinden iki token** (döngüden) diğer dal gelmeden — join her gelen akış için bir token beklemeli, fazla token bir sonraki tetiklemeye kalmalı. → Task 9, `Join_waits_for_one_token_per_incoming_flow`.
3. **Aynı task'i iki kez tamamlama** (istemci retry'ı) — ikinci çağrı `TaskNotFound` vermeli, durum değişmemeli. → Task 7, `Completing_task_twice_throws_TaskNotFound`.
4. **Task tamamlandıktan sonra gelen bayat boundary timer** (DB'deki job henüz silinmeden worker tetikledi) — no-op, hata yok. → Task 10, `Stale_timer_after_task_completed_is_noop`.
5. **Eksik değişken / tip uyuşmazlığı içeren koşul** (`amount > "abc"`, `amount` yok) — exception ile çökmek yerine gateway'de incident. → Task 9, `Gateway_condition_type_error_raises_incident`.

---

## File Structure

```
BpmnEngine.slnx
global.json
Directory.Build.props
Directory.Packages.props
.gitignore
modeler/ext-moddle.json                       moddle uzantısı: motor ↔ bpmn-js sözleşmesi
src/Engine.Core/
  Expressions/IExpressionCompiler.cs          ICompiledExpression, EvaluationContext, ExpressionException
  Expressions/ValueTemplate.cs                "${...}" veya düz metin
  Timers/IsoDuration.cs  Timers/TimerSpec.cs
  Model/ProcessDefinition.cs  Model/FlowNodes.cs  Model/SequenceFlow.cs
  Parsing/BpmnParser.cs  Parsing/ParseResult.cs  Parsing/DefinitionValidator.cs
  Execution/InstanceState.cs                  Token, ScopeInstance, IncidentRecord, enum'lar
  Execution/InstanceStateSerializer.cs        STJ source-gen context
  Execution/Commands.cs  Execution/Effects.cs  Execution/ExecutionResult.cs
  Execution/ExecutionException.cs  Execution/IIdGenerator.cs
  Execution/ProcessExecutor.cs  Execution/ExecutionContext.cs
  Execution/Behaviors/*.cs                    eleman başına bir IFlowNodeBehavior
src/Engine.Expressions/
  Lexer.cs  Parser.cs  Ast.cs  Evaluator.cs  ExpressionCompiler.cs
tests/Engine.Core.Tests/
  Harness/EngineHarness.cs  Harness/BpmnXml.cs
  Fixtures/*.bpmn
  Expressions/*Tests.cs  Parsing/*Tests.cs  Execution/*Tests.cs  Scenarios/*Tests.cs
```

---

### Task 1: Solution iskeleti ve derleme kuralları

**Files:**
- Create: `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.gitignore`, `BpmnEngine.slnx`
- Create: `src/Engine.Core/Engine.Core.csproj`, `src/Engine.Expressions/Engine.Expressions.csproj`, `tests/Engine.Core.Tests/Engine.Core.Tests.csproj`
- Test: `tests/Engine.Core.Tests/SmokeTests.cs`

**Interfaces:**
- Produces: derlenen 3 proje; test projesi Core + Expressions'a referans verir; `InternalsVisibleTo("Engine.Core.Tests")` Core'da.

- [ ] **Step 1:** `dotnet --list-sdks` çıktısında `10.0.` olduğunu doğrula. Yoksa dur ve kullanıcıdan .NET 10 SDK kurmasını iste.
- [ ] **Step 2:** `git init`, `.gitignore` (`dotnet new gitignore`).
- [ ] **Step 3:** `global.json` → `{"sdk":{"version":"10.0.100","rollForward":"latestFeature"}}`. `Directory.Build.props`: `TargetFramework=net10.0`, `Nullable=enable`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, `LangVersion=latest`. `Directory.Packages.props` ile central package management: `xunit.v3`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `Microsoft.Extensions.TimeProvider.Testing` (güncel kararlı sürümler).
- [ ] **Step 4:** Projeleri oluştur, `dotnet sln BpmnEngine.slnx add` ile ekle. Test projesinde `Fixtures/**` → `CopyToOutputDirectory=PreserveNewest`. Sadece test projesinde `tests/.editorconfig` ile `CA1707` (test adlarındaki alt çizgi) ve `CA1515` (xUnit sınıfları public olmalı) kapatılır; `src/` altında tüm kurallar açık kalır.
- [ ] **Step 5:** Smoke test:

```csharp
public class SmokeTests { [Fact] public void Builds() => Assert.True(true); }
```

- [ ] **Step 6:** `dotnet build -warnaserror && dotnet test` → Build succeeded, 1 passed.
- [ ] **Step 7:** Commit: `chore: scaffold solution with build rules`

---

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

### Task 5: Deploy doğrulama kuralları

**Files:**
- Create: `src/Engine.Core/Parsing/DefinitionValidator.cs` (parser bunu çağırır; hata varsa `Definition = null`)
- Test: `tests/Engine.Core.Tests/Parsing/ValidationTests.cs`

**Interfaces:**
- Consumes: Task 4.
- Produces: aşağıdaki hata kodları (sabit string'ler, `ParseErrorCodes` statik sınıfında). Parser ilk hatada durmaz; tümünü toplar.

| Kod | Koşul |
|---|---|
| `InvalidXml` | XML okunamıyor / DTD var |
| `NoProcess` / `AmbiguousProcess` | süreç yok / birden fazla ve tam bir executable yok |
| `UnsupportedElement` | desteklenmeyen eleman (ör. `scriptTask`, `inclusiveGateway`, message event, `callActivity`, multi-instance `loopCharacteristics`) — mesajda eleman adı |
| `DuplicateId` | aynı id iki kez |
| `MissingStartEvent` / `MultipleNoneStartEvents` | kökte veya sub-process'te none start sayısı ≠ 1 (kökte timer start ek olarak serbest; sub-process'te timer start yasak) |
| `DanglingFlow` | sourceRef/targetRef yok veya farklı kapsamda |
| `NoOutgoingFlow` | end event dışında çıkışsız düğüm |
| `MissingHandlerType` | serviceTask'te `ext:type` yok |
| `InvalidExpression` | koşul/şablon derlenemiyor (mesajda pozisyon) |
| `InvalidTimer` | timer değeri literal ve geçersiz; intermediate/interrupting boundary'de `timeCycle` |
| `InvalidDefaultFlow` | default flow gateway'in çıkışı değil |
| `ConditionOnParallelGateway` | parallel gateway çıkışında koşul |
| `InvalidBoundaryAttachment` | attachedToRef task/sub-process değil |

- [ ] **Step 1: Failing testler** — her kod için bir `[Theory]` satırı: küçük bir `BpmnXml.Wrap(...)` gövdesi ve beklenen kod. Ek olarak:

```csharp
[Fact] public void Collects_all_errors() {
    var r = Parser.Parse(BpmnXml.Wrap("""<startEvent id="s"/><scriptTask id="x"/><serviceTask id="y"/>"""));
    Assert.False(r.Success);
    Assert.Contains(r.Errors, e => e.Code == "UnsupportedElement" && e.ElementId == "x");
    Assert.Contains(r.Errors, e => e.Code == "MissingHandlerType" && e.ElementId == "y");
    Assert.Contains(r.Errors, e => e.Code == "NoOutgoingFlow" && e.ElementId == "s");
}
[Fact] public void Rejects_dtd() => Assert.Equal("InvalidXml", Parser.Parse("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>").Errors.Single().Code);
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS (Task 4 testleri de).
- [ ] **Step 5:** Commit: `feat(core): deploy-time validation with error codes`

---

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

### Task 7: User task, değişkenler, iptal

**Files:**
- Create: `src/Engine.Core/Execution/Behaviors/UserTaskBehavior.cs`
- Modify: `ProcessExecutor.cs` (`CompleteUserTask`, `SetVariables`, `CancelInstance` işleyicileri)
- Test: `tests/Engine.Core.Tests/Execution/UserTaskTests.cs`

**Interfaces:**
- Consumes: Task 6.
- Kurallar: giriş → `Assignee`/`CandidateGroups` değerlendirilir (hata → incident `AssignmentError`), `UserTaskCreated` (TaskId = `ids.NewId()`), token `Wait=UserTask, WaitRefId=TaskId`. Tamamlama → değişkenler sığ birleştirilir (`VariablesChanged` history, `Data`=gelen değişkenler), `UserTaskCompleted`, `Leave`. `CancelInstance` → tüm token'lar silinir, açık task'ler `UserTaskCancelled`, job'lar `JobCancelled`, `Status=Cancelled`, `InstanceEnded(Cancelled)`.

- [ ] **Step 1: Failing testler**

```csharp
const string Body = """
  <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
  <userTask id="t" ext:assignee="${initiator}" ext:candidateGroups="hr,it" ext:formKey="leave-form"/>
  <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>""";

[Fact] public void Creates_task_with_evaluated_assignment() {
    var h = EngineHarness.FromProcessBody(Body); h.Start(new() { ["initiator"] = "ali" });
    var t = h.SingleOpenTask("t");
    Assert.Equal("ali", t.Assignee); Assert.Equal(["hr", "it"], t.CandidateGroups); Assert.Equal("leave-form", t.FormKey);
    Assert.Equal(["t"], h.ActiveElementIds);
}
[Fact] public void Completing_merges_variables_and_continues() {
    var h = EngineHarness.FromProcessBody(Body); h.Start(new() { ["initiator"] = "ali" });
    h.CompleteTask("t", new() { ["approved"] = true });
    Assert.Equal(InstanceStatus.Completed, h.Status); Assert.True(h.State.Variables["approved"]!.GetValue<bool>());
    Assert.Equal("ali", h.State.Variables["initiator"]!.GetValue<string>());
}
[Fact] public void Completing_task_twice_throws_TaskNotFound() {
    // s → t1 → t2 → e : t1 bitince instance hâlâ aktif
    var h = EngineHarness.FromProcessBody(TwoTasksBody); h.Start();
    var id = h.SingleOpenTask("t1").TaskId;
    h.Execute(new CompleteUserTask(id, null, "u"));
    var stateAfterFirst = h.State;
    var ex = Assert.Throws<ExecutionException>(() => h.Execute(new CompleteUserTask(id, null, "u")));
    Assert.Equal(ExecutionErrorCode.TaskNotFound, ex.Code);
    Assert.Same(stateAfterFirst, h.State);
    Assert.Equal(["t2"], h.ActiveElementIds);
}
[Fact] public void Completing_task_on_finished_instance_throws_InstanceNotActive() { /* Body ile Start → Complete(t) → aynı TaskId ile tekrar → InstanceNotActive */ }
[Fact] public void Unknown_task_on_active_instance_throws_TaskNotFound() { /* rastgele Guid → TaskNotFound, State referansı değişmez */ }
[Fact] public void Assignment_error_raises_incident() { /* initiator = 5 → incident AssignmentError, task yok */ }
[Fact] public void Cancel_cancels_open_tasks() { /* Start → Cancel → UserTaskCancelled + InstanceEnded(Cancelled); OpenTasks boş */ }
[Fact] public void SetVariables_merges_shallow() { /* {a:1,b:1} + {b:2} → {a:1,b:2}; VariablesChanged history */ }
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): user tasks, variables and cancellation`

---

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

### Task 9: Exclusive ve Parallel gateway

**Files:**
- Create: `src/Engine.Core/Execution/Behaviors/{ExclusiveGatewayBehavior,ParallelGatewayBehavior}.cs`
- Test: `tests/Engine.Core.Tests/Execution/GatewayTests.cs`

**Interfaces:**
- Consumes: Task 6–8 (incident + retry mekanizması).
- Kurallar:
  - **Exclusive:** çıkışları XML sırasıyla dolaş, default hariç koşulu true olan **ilk** akışı al; koşulsuz (default olmayan) akış true sayılır; yoksa default; o da yoksa incident `NoMatchingCondition`. Değerlendirme hatası → incident `ConditionError` (mesajda akış id'si + hata). Birleşme (çok giriş) = geçiş.
  - **Parallel:** gelen akış sayısı `N`. Token `ArrivedViaFlowId` ile `JoinArrivals[key][flowId]++`, token `Wait=Join`. Her gelen akış için sayı ≥ 1 olduğunda: her birinden bir azalt, o akışlardan gelmiş bekleyen token'lardan **birer tane** sil, tek yeni token ile tüm çıkışlara böl. `N == 1` ise doğrudan böl.

- [ ] **Step 1: Failing testler**

```csharp
[Theory] [InlineData(1500, "high")] [InlineData(500, "low")] [InlineData(1000, "dflt")]
public void Exclusive_takes_first_true_else_default(int amount, string expected) { /* x → high (amount > 1000), → low (amount < 1000), default → dflt; her hedef userTask; ActiveElementIds == [expected] */ }
[Fact] public void Exclusive_no_match_no_default_raises_incident_then_retry_after_fix() {
    /* koşul ${amount > 1000}, tek çıkış → amount=5 → incident NoMatchingCondition;
       SetVariables(amount=2000); RetryIncident("x") → task "high" aktif */
}
[Fact] public void Gateway_condition_type_error_raises_incident() {
    /* ${amount > "abc"} → incident ConditionError; Status Active; exception fırlamaz */
}
[Fact] public void Parallel_fork_and_join() {
    /* s → fork → a, b (userTask) → join → e. Start → [a, b]; CompleteTask(a) → [b, join]; CompleteTask(b) → Completed */
}
[Fact] public void Join_waits_for_one_token_per_incoming_flow() {
    var h = EngineHarness.FromProcessBody("""
      <startEvent id="s"/>
      <sequenceFlow id="s_a" sourceRef="s" targetRef="a"/><sequenceFlow id="s_a2" sourceRef="s" targetRef="a2"/><sequenceFlow id="s_b" sourceRef="s" targetRef="b"/>
      <userTask id="a"/><userTask id="a2"/><userTask id="b"/>
      <sequenceFlow id="a_m" sourceRef="a" targetRef="m"/><sequenceFlow id="a2_m" sourceRef="a2" targetRef="m"/>
      <exclusiveGateway id="m"/><sequenceFlow id="fm" sourceRef="m" targetRef="join"/>
      <sequenceFlow id="fb" sourceRef="b" targetRef="join"/>
      <parallelGateway id="join"/><sequenceFlow id="j_after" sourceRef="join" targetRef="after"/>
      <userTask id="after"/><sequenceFlow id="after_e" sourceRef="after" targetRef="e"/><endEvent id="e"/>""");
    h.Start();
    h.CompleteTask("a"); h.CompleteTask("a2");           // iki token aynı akıştan (fm) join'e
    Assert.Equal(["b", "join", "join"], h.ActiveElementIds);
    h.CompleteTask("b");
    Assert.Equal(["after", "join"], h.ActiveElementIds); // tek tetikleme; fazla token bekler
    Assert.Single(h.OpenTasks, t => t.ElementId == "after");
}
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): exclusive and parallel gateways`

---

### Task 10: Timer'lar (intermediate catch + boundary)

**Files:**
- Create: `src/Engine.Core/Execution/Behaviors/{IntermediateTimerBehavior,BoundaryTimerSupport}.cs`
- Modify: `UserTaskBehavior`, `ServiceTaskBehavior` (aktivite girişinde boundary planlama, ayrılışta iptal), `ProcessExecutor` (`FireTimer`)
- Test: `tests/Engine.Core.Tests/Execution/TimerTests.cs`

**Interfaces:**
- Consumes: Task 3 `TimerSpec.ResolveFirst`, Task 6–8.
- Kurallar:
  - Intermediate: giriş → `JobScheduled(Kind=Timer, DueAt)`, token `Wait=Timer`. `FireTimer` → `Leave`.
  - Boundary: bir aktivite (task veya sub-process) token'ı oluşturulunca her `BoundariesOf(activity)` için timer job planlanır, `Token.Boundaries`'e eklenir. Aktivite normal biterse tüm boundary job'ları `JobCancelled`.
  - Interrupting fire: aktivite token'ı iptal (task → `UserTaskCancelled`, service → `JobCancelled`, sub-process → alt kapsam özyinelemeli iptal), `ElementCancelled` history, diğer boundary job'ları iptal, boundary düğümünde yeni token → `Leave`.
  - Non-interrupting fire: boundary düğümünde yeni token → `Leave`; aktivite sürer. Cycle ve `RemainingRepetitions` null veya > 0 ise sonraki job `Interval.AddTo(öncekiDueAt)` ile planlanır ve `BoundaryTimerRef` güncellenir.
  - `FireTimer` bilinmeyen/bayat job → efektsiz (Review Focus #4).
  - Timer ifadesi değerlendirme hatası → incident `TimerError`.

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public void Intermediate_timer_waits_then_continues() { /* PT5M; Advance(4m) → [timer]; Advance(1m) → Completed */ }
[Fact] public void Interrupting_boundary_cancels_task() {
    /* userTask t + boundary b (PT1H, interrupting) → escalate (userTask). Advance(1h) →
       ActiveElementIds == [escalate]; AllEffects içinde UserTaskCancelled(t'nin TaskId) */
}
[Fact] public void Completing_task_cancels_boundary_job() { /* CompleteTask(t) → JobCancelled(boundary job id); OpenJobs boş */ }
[Fact] public void Stale_timer_after_task_completed_is_noop() {
    var h = EngineHarness.FromProcessBody(BoundaryBody); h.Start();
    var jobId = h.OpenJobs.Single(j => j.ElementId == "b").JobId;
    h.CompleteTask("t");
    var r = h.Execute(new FireTimer(jobId));
    Assert.False(r.Changed);
}
[Fact] public void Non_interrupting_cycle_fires_three_times() {
    /* cancelActivity="false", R3/PT1H → reminder (serviceTask). Advance(1h)×4 →
       üç kez JobScheduled(Kind=Service, ElementId="reminder"); t hâlâ aktif; dördüncü saatte yeni timer yok */
}
[Fact] public void Timer_from_variable() { /* ${wait} = "PT10M" → JobScheduled.DueAt == start + 10m */ }
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): intermediate and boundary timers`

---

### Task 11: Embedded sub-process ve terminate end

**Files:**
- Create: `src/Engine.Core/Execution/Behaviors/SubProcessBehavior.cs`
- Modify: `EndEventBehavior.cs` (terminate), `ExecutionContext` (kapsam tamamlama/iptal)
- Test: `tests/Engine.Core.Tests/Execution/SubProcessTests.cs`

**Interfaces:**
- Consumes: Task 6–10.
- Kurallar: sub-process girişi → yeni `ScopeInstance(ElementId=sp, ParentTokenId=token.Id)`, token `Wait=SubProcess`, alt kapsamda `StartEventId`'de token, boundary'ler planlanır. Alt kapsamda token kalmayınca kapsam silinir ve üst token `Leave`. Terminate end: **bulunduğu kapsam örneğindeki** tüm token'lar ve iç kapsamlar iptal (task/job iptal efektleriyle), sonra kapsam normal tamamlanmış gibi devam eder; kökteyse `Status=Terminated`, `InstanceEnded(Terminated)`.

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public void Subprocess_runs_and_returns() { /* s → sp[ss → inner(userTask) → se] → after(userTask). Start → [inner]; Complete(inner) → [after] */ }
[Fact] public void Boundary_on_subprocess_cancels_inner_scope() { /* sp + interrupting PT1H → Advance(1h) → inner task UserTaskCancelled; scope silinmiş; [timeout] */ }
[Fact] public void Terminate_in_subprocess_ends_only_subprocess() { /* sp içinde paralel: a, b; a → terminate. Complete(a) → b iptal, [after] */ }
[Fact] public void Terminate_at_root_terminates_instance() { /* kökte fork → t1, terminate → Status Terminated, t1 UserTaskCancelled */ }
```

- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit: `feat(core): embedded sub-process and terminate end`

---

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
