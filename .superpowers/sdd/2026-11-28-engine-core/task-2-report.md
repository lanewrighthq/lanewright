# Task 2 report — expression language

Commit: 6f2e3c6 `feat(expressions): sandboxed expression language with decimal semantics`

## Built
- `Engine.Core/Expressions/IExpressionCompiler.cs`: `IExpressionCompiler`, `ICompiledExpression`, `EvaluationContext`, the three exception types, with the brief's signatures.
- `Engine.Expressions`: `Lexer` -> `Parser` (precedence climbing) -> immutable AST -> stateless tree-walking `Evaluator`; public `ExpressionCompiler`. Everything else is internal.
- Limits: 4096 source characters; 64 nesting levels, counted cumulatively over parentheses, unary operators and function arguments.
- Stack safety beyond the nesting limit: 4096 characters still allow ~2000-operator chains, which would make a binary-tree AST recurse that deep. Each same-precedence chain is one flat node (`LogicalNode`, `BinaryChainNode`) and `a.b.c` is one `PathNode`, so tree depth depends only on nesting. Object/array equality is iterative.
- JSON values: converted by `GetValueKind()`; numbers use `TryGetValue<decimal>`, else invariant parse of the JSON text. Works for parsed and code-created values (double `0.1` stays `0.1`). Out-of-range numbers, NaN and infinity -> `ExpressionEvaluationException`.
- `date()`: shape check (generated regex) + `TryParseExact`, invariant culture. No offset means UTC, so results do not depend on the host time zone.

## TDD evidence
All runs: `dotnet test BpmnEngine.slnx --filter FullyQualifiedName~ExpressionTests`.

RED 1 (tests only):
```
ExpressionTests.cs(3,19): error CS0234: The type or namespace name 'Expressions' does not exist in the namespace 'Engine.Core'
ExpressionTests.cs(4,14): error CS0234: The type or namespace name 'Expressions' does not exist in the namespace 'Engine'
```
Expected: no types yet.

RED 2 (Core contract + stub `Compile` throwing `NotImplementedException`, to see each test fail):
```
Failed!  - Failed:   193, Passed:     0, Skipped:     0, Total:   193
System.NotImplementedException : The method or operation is not implemented.
```

First implementation run: 190 passed, 3 failed.
- NaN and infinity leaked `ArgumentException` (real bug: it is thrown by `ToJsonString()`, not by `GetValueKind()` where I first caught it). Fixed by guarding the whole value conversion.
- One string-literal case had a stray `)` in its test input (test bug; the parser was right). Test data fixed.
```
Passed!  - Failed:     0, Passed:   193
```

RED 3 (from self-review, tests added first):
```
Failed!  - Failed:     3, Passed:   204, Total:   207
Members_of_a_wrapped_clr_object_are_readable: Expected: 1  Actual: null
Date_rejects_non_iso_8601_text("2026-01-01T10:00+3:00"): No exception was thrown
Date_rejects_non_iso_8601_text("2026-01-01T10:00:00.Z"): No exception was thrown
```
Expected: member access did not convert a wrapped `JsonValue`; the `K`/`FFFFFFF` specifiers are lenient. The other new date cases already passed and stay as regression guards.

GREEN:
```
Passed!  - Failed:     0, Passed:   207, Skipped:     0, Total:   207
```

Check that the small-stack tests can fail: temporarily changed `while` to `if` in `Parser.ParseChain` (nested binary tree), ran the test executable with `-method '*Long_operator_chains*'`: exit 134, `Stack overflow.` repeating `Evaluator.Evaluate` / `Evaluator.EvaluateChain`. (Through `dotnet test` the same crash only shows as a `TestPipelineException` and "No test matches".) Source restored, then rebuilt with `--no-incremental` before the final gate.

Final gate before commit:
```
dotnet build BpmnEngine.slnx -warnaserror --no-incremental  -> 0 Warning(s), 0 Error(s)
dotnet test BpmnEngine.slnx                                 -> Passed: 209, Failed: 0 (207 expression + 2 smoke)
```

## Files changed
New: `src/Engine.Core/Expressions/IExpressionCompiler.cs`, `src/Engine.Expressions/{Lexer,Parser,Ast,Evaluator,ExpressionCompiler}.cs`, `tests/Engine.Core.Tests/Expressions/ExpressionTests.cs`. No existing files modified.

Test changes against the brief's snippet (same assertions): `(object)` casts on `Assert.Equal(true/false, ...)`, a fixed `Now` built with the `DateTimeOffset` constructor instead of `DateTimeOffset.Parse`, and attributes on separate lines. In my own tests, one constant array became `Enumerable.Range` (CA1861).

## Analyzer rules turned off (R4)
None. No `.editorconfig` change and no `SuppressMessage`.

