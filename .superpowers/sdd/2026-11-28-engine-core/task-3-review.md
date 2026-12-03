### Spec Compliance

- ✅ Spec compliant. All five listed files exist. The public signatures match the brief (`ValueTemplate.cs:20-67`, `IsoDuration.cs:11,20,55`, `TimerSpec.cs:6-62`). The brief's test cases are present with the same assertions. R23 is met (`IsoDateTime.cs:7-36`, `Evaluator.cs:93`). Errors from expression-sourced timer values are wrapped as `ExpressionEvaluationException` with the cause kept (`TimerSpec.cs:104-111`). The optional `innerException` constructor parameter (`IExpressionCompiler.cs:28-41`) is a small, source-compatible addition needed for that wrapping. The report lists no analyzer suppressions, and the diff has none.
- ⚠️ Cannot verify from diff (for later tasks):
  - Repeat firings: only the first due date is guarded (`TimerSpec.cs:74-82`). An executor that calls `Interval.AddTo(previousDue)` gets a raw `ArgumentOutOfRangeException` (`IsoDuration.cs:55-60`), for example with `R/P5000Y`. Task 10 must map it to an incident.
  - A cycle with an old explicit start gives `DueAt = start + interval`, possibly far in the past (`TimerSpec.cs:67,77`). The brief mandates this. An endless short cycle would then replay every missed firing, so Task 10 or the scheduler needs a catch-up policy.
  - Persisting `TimerOccurrence.Interval` needs a serialized form. `IsoDuration` parses ISO text but has no ISO formatter. Not requested here.
  - Task 4 should trim timer element text, because `" PT5M "` is rejected and `" ${x}"` is literal (the report also says this).

### Focused risk checks

1. **Overflow: holds.** I read the paths: the parse arithmetic is inside `catch (OverflowException)` (`IsoDuration.cs:30-46`; the `checked` covers weeks*7+days). The month count saturates (`:57`). The only date arithmetic in `ResolveFirst` is wrapped (`TimerSpec.cs:74-82`). I also ran a throwaway probe from the scratchpad against the built DLLs. It covered 10 huge or boundary durations, as literals and from variables, including 40-digit parts and `P2147483647Y2147483647M`. It also covered `Now` near `MaxValue` with offsets 0, +05:00 and -03:00, cycle starts near the maximum (including +14:00), and an over-maximum date literal and `date()` value. Every failure was `FormatException` at `Create` or `ExpressionEvaluationException` from `ResolveFirst`. No raw `ArgumentOutOfRangeException` or `OverflowException` escaped. Some literals, such as `P10000Y`, pass `Create` and fail at resolve, which the stated contract allows.
2. **Degenerate cycles: zero is handled.** `R/PT0S`, `R5/P0D`, `R/P0W` and a zero-fraction form are all rejected (`TimerSpec.cs:139-141`; every part is non-negative, so any non-default value moves time forward). `R0`, `R00`, `R-1` and an over-`int` count are rejected (`:151-153`, probe). `R2147483647` is accepted with 2147483646 remaining. Near-zero intervals are accepted (Minor 1).
3. **R23: holds.** I grepped `src/` for date parse calls, format strings, `IsoDateTime`, `Iso8601` and clock reads. The only parser is in `IsoDateTime.cs`, and its only callers are `Evaluator.cs:93` and `TimerSpec.cs:122` (in `ParseDate`). The regex, formats, culture and `AssumeUniversal` style are identical to the removed code, and the `date()` error messages are unchanged, so `date()` behaves as before. The old fields and the unused `using` and `partial` are removed. `Engine.Core.csproj` has no package or project references, and `Engine.Expressions` references only Core.

### Strengths

