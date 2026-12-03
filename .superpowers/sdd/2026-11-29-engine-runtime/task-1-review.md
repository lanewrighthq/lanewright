# Task 1 review (c47fc3c..f335cd8)

I read the whole diff and ran no tests. The report shows RED (913 passed, 1 failed: two errors for `x`), then GREEN at 914/914 with `-warnaserror` clean. 914 = 912 + 2, which matches F7. The tree is clean at `f335cd8`.

### Spec Compliance

- ✅ Spec compliant. Every hand-over item is done.
  - **`MaxCalendarSteps` row:** the new cell matches the brief word for word (`CONTRACT.md` hunk 2).
  - **Two `CONTRACT.md` notes:** rule 9 (`JsonNode.Parse`) follows rule 8 in "Per command". The boundary-token note is below the limits table. Both match the brief word for word.
  - **No second `InvalidAttribute`:** `CheckExtensionAttributes` runs in every `ReadScopeElement` branch except `default` (`ProcessReader.cs:82-131`).
  - **`TimerOccurrence.Interval` removed (F7):** the record is now `(DueAt, RemainingRepetitions) { Cycle }`. The `TimerCycle.cs` call and both `TimerSpec.cs` calls are updated. So are all listed and F7 test sites, including `TimerCycleTests.cs:25`, and the `{ Cycle = … }` initializers are kept.

**Risk checks**

1. **Every hand-over item and call site.** I ran `git grep` for `TimerOccurrence` and for the word `Interval` over `src` and `tests`.
   - All constructor calls take two arguments (`TimerCycle.cs:67`; `TimerSpec.cs:82,94`; `TimerCycleTests.cs:25`; `TimerSpecTests.cs:33,38,56`).
   - The remaining uses of `Interval` are `TimerCycle`'s own property and `o.Cycle!.Value.Interval` (`TimerSpecTests.cs:48`).
   - `CheckExtensionAttributes` has 12 call sites, one for each non-default branch (`ProcessReader.cs:82-131`).
2. **No other behavior change in Core.**
   - Only `ProcessReader.cs`, `TimerCycle.cs`, `TimerSpec.cs` and `CONTRACT.md` change under `src/`.
   - In every supported branch the check still runs after `CheckDefaultFlow` and before the element is read, so the error order is unchanged. The `documentation`/`laneSet`/… branch and the sub-process `incoming`/`outgoing` branch keep it too. `incoming`/`outgoing` at process level falls to `default`, so an `ext:` attribute there now gives only `UnsupportedElement`, as intended.
   - In the timer hunks only the third constructor argument is dropped. The interval is still available through `Cycle`, which was already set on every cycle occurrence. One-off occurrences passed `null` before. Record equality loses nothing.

### Strengths

- The change is minimal: nothing outside the hand-over items.
- The RED run failed for the stated reason, and a guard test keeps the check alive on supported elements.
- The `Interval` assertions were moved to `Cycle` rather than deleted (`TimerSpecTests.cs:48,179-180`).

### Issues

#### Critical (Must Fix)
None.

#### Important (Should Fix)
None.

#### Minor (Nice to Have)

1. **The same call is repeated in 12 branches, and a new branch can silently leave it out** (`ProcessReader.cs:82-131`). A new supported `case` without it would accept misplaced `ext:` attributes with no error. The brief asked for this shape ("move the call into the branches except `default`"), and each copy is a single line, so I do not rate it Important. Fix: let `default` report and `return`, then make one call after the `switch`. This changes the order of errors within an element. Alternatively, extract an `IsSupported` check that both the call and the `switch` use. The implementer raised the same concern.
2. **An unsupported element can still get a second error from `default=`** (`ProcessReader.cs:76`, `CheckDefaultFlow` at `:457-474`). It runs before the `switch`, so for example `<complexGateway default="f">` reports `InvalidDefaultFlow` as well as `UnsupportedElement`. This predates the task, and the hand-over item named only `ext:`. The brief's rule that nothing else is validated on an unsupported element would cover it too. I found this by reading the code and did not run it.

### Assessment

**Task quality:** Approved

**Reasoning:** All hand-over items, including F7, are complete, and the only behavior change in Core is the intended removal of the extra `ext:` error. The two Minors concern maintainability and a similar older case.
