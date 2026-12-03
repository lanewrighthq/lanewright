# Task 2 review — expression language (39b5ead..6f2e3c6)

### Spec Compliance

- ✅ Spec compliant. All three brief files exist with the brief's public signatures (`src/Engine.Core/Expressions/IExpressionCompiler.cs:21-53`, `src/Engine.Expressions/ExpressionCompiler.cs:387`). Precedence matches the brief (`Parser.cs:638-647`: `||`1 < `&&`2 < `== !=`3 < `< <= > >=`4 < `+ -`5 < `* / %`6, unary binds tighter in `ParseUnary` `Parser.cs:678-689`). Literals and escapes `\" \' \\ \n` (`Lexer.cs:561-566`), missing variable/member → null (`Evaluator.cs:134-146`), short-circuit with bool checks (`Evaluator.cs:216-231`), `==` on all types with decimal value equality (`Evaluator.cs:256-259`), ordering only num/num, string/string ordinal, date/date (`Evaluator.cs:322-328`), `+` num/str, other arithmetic num only, divide by zero → evaluation error (`Evaluator.cs:330-357`), `date()`/`now()` and unknown function → syntax error at compile (`Parser.cs:719-730`), 4096-char limit (`ExpressionCompiler.cs:395-399`), 64-level cumulative nesting over parens, unary and function args (`Parser.cs:744-755`). Every test from the brief's Step 1 is present with the same assertions (`ExpressionTests.cs:805-1208`); the only changes are `(object)` casts and a `Now` built with the constructor (same value), allowed by R4. Namespaces follow R3. Controller note on code-created vs parsed `JsonValue` numbers is handled by `GetValueKind()` branching with invariant parse (`Evaluator.cs:156-189`) and tested both ways (`ExpressionTests.cs:1010-1074`). No R4 suppressions.
- ⚠️ Cannot verify from diff:
  - `Engine.Expressions` depends only on `Engine.Core` (global constraint): the csproj is Task 1's and not in this diff. The diff's `using`s are BCL-only (System.Text.Json, RegularExpressions, Globalization); controller may confirm the csproj has no new package reference.
  - `Evaluate` returns the context's own `JsonObject`/`JsonArray` (documented at `IExpressionCompiler.cs:35`). Later tasks that store a result into another JSON tree must `DeepClone()`; check at Task 6/9 review.
  - `date()` accepts a strict ISO 8601 subset (`Evaluator.cs:110-119`). Task 3 parses timer dates in Core; the controller should decide whether both must accept the same formats.

### Strengths

- Stack safety is designed in, not just bounded: same-precedence chains are flat (`Ast.cs:83-88`, `Parser.cs:663-676`), and `ParseBinary`'s outer loop can only descend in precedence, so AST depth is ≤ ~6 chain levels per nesting level regardless of length; paths are flat (`PathNode`), structural equality is iterative (`Evaluator.cs:262-283`). The small-stack tests (`ExpressionTests.cs:1220-1255`, 256 KB thread) were shown to crash when the flattening is removed (report, "Check that the small-stack tests can fail").
- Clean layering: lexer → parser → immutable records → stateless static evaluator; only `ExpressionCompiler` is public. Compiled expressions are immutable and tested concurrently (`ExpressionTests.cs:1257-1264`).
- Careful numeric handling: literals parsed with `NumberStyles.AllowDecimalPoint` + invariant culture, out-of-range literals become syntax errors (`Parser.cs:757-760`); JSON numbers out of decimal range, NaN and infinity become evaluation errors (`Evaluator.cs:169-189`); culture independence tested under `tr-TR` (`ExpressionTests.cs:1057-1074`).
- `date()` is host-time-zone independent (`AssumeUniversal`) and the shape regex closes `TryParseExact` leniencies, with a broad rejection table (`ExpressionTests.cs:945-971`).
- Thorough test suite (207 tests) covering precedence, short-circuit, cross-type equality, positions in syntax errors, nesting accounting (cumulative and sibling), and limits at/over boundaries.
- Fast: a probe of `amount > 1000 && department == "IT"` on parsed JSON ran 1M evaluations in ~0.8 s (Release, this machine).