- Literals are validated and parsed once in `Create` (`TimerSpec.cs:52`), which suits the throughput goal. The type stays immutable.
- Month-end handling combines years and months into one addition. The ordering tests (`IsoDurationTests.cs`, `Calendar_parts_are_added_before_smaller_ones`) can tell right order from wrong, and the report says honestly that the first dates could not.
- Parsing is strict: `\z` anchors, ASCII digits only, invariant culture, `NumberStyles.None` for the repetition count, and an explicit check for a dangling `P` or `T`.
- The tests exercise real behaviour with the real compiler. They cover rejection cases, inner-exception preservation and wrong result types.
- Each file has one job and is small. Core never reads the clock.

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. `src/Engine.Core/Timers/TimerSpec.cs:138-141`: only an exactly zero interval is rejected. `R/PT0.0000001S` (one tick) is accepted, also from a process variable. For the executor this is practically the same hot loop the guard is meant to stop. A sub-microsecond step also disappears in PostgreSQL `timestamptz` (microsecond precision), so the stored due date may not advance. Consider a minimum cycle interval, such as 1 s, rejected through the same `FormatException` path. The brief sets no minimum, so the controller should choose the value.
2. `tests/Engine.Core.Tests/Timers/TimerSpecTests.cs:125-130`: the calendar-overflow tests only use a huge duration from the fixed 2026 `Now`. No test covers `Now` or a cycle start near `MaxValue` (for example `R/9999-12-31T23:00:00Z/PT2H`, or a non-zero offset where the UTC value overflows first). The probe shows the behaviour is correct; only regression coverage is missing.
3. `src/Engine.Core/Expressions/ValueTemplate.cs:34`: `ExpressionSyntaxException.Position` is counted from the text inside `${`, so it is 2 less than the index in the configured value. If Task 4 puts the position in deploy errors next to the raw attribute, it will point at the wrong character. Document this, or add the prefix length when rethrowing.

### Assessment

**Task quality:** Approved

**Reasoning:** The implementation matches the brief and R23, and its error contract held in every overflow and degenerate-cycle case probed. The remaining items are a policy hardening, a test gap and a diagnostic detail. I did not re-run the test suite; I relied on the report's results.

## Re-review 1 (0efd5b6..23493bd)

Line numbers are those of the files at `23493bd`, as given by the fix diff's hunks.

### Finding Verdicts

- **Minor 1 / R25, cycle interval of at least 1 s:** ADDRESSED.
  - `TimerSpec.MinimumCycleInterval` is public and equals 1 s (`TimerSpec.cs:18-22`; `static readonly`, since a `TimeSpan` cannot be `const`).
  - The check in `ParseCycle` rejects only intervals with no years, months or days and a time under the minimum. Calendar parts therefore count as at least 1 s, and weeks are stored as days. Zero forms, including `P0W`, are still rejected.
  - Literals reach the check through `Create`, giving `FormatException`. `${...}` values reach it through `ResolveFirst`, where the existing wrapper turns it into `ExpressionEvaluationException` and keeps the inner exception.
  - Tests: `R/PT1S` is accepted and `R/PT0.999S` and `R/PT0.0000001S` are rejected, each as literal and variable (`TimerSpecTests.cs`, `Cycle_interval_of_at_least_the_minimum_is_accepted` and `Cycle_interval_below_the_minimum_is_rejected`). One-off durations stay unlimited, with a test.
- **Minor 3 / R26, syntax error position:** ADDRESSED.
  - `CompileBody` (`ValueTemplate.cs:80-91`) rethrows with `Position + Prefix.Length` (2), the same message, and the original as `InnerException`. The new constructor parameter is optional (`IExpressionCompiler.cs:24-28` in the diff hunk).
  - The `"${a $ b}"` test checks the raw index, the inner position and the message (`ValueTemplateTests.cs`, `Syntax_error_position_is_an_index_in_the_raw_value`).
  - Because the message is reused, I checked every `new ExpressionSyntaxException(` in `src/` (Lexer, Parser, ExpressionCompiler). No message includes the error position, so none can contradict the shifted `Position`.
- **Minor 2, regression tests near `DateTimeOffset.MaxValue`:** ADDRESSED.
  - `Now_near_the_maximum_date_is_an_evaluation_error` covers offsets 0, -05:00 (UTC overflows first), +05:00 and +14:00.
  - `Cycle_start_near_the_maximum_date_is_an_evaluation_error` covers literal and variable starts, including -05:00 and +05:00.
  - `Start_past_the_maximum_in_utc_is_rejected` expects `FormatException` at `Create` and `ExpressionEvaluationException` from a variable.
  - `Assert.Throws` matches the exact type, so a raw `ArgumentOutOfRangeException` or `OverflowException` would fail these tests.

### New Breakage in the Fix Diff

None.

### Out-of-Scope Observations

None.

### Checks

- The fix report names the covering test filter and shows 398/398 for it, 400/400 for the full suite, and a `-warnaserror` build with 0 warnings and 0 errors. The 24 added test cases in the diff match the rise from 376 to 400. Its RED run (5 failures: four below-minimum rows and the position test) fits the old code. I did not re-run any tests; the diff raised no doubt that needed one.

### Verdict

**Fix round:** All findings addressed, no new Critical/Important breakage.

**Task quality:** Approved
