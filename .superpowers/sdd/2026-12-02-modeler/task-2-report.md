# Plan 4, Task 2 report: engine properties provider (ext fields, conditions, kept groups)

Two local commits on `claude/bpmn-project-review-4debd3`, not pushed:

1. `ed7897ffda0995819f0245da55b9356b468946f0` `fix(modeler): Task 1 review follow-ups` (parent `37a32b2`)
2. `c1ee793bfac5fef478e2219f14d0641a9ad288a6` `feat(modeler): engine properties provider for ext fields and conditions`

`progress.md`, `task-1-report.md`, `task-1-review.md` and this report are untouched or uncommitted, as asked.

## Commit 1: Task 1 review minors
- Minor 1: `ModelerContractTests` is `IDisposable`; the moddle `JsonDocument` is an instance field, disposed.
- Minor 2: `tsconfig.json` now covers `src` only with types `vite/client`; new `tsconfig.test.json` (extends it, adds `vitest/browser`, covers `src` and `test`). `npm run check` runs the three configs.
- Minor 3: `main.ts` logs `console.error('The modeler could not start:', '<Name>: <message>')` (type and message only, no stack, no data) before the standard text.
- Minor 4: `test/browser/support/elements.ts` (`elementOf`, `businessObjectOf`, typed, throws a named error for a missing id); `modeler.test.ts` uses it and asserts `[data-group-id="group-general"]` inside the panel container.

## Commit 2: changes per file group
- **Contract**: `modeler/engine-contract.json` (`integerRanges`, `requiredAttributes`, and `sequenceFlows`, see "Deviations"). `src/contract/contract.ts`: `contract`, `integerRange` (own keys only), `requiredAttributes(bo)`, `mayHaveCondition(flow)`, `mayBeDefault(flow)`.
- **Provider** (`src/properties/`): `EnginePropertiesProvider.ts` (priority 500, keeps `KEPT_BASE_GROUPS` in that order, adds `engine` and `engine-condition`, both `shouldOpen`), `extEntries.ts` (`entryIdOf`, `validateExtValue`, `toStoredValue`, the entry component, `extEntriesFor`), `conditionEntry.ts` (`conditionApplies`, `CONDITION_ENTRY_ID`, the text-area entry), `fieldText.ts` (labels and descriptions; `wholeNumberMessage`), `index.ts` (`EnginePropertiesModule`, `GroupIds`, `KEPT_BASE_GROUPS`).
- `createModeler.ts`: `EnginePropertiesModule` in the default module list. `messages.ts`: `required`, group titles, condition label and description. `bpmn-io.d.ts`: `useService`, `TextFieldEntry`, `TextAreaEntry`, `isTextFieldEntryEdited`, `isTextAreaEntryEdited`, `Group`.
- **Tests**: `test/unit/{contract,fieldText}.test.ts` (8 tests), `test/browser/properties.test.ts` (43), `test/browser/support/diagramXml.ts` (builds a one-process diagram with edges, and `ext(name)`), `mountModeler.ts` closes the context pad before destroy (see notes).
- **C#**: `engine-contract.json` linked in the Core csproj; `ModelerContractTests.cs` gets `Integer_ranges_are_the_engines`, `Required_attributes_are_the_parsers`, `Sequence_flow_rules_are_the_parsers`.

## How the rulings and K-items were applied
- **H6**: `setValue(value, error)` returns when `error` is set, so nothing invalid is written. `validate` and `setValue` are `useCallback`s keyed on primitives (`qualifiedName`, `required`, `modeling`, `element`, `businessObject`). `refuses "%s"` (0, 101, 2.5, x) asserts the error text with the contract's range, the stored value unchanged, `canUndo()` false, and then fires `elements.changed` for the element, waits two animation frames, and asserts the error is still shown and `canUndo()` is still false.
- **H16**: `mayHaveCondition` and `mayBeDefault` live once in `contract.ts`; `conditionApplies` calls the first (plus "is not the source's `default`"). Task 3's popup filter should call both. The DRY-map additions (`paletteLook`, `newDiagramXml`, linked `ModelerFiles.cs`) are Task 3 and later work; nothing added here.
- **N-table notes**: group ids `general`, `documentation`, `timer`; provider at priority 500 sees the base groups; DOM `data-group-id` is `group-<id>`.
- **K96** (only engine groups, dropped not hidden): the provider returns a new group list; the test with a message event and a multi-instance task shows nothing else appears. **K97**: no expression check; the condition description says the engine checks at deploy. **K98**: retries and required are validated from the contract. **K88** (earlier): unchanged.
- **S4**: `ext:retries` is a `String`, so the stored value is the text. Whole number and range are checked from `integerRanges`, on trimmed text, with digits only (the parser reads with `NumberStyles.None` and trims).