### Focused risk checks

1. **CLR members / reflection / I/O reachable from expression text** — checked every identifier and call path in `Parser.cs:711-742` and `Evaluator.cs:121-132`. Identifiers resolve only to `JsonObject` property lookups; functions are a closed compile-time set (`now`, `date`); member access works only on `JsonObject`; no `Type`, reflection, `dynamic` or I/O APIs appear. The one CLR-touching path is `GetValueKind()`/`ToJsonString()` on a host-supplied `JsonValue` that wraps a CLR object (`Evaluator.cs:160-176`), which serializes that host object — driven by host data, not by expression text. **Pass.**
2. **Stack overflow from nesting, length or long operator chains** — traced recursion: `ParseBinary → ParseChain → ParseBinary(p+1)` is bounded by 6 precedence levels per nesting level; nesting is capped at 64 (`Parser.cs:746`); unary and `date(` route through `ParseNested`; `EvaluateChain`/`EvaluateLogical` iterate links; `ReadPath` iterates members; JSON equality uses an explicit stack. The date regex has no nested quantifiers (linear). Lexer is iterative. Tests run worst-case shapes on a 256 KB stack. **Pass.**
3. **Overflow / huge literals surface as expression exceptions** — `Calculate` wraps `+ - * / %` in `OverflowException`/`DivideByZeroException` handlers (`Evaluator.cs:337-356`); decimal negation cannot overflow; literals use `TryParse` → `ExpressionSyntaxException` (probe: a 3000-digit literal → `ExpressionSyntaxException`; a 3000-digit fraction rounds without error); probe `MaxValue % 1e-28` and `1e-28 / MaxValue` return values, no exception; out-of-range dates (`9999-12-31T23:59-01:00`, `0001-…+01:00`) → `ExpressionEvaluationException`. **Pass** for overflow. Related non-overflow leak in Minor #1.

### Issues

#### Critical (Must Fix)

None.

#### Important (Should Fix)

1. **`Evaluator.cs:252` + `Evaluator.cs:233-242` — string `+` chains are quadratic and unbounded, so one gateway evaluation can pin a worker for minutes and end in `OutOfMemoryException`.** Each link does `string.Concat(result, right)`, copying the whole accumulated string. A 4096-char expression allows ~1360 references (`s+s+s+…`). Probe (Release): `s` = 100 000-char variable, `"s" + "+s"×1300` → 130 M-char result after **89 s** of CPU in a single `Evaluate`. With a 1 MB variable the result exceeds the CLR string limit after ~1000 links and throws `OutOfMemoryException` — not an `ExpressionException`, so callers will not turn it into an incident. This is the same class of availability risk the brief's limits exist for (expressions come from deployed BPMN, variables from callers; the engine targets ~4000 commands/s). Fix: cap the length of any string an expression produces (e.g. a `MaxStringLength` constant, checked before `Concat`, throwing `ExpressionEvaluationException`), and optionally build `+` chains of strings with one `StringBuilder`/`string.Create` pass to make the cost linear. Add a test that a concatenation past the cap throws `ExpressionEvaluationException` quickly.

#### Minor (Nice to Have)