## Choices where the brief was silent (all covered by tests)
- A member of a non-object (number, string, array, null) is `null`, like any missing member.
- `==` between different types is `false`; objects and arrays compare structurally (member order ignored, numbers as decimal); dates compare by instant, so offsets do not matter.
- Dot access follows identifiers only: `(a).b` is a syntax error. No unary `+`. Unknown escapes and wrong function arity are compile errors. `true`, `date`, `now` are valid member names; `date` and `now` are also variable names when not followed by `(`.
- `date()` accepts `yyyy-MM-dd` and `yyyy-MM-ddTHH:mm[:ss[.f{1,7}]]`, the latter with optional `Z` or `±HH:mm`.

## Self-review
Fixed: the two RED 3 defects; rewrote structural equality, whose size-mismatch path relied on a reference-equality fall-through, into `TryPairMembers` / `TryPairItems`. No open findings.

## Concerns
1. `Evaluate` returns the context's own `JsonObject` / `JsonArray`, not a copy (documented on the interface; a test pins it). A later task that stores such a result in another JSON tree must `DeepClone()` it, or System.Text.Json throws "The node already has a parent"; mutating it would change the variables.
2. `date()` rejects some ISO 8601 variants: 8-9 fraction digits (nanosecond timestamps from some clients), `+0300` / `+03` offsets, week and ordinal dates. Task 3 parses literal timer dates in Core, which cannot use this internal code; if literal and `date()` formats should match, Task 3 needs to apply the same rules (or the parser should move to Core).
3. Not handled or tested: parsed JSON with duplicate property names. I expect System.Text.Json to throw `ArgumentException` at property lookup, outside the guarded conversion. The API layer should reject duplicates on input.

## Fix round 1 — string concatenation (Important finding)

Commit: 943f688 `fix(expressions): cap and linearize string concatenation`
The finding is confirmed; nothing is disputed. The three Minor findings are untouched, as instructed.

### What changed
- `ExpressionCompiler`: new `public const int MaxStringLength = 65_536` (UTF-16 characters).
- `Evaluator.EvaluateChain`: when a `+` joins two strings, the new `Concatenate` finishes the chain. After that point only `+ string` is valid, so it collects the parts and calls `string.Concat` once (linear). Each part is checked against the remaining room before it is accepted, so an oversized result is never allocated; it throws `ExpressionEvaluationException`, and later operands are not evaluated. The per-link `string.Concat` arm in `Apply` is gone. Type errors later in a string chain keep the same exception and message.
- Scope of the cap: strings the expression builds (concatenation is the only operator that builds one). A longer variable can still be read and compared; concatenating it, even with `''`, throws. A test pins this.

### Tests added (in `ExpressionTests`)
- Exactly at the cap succeeds (3 shapes); one character past throws (5 shapes, including parenthesized); an already oversized operand throws (2).
- Long variable read without concatenation is not capped.
- `s + s` with a 1,000,000-char `s`: throws having allocated under 1 MB on the thread (the result would be ~4 MB).
- Review's worst case, 100,000-char `s` in `s+s+...` with 2047 links (4095 source chars), code-created and parsed JSON: throws in under 1 s.
- Linear cost: 1000 references to a 60-char `s` gives the correct 60,000-char result with under 1 MB allocated.
- Guards for the new path: `'a' + 'b' + 1`, `'a' + 'b' + missing`, `'a' + 'b' - 'c'`, `1 + 2 + 'a'`.

### Evidence
Command: `dotnet test BpmnEngine.slnx --filter FullyQualifiedName~ExpressionTests`

RED (constant declared but not enforced, so tests fail on behaviour, not compilation):
```
Failed!  - Failed:    11, Passed:   215, Total:   226, Duration: 7 m 24 s
Longest_chain_of_a_large_variable_fails_fast(parsedJson: True)  [3 m 41 s]  Assert.Throws() Failure: No exception was thrown
Longest_chain_of_a_large_variable_fails_fast(parsedJson: False) [3 m 43 s]  Assert.Throws() Failure: No exception was thrown
Concatenation_cost_is_linear_in_the_result_length  Range: (0 - 1000000)  Actual: 60083888
Concatenation_one_character_past_the_cap_throws (5 cases), Concatenating_an_already_oversized_string_throws (2),
Oversized_result_is_rejected_before_it_is_allocated: No exception was thrown
```
GREEN:
```
Passed!  - Failed:     0, Passed:   226, Total:   226, Duration: 263 ms
```
Final gate before commit:
```
dotnet build BpmnEngine.slnx -warnaserror --no-incremental  -> 0 Warning(s), 0 Error(s)
dotnet test BpmnEngine.slnx                                 -> Passed: 228, Failed: 0, Duration: 247 ms
```
No analyzer rules turned off.

### Note for the final review (not measured, not changed)
Each read of a string held in parsed JSON creates a new .NET string. Concatenation is now bounded, but a long expression that only compares a very large parsed string many times (`s == s && s == s && ...`) still allocates in proportion to references x variable size. That cost is linear, unlike this finding; limiting variable size at the API would bound it.
