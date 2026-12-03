### Task 1: Plan 1 devir işleri (çekirdek)

**Files:**
- Modify: `src/Engine.Core/CONTRACT.md`
- Modify: `src/Engine.Core/Parsing/ProcessReader.cs` (`ReadScopeElement`, satır 74–131)
- Modify: `src/Engine.Core/Timers/TimerSpec.cs` (`TimerOccurrence`, `ResolveFirst`), `src/Engine.Core/Timers/TimerCycle.cs:67`
- Test: `tests/Engine.Core.Tests/Parsing/ValidationTests.cs`, `tests/Engine.Core.Tests/Timers/TimerSpecTests.cs:48,179,180`

**Interfaces:**
- Produces: `public readonly record struct TimerOccurrence(DateTimeOffset DueAt, int? RemainingRepetitions) { public TimerCycle? Cycle { get; init; } }` — konumsal `Interval` kalkar; aralık `Cycle.Value.Interval`'dan okunur. Sonraki görevler yalnızca `Cycle` kullanır.

- [ ] **Step 1: Failing testler** (`ValidationTests.cs`, dosyadaki `Parser` alanıyla)

```csharp
[Fact]
public void Ext_attribute_on_unsupported_element_reports_only_UnsupportedElement()
{
    var result = Parser.Parse(BpmnXml.Wrap("""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
        <scriptTask id="x" ext:type="a"/>
        <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>"""));
    var error = Assert.Single(result.Errors, e => e.ElementId == "x");
    Assert.Equal(ParseErrorCodes.UnsupportedElement, error.Code);
}

[Fact]
public void Ext_attribute_on_supported_element_without_ext_attributes_is_still_rejected()
{
    var result = Parser.Parse(BpmnXml.Wrap("""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
        <exclusiveGateway id="x" ext:type="a"/>
        <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>"""));
    Assert.Contains(result.Errors, e => e.ElementId == "x" && e.Code == ParseErrorCodes.InvalidAttribute);
}
```

`TimerSpecTests.cs`: satır 48 → `Assert.Equal(IsoDuration.Parse("PT1H"), o.Cycle!.Value.Interval);`, satır 179–180 → `.Interval` yerine `.Cycle`.

- [ ] **Step 2:** `dotnet test tests/Engine.Core.Tests` → yalnızca `Ext_attribute_on_unsupported_element_reports_only_UnsupportedElement` FAIL (`x` için iki hata: `UnsupportedElement` ve `InvalidAttribute`); `Cycle`'a çevrilen timer testleri geçer.
- [ ] **Step 3:** `ReadScopeElement`'te `CheckExtensionAttributes` çağrısını `switch`'in `default` dalı dışındaki dallara taşı (desteklenmeyen eleman hakkında başka hiçbir şey doğrulanmaz). `TimerOccurrence`'tan `Interval` parametresini kaldır; `TimerCycle.TryFirstAfter` ve `TimerSpec.ResolveFirst` içindeki üç kurucu çağrısını güncelle.
- [ ] **Step 4:** `CONTRACT.md` — üç değişiklik, metinler aynen:
  - Limits tablosu, `TimerCycle.MaxCalendarSteps` satırının son hücresi: `First occurrence: a TimerError incident (a timer start event is refused at deploy). Later occurrences: the cycle stops (no further occurrence).`
  - "Per command" listesine 9. madde: `**Build command variables with JsonNode.Parse only.** The variable check walks objects and arrays. A JsonValue that wraps a CLR object, or an object-kind JsonElement (possible only through JsonValue.Create in code), is not walked and can still fail in Serialize. Re-parse anything a handler built in code.`
  - Limits tablosunun altına: `Tokens created by non-interrupting boundary firings are never refused, but they count toward MaxTokensPerInstance. An endless reminder whose path waits adds one token per firing; past 1000, every later split in that instance raises TokenLimitExceeded.`
- [ ] **Step 5:** `dotnet build -warnaserror && dotnet test tests/Engine.Core.Tests` → 0 uyarı, tüm testler PASS (912 + 2).
- [ ] **Step 6:** Commit: `fix(core): plan 1 hand-over items`

---


---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").