1. **`Evaluator.cs:136`, `:140`, `:293-295` — malformed `JsonNode` input escapes as raw non-expression exceptions.** Probe: parsed JSON with a duplicate key (`{"a":1,"a":2}` or nested `{"o":{"a":1,"a":2}}`) throws `ArgumentException` from `TryGetPropertyValue`, outside the guard at `Evaluator.cs:158-173`; `JsonValue.Create(default(JsonElement))` throws `InvalidOperationException` from `GetValueKind`. The implementer flagged duplicates (report Concern 3). A nested duplicate survives a shallow top-level merge and re-serialization, so a stored instance could fail every gateway evaluation with an exception the runtime does not map to an incident. Cheapest fix here: guard property access and value-kind conversion so any `ArgumentException`/`InvalidOperationException` from the JSON DOM becomes `ExpressionEvaluationException`; the API layer should still reject duplicate keys on input.
2. **`Parser.cs:760`, `Lexer.cs:592` — syntax error messages echo the offending text unbounded** (a 3000-digit literal is copied verbatim into the message, see probe). Bounded by the 4096-char source limit, so harmless, but incidents/logs get noisy; consider truncating the echoed token.
3. **`ExpressionTests.cs:1226-1242` — `Long_operator_chains_run_on_a_small_stack` swallows `ExpressionEvaluationException` for all rows**, although only the `==1` row is expected to throw. Asserting the expected outcome per row (value for `+1`, `.a`, `&&true`, `||false`; throws for `==1`) would make the test check results too, not only survival.

### Assessment

**Task quality:** Needs fixes

**Reasoning:** The implementation is clean, well tested and meets every brief requirement, and all three named risk checks pass. One availability hole remains at the sandbox boundary: unbounded, quadratic string concatenation lets a deployed expression stall a worker for minutes or end in an uncaught `OutOfMemoryException`. Capping string results with an `ExpressionEvaluationException` closes it.

## Re-review 1 (6f2e3c6..943f688)

### Finding Verdicts

- **Important #1 — string `+` chains quadratic and unbounded (`Evaluator.cs:252`, `:233-242`)** — ADDRESSED.
  - Per-link `string.Concat` arm removed from `Apply` (diff hunk at `Evaluator.cs` `Apply`); the first string+string link hands the rest of the chain to `Concatenate`, which collects parts and joins once with `string.Concat(parts)` → linear.
  - Cap: `ExpressionCompiler.MaxStringLength = 65_536` public const (`ExpressionCompiler.cs`, new lines 10-14). `Add` checks `part.Length > MaxStringLength - length` before accepting each part (overflow-safe), so an oversized result is never allocated and the error is `ExpressionEvaluationException`; later operands are not evaluated after the throw.
  - Nested/parenthesised concatenations are each separate chains, each capped, so no path builds a string over the cap.
  - Probe re-run against the fix build (Release, the original review's case: 100 000-char `s`, `s` + `+s`×1300): was 89 s and a 130 M-char result; now `ExpressionEvaluationException` in 10 ms. Extra probes: 250 × `(s+'')==(s+'')` with a 65 535-char `s` → `true` in 18 ms (bounded, linear); `(s+'') + (s+'')` → correct; `'a'+'b'-1` → `ExpressionEvaluationException` (type errors after the switch to `Concatenate` keep the old behaviour; `TypeMismatch(link.Operator, first, operand)` reports "a string" on the left as before).
  - Tests match the controller's decision: at the cap (3 shapes), one past (5 shapes incl. parenthesised), already-oversized operand (2), worst case fails fast (code-created and parsed JSON), linear allocation check, no-allocation-before-reject check, plus 4 new type-error guards. Fix report shows RED (11 failures on behaviour) → GREEN 226/226 and a clean `-warnaserror` build.

### New Breakage in the Fix Diff

None (no Critical/Important).
- Minor: `Longest_chain_of_a_large_variable_fails_fast` asserts wall-clock < 1 s and two tests assert `GC.GetAllocatedBytesForCurrentThread` < 1 MB. Real cost is ~10 ms / well under the bound, so flakiness risk is low, but the wall-clock bound may need loosening on a slow shared CI runner.

### Out-of-Scope Observations

- (Already noted by the implementer.) Reading a string from parsed JSON allocates a fresh .NET string per reference, so `s == s && s == s && …` costs references × variable size (linear, not capped). Bound variable size at the API layer; ledger for the final review.

### Verdict

**Fix round:** All findings addressed, no new Critical/Important breakage.

**Task quality:** Approved (the three Minor findings remain deferred to the final review per controller).