## Deviations from the plan text (please confirm)
1. **`sequenceFlows` is in the contract now** (plan: Task 3). H16 puts `mayHaveCondition` in `contract.ts`; reading the rule from the JSON avoids typing `bpmn:ParallelGateway` in TS. I added a C# test for it so the section is not unchecked. Task 3 still adds `flowElements`, `connections` and `artifacts`. The C# test draws four source kinds (user task, service task, exclusive and parallel gateway); the H7 ruling later extends this to every flow-element kind.
2. **`Required_attributes_are_the_parsers` follows H7's wording**, not the plan's one-way check: for every moddle-extended type and attribute, the element without that one attribute is refused naming it exactly when the contract lists it, and the bare element parses exactly when the list is empty.
3. **`validateExtValue(qualifiedName, value, required)` and `toStoredValue(value)`** instead of taking an `ExtProperty`: after S4 neither uses anything else, and primitive arguments keep `validate` stable. `value` may be `undefined` (the panel passes it for an empty field).
4. `toStoredValue` returns `string | undefined` (the plan says `string | number | undefined`; nothing is a number after S4). It stores the text as typed, removing the attribute only for blank text: trimming while the user types would drop a typed space when the panel re-renders.
5. **Test rewrites**: "has a range for every Integer ext property" became "gives a range only to ext properties the moddle has" (no moddle property is `Integer` after S4, so the plan's test would pass empty). Added a default-between-min-and-max test.
6. **Entries are called as functions** (`TextFieldEntry({...})`, as the standard provider does) instead of `h(TextFieldEntry, ...)`, so no `h` import was needed; only `useCallback` comes from `@bpmn-io/properties-panel/preact/hooks`.
7. **Module registration uses didi's `['factory', fn]`**, not `['type', Class]`: the H18 guard rejects the quoted word `'type'` anywhere in `src/` (it is an ext attribute name). The guard is unchanged.
8. Three C# facts, not two (the third is the sequence-flow check).

## RED evidence
- **C#**: before the contract file existed, the Core build failed with `MSB3030 Could not copy ... engine-contract.json because it was not found` (the test file itself compiled once CA1305 was fixed). After the file was created all 6 facts passed, so I ran six mutations of the JSON, each failing exactly one fact and restored after: `max` 99 and a second range key fail `Integer_ranges_are_the_engines`; an emptied `requiredAttributes` and an added `bpmn:UserTask: [ext:assignee]` fail `Required_attributes_are_the_parsers`; `defaultFrom` plus `bpmn:UserTask` and an emptied `noConditionFrom` fail `Sequence_flow_rules_are_the_parsers`.
- **TS**: first run with no source: `contract.test.ts` and `fieldText.test.ts` failed with `Cannot find module '../../src/contract/contract'`, and `properties.test.ts` failed with `Failed to resolve import "../../src/contract/contract"`. After implementing, mutations of the source each failed the named tests: removing the `if (error) return` fails the four `refuses` rows; an unstable `validate` (no `useCallback`) fails the same four (the "error stays" check); keeping all base groups (`[...groups]`) fails `keeps only the general, documentation and timer groups` (it needed the message-event and multi-instance nodes I added so base groups beyond the three exist). All mutations were reverted.
- The first full run also failed `spells no ext attribute name` (the quoted `'type'` in the module declaration, deviation 7) and `stores markup as text` (bpmn-js writes `&#60;img...&#62;`, not `&lt;`; the test now parses the saved XML and checks the attribute value and that no `img` element exists).

## Verification (run from `modeler/` unless noted)
| Command | Result |
|---|---|
| `npm run typecheck` (three tsconfigs) | 0 errors |
| `npx vitest run --project unit` | 3 files, 13 passed |
| `npx vitest run --project browser` (installed Edge `msedge`, headless, no download) | 2 files, 51 passed (8 modeler + 43 properties) |
| `npm test` | 5 files, 64 passed, no unhandled errors; also stable with `node_modules/.vite` removed |
| `npm run build` | OK (the Vite 500 kB chunk note only) |
| `dotnet build BpmnEngine.slnx -warnaserror` (repository root) | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj` | 940 passed (937 + 3), 0 failed |
| After commit 1 (same commands) | unit and browser: 13 passed; Core 937 passed; build and `-warnaserror` clean |

No integration test project touched, so no PostgreSQL. No dev server started; no package added; no `innerHTML`; no browser storage.

## Notes and uncertainties
- **Scheduler error on destroy**: diagram-js's context pad schedules a position update with `setTimeout`; a test that selects an element and ends quickly ran it on a destroyed canvas (four unhandled rejections). `mountModeler` now calls `contextPad.close()` before `destroy()`. Task 3 and 4 tests that open a context pad inherit the fix.
- `shouldOpen: true` on the two groups: a closed group's inputs are not actionable, and the fields are the point of the panel.
- The panel's `Group` carries `useLayoutState` (in memory); nothing is stored in the browser.
- Not checked in a browser by eye (no screenshot of the panel); the tests read the DOM.
- The `fieldText.ts` descriptions are my wording; `candidateGroups` text says "names separated by commas, or an expression" (from `ValueTemplate.EvaluateStringList`: comma-split text or a list).
- Line endings: Git warns LF to CRLF on new files (`core.autocrlf`), as in Task 1.
