# Task 1: Plan 1 hand-over items

## Built
- ProcessReader.ReadScopeElement: CheckExtensionAttributes now runs in every switch branch except default, so an unsupported element reports only UnsupportedElement.
- TimerOccurrence is now (DueAt, RemainingRepetitions) { Cycle }; the positional Interval is gone (read Cycle.Value.Interval). Three constructor calls in src updated.
- CONTRACT.md: MaxCalendarSteps table cell, "Per command" item 9 (JsonNode.Parse), and the boundary-token note under the limits table, with the brief's wording verbatim.

## TDD
RED (`dotnet test tests/Engine.Core.Tests`, new tests plus the .Cycle reads, no src change):
    Failed ...ValidationTests.Ext_attribute_on_unsupported_element_reports_only_UnsupportedElement
      Assert.Single() Failure: The collection contained 2 matching items
    Failed: 1, Passed: 913, Total: 914
The supported-element guard test passed already, as expected. The constructor call sites (F7) could only change together with the record, so they changed in the GREEN step.

GREEN: `dotnet build BpmnEngine.slnx -warnaserror` -> 0 warnings, 0 errors. `dotnet test BpmnEngine.slnx` -> Passed 914, Failed 0 (912 + 2).

## Files
src/Engine.Core/{CONTRACT.md, Parsing/ProcessReader.cs, Timers/TimerCycle.cs, Timers/TimerSpec.cs};
tests/Engine.Core.Tests/{Parsing/ValidationTests.cs, Timers/TimerSpecTests.cs, Timers/TimerCycleTests.cs (F7)}.

## Self-review
- Tests use the brief's code, reformatted only to the file's raw-string layout.
- As the brief directs, the extension-attribute call is repeated in each supported branch. A new supported case must add it too, or misplaced ext: attributes on it would be silently ignored.
- Analyzer rules turned off: none.

## Concerns
- The repeated call described above (maintainability only).
- The CONTRACT.md texts are single long lines (kept verbatim), unlike the file's wrapped style.
