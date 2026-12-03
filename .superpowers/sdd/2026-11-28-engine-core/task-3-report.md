# Task 3 report: value templates and ISO 8601 timers

Status: DONE

## Built
- `ValueTemplate`: a whole `${...}` string is compiled, everything else is literal. `EvaluateString` accepts null or string. `EvaluateStringList` accepts comma separated text or an array of strings (trimmed, blanks dropped).
- `IsoDateTime.TryParse` (R23): moved unchanged in behaviour from `Evaluator`; used by `date()` and `TimerSpec`.
- `IsoDuration`: strict `PnYnMnDTnHnMnS` / `PnW`; every failure, oversize parts included, is a `FormatException`. `AddTo` adds years+months as one month count, then days, then time.
- `TimerSpec`, `TimerKind`, `TimerOccurrence`: literals are validated and parsed once in `Create`; expression values are parsed in `ResolveFirst`. Every unusable value or out-of-calendar due date there is an `ExpressionEvaluationException` (a `FormatException` or `ArgumentOutOfRangeException` is kept as `InnerException`).
- To allow that wrapping, `ExpressionException` and `ExpressionEvaluationException` gained an optional `Exception? innerException = null` constructor parameter (source compatible).

## Choices where the brief was silent
- One-off timers (Duration, Date): `RemainingRepetitions = 0`, `Interval = null`. `null` repetitions only means an endless cycle.
- `EvaluateStringList` returns an empty list for null (same leniency as `EvaluateString`).
- Cycle: `R0` rejected; zero interval rejected (it would fire endlessly with no time passing); `R/start/duration` accepted as well as `Rn/start/duration`.
- Durations: no sign; only seconds take a fraction (`.`, up to 7 digits).
- Years and months are combined before adding (XML Schema behaviour): 2024-02-29 + P1Y1M = 2025-03-29.
- A Date timer expression may also return a date value (`${date(due)}`, `${now()}`).
- `${a}-${b}` starts with `${` and ends with `}`, so it is compiled and fails with `ExpressionSyntaxException` rather than silently becoming literal text.

## TDD evidence
Tests were written first.

RED: `dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~Timers|FullyQualifiedName~ValueTemplate"` exited 1:
```
38 error CS0103: The name 'TimerKind' does not exist in the current context
 3 error CS0234: The type or namespace name 'Timers' does not exist in the namespace 'Engine.Core'
 6 error CS0246: The type or namespace name 'TimerKind' could not be found
 1 error CS0246: The type or namespace name 'TimerOccurrence' could not be found
```
Expected: the production types did not exist. This is a compile-level RED (no assertion ran); `ValueTemplate` errors were not listed because the compiler stopped at the earlier declaration errors.

Between RED and GREEN, test-only edits: two rows of `Calendar_parts_are_added_before_smaller_ones` moved from day 31 to day 30 (the original dates gave the same result in either order, so they could not detect a wrong order), and collection assertions changed to `Assert.Equal<IEnumerable<string>>([...], ...)` to satisfy CA1861 (same assertions).

GREEN: same filter plus `|FullyQualifiedName~ExpressionTests`: `Passed! - Failed: 0, Passed: 374, Total: 374`. Existing `date()` tests are unchanged.

Before commit: `dotnet build BpmnEngine.slnx -warnaserror --no-incremental` -> 0 warnings, 0 errors. `dotnet test BpmnEngine.slnx` -> `Passed: 376, Failed: 0`.

## Files
- New: `src/Engine.Core/Expressions/ValueTemplate.cs`, `src/Engine.Core/Timers/{IsoDateTime,IsoDuration,TimerSpec}.cs`
- Changed: `src/Engine.Core/Expressions/IExpressionCompiler.cs`, `src/Engine.Expressions/Evaluator.cs`
- Tests: `Expressions/ValueTemplateTests.cs`, `Timers/{IsoDateTime,IsoDuration,TimerSpec}Tests.cs`. The date format cases were copied to `IsoDateTimeTests` (plus null and trailing newline); the originals stay.

## Self-review
- Interfaces match the brief's signatures; no extra public types.
- All parsing is culture invariant and ASCII-digit only; regexes are anchored with `\z`.
- No clock access in Core; time comes from `EvaluationContext.Now`.

## Concerns
- Surrounding whitespace is not trimmed: `" ${x}"` is literal text and `" PT5M "` is a `FormatException`. The BPMN parser (Task 4) should trim timer element text.
- `RemainingRepetitions = 0` for one-off timers and null -> empty list are my choices (above); later tasks should rely on them or change them knowingly.
- A `${...}` Date timer value keeps its offset (not normalised to UTC); persistence may need to normalise.

## Analyzer rules turned off (R4)
None.

## Fix report: review follow-ups (controller decisions)

### Changes
1. R25: new `public static readonly TimeSpan TimerSpec.MinimumCycleInterval` (1 s; `TimeSpan` cannot be a `const`). A cycle interval with no Y/M/D part (weeks are stored as days) and a time below it is a `FormatException` at `Create`, and an `ExpressionEvaluationException` from `ResolveFirst` for `${...}` values. This replaces the zero-only check. One-off durations are not limited. This supersedes the "zero interval rejected" note above.
2. R26: `ValueTemplate.Parse` rethrows a compiler syntax error with `Position` + 2 (index in the raw value), same message, original error as `InnerException`. `ExpressionSyntaxException` gained an optional `innerException` constructor parameter (source compatible).
3. Coverage only: `Now` near `DateTimeOffset.MaxValue` (offsets 0, -05:00, +05:00, +14:00), cycle starts near it, and starts already past it in UTC. Each fails with `FormatException` at `Create` or `ExpressionEvaluationException` from `ResolveFirst`.

### TDD evidence
`dotnet test BpmnEngine.slnx --filter "FullyQualifiedName~TimerSpecTests|FullyQualifiedName~ValueTemplate"`
- RED 1 (tests only): `error CS0117: 'TimerSpec' does not contain a definition for 'MinimumCycleInterval'`.
- RED 2 (constant added, not yet used): `Failed: 5, Passed: 92, Total: 97`. Four `Cycle_interval_below_the_minimum_is_rejected` rows ("No exception was thrown") and `Syntax_error_position_is_an_index_in_the_raw_value` ("Values differ"). The `MaxValue` tests already passed, as expected for coverage of correct behaviour.
- GREEN: `--filter "FullyQualifiedName~Timers|FullyQualifiedName~ValueTemplate|FullyQualifiedName~ExpressionTests"` -> `Failed: 0, Passed: 398, Total: 398`.

### Final verification
- `dotnet build BpmnEngine.slnx -warnaserror --no-incremental` -> 0 warnings, 0 errors.
- `dotnet test BpmnEngine.slnx` -> `Failed: 0, Passed: 400, Total: 400`.

No analyzer rules turned off. No disputed findings.
