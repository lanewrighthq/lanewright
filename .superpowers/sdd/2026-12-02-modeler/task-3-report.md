# Plan 4, Task 3 report: palette, context pad, menus and rules limited to phase 1

Two local commits on `claude/bpmn-project-review-4debd3`, not pushed:

1. `02996db434879501aad734456e05dbb83929242e` `fix(modeler): Task 2 review follow-ups` (parent `c1ee793`)
2. `d06a51ba6c70dfa4c55f835c3d0fe98d144d18ff` `feat(modeler): limit palette, menus and rules to the engine's phase-1 elements`

The ledger files (`progress.md`, task 1/2 reports and reviews) and this report are untouched or uncommitted.

## Commit 1: Task 2 review minors
- M1: test `keeps the old value and shows the error when a required field is cleared` (properties.test.ts). Mutation (`if (false && error)`) turns it red.
- M2: `isBlank` replaced by `hasText(value): value is string` (extEntries.ts), no `!`. Deviation: the guard is the positive form, because `value is undefined` would be false for "   " in its true branch.
- M3: `describe('sequence-flow rules')` in properties.test.ts: `mayHaveCondition` and `mayBeDefault` for a task, exclusive gateway, parallel gateway flow and a non-flow. Browser test (a real moddle element), since the Node project has no moddle. They test existing code, so they were green at once (no RED possible).
- M4: `modeler.test.ts` uses `diagramXml`/`ext`; `savedXml` moved to `support/elements.ts` and is used by both browser files.
- M5: `wholeNumberMessage` became `Messages.wholeNumber(min, max)`. The retries description in `fieldText.ts` stays there (documented exception).
- M6: `mountModeler` closes the pad in `try`, destroys and removes in `finally`.

## Commit 2: changes per file group
- **Contract**: `engine-contract.json` gets `flowElements` (the plan's 12 kinds), `connections`, `artifacts`. `contract.ts`: `ElementKind`, `KindTarget`, `findKind`, `kindOf`, `BpmnTypes` (start event, sub-process: the only two types the restriction code names).
- **`src/restrict/`**: `matches.ts` (`isAllowedTarget`, `isAllowedShape`, `isAllowedConnection`, `createAttributes`, `replaceTargetOf`), `RestrictedPalette`, `RestrictedContextPad`, `RestrictedPopupMenu`, `SupportRules`, `paletteLook`, `index.ts` (`RestrictModule`, added to `createModeler`).
- **`src/modeler/`**: `provide.ts` (didi factory for a class with `$inject`; also used now by `EnginePropertiesModule`), `providerPriority.ts` (`BELOW_STANDARD_PROVIDER` 500, `ABOVE_STANDARD_RULES` 1500; `EnginePropertiesProvider` uses the shared constant).
- `messages.ts`: `kindNames`, `createEntry`, `appendEntry`. `vitest.config.ts`: `optimizeDeps.include` for three modules Vite found late (otherwise it reloads the page under a running test).
- **Tests**: `test/unit/contract.test.ts` (+19 rows), `sourceGuards.test.ts` (+1: the restriction code names no `bpmn:` type), `test/browser/restrict.test.ts` (44 tests), `test/browser/support/draw.ts` (`drawSample`, `shapeOf`, `DrawnIds`).
- **C# (`ModelerContractTests.cs`, +7)**: `Flow_element_kinds_are_the_parsers` (every contract kind parses, written the way the modeler writes it), `Kinds_not_allowed_in_a_sub_process_are_the_parsers` (`notInSubProcess` equals the parser's refusal), `Types_outside_the_contract_are_refused` (task, scriptTask, throw event, inclusive gateway: `UnsupportedElement`), `Connections_and_artifacts_are_the_parsers` (the contract's list equals a table of snippets that parse; pool in a collaboration). `KindOf` now uses a shared `ElementName`.

## How the rulings and K-items were applied
- **H1**: `matches.ts` builds one map (action name to target) from every export of `bpmn-js/lib/features/replace/ReplaceOptions` (arrays and `TYPED_EVENT`). The popup filter keeps an entry only if its key is in the map and `isAllowedTarget` passes; an unknown key is dropped (whitelist). The three sequence-flow keys are decided by `mayBeDefault` / `mayHaveCondition` (plain flow always kept). `findKind` ignores `isExpanded` and `eventDefinitionAttrs`. The test takes the target from the same map.
- **H3**: the popup provider registers for `bpmn-replace` only; test `has no append or create menu` (`isEmpty` true for both).
- **H4**: `SupportRules` also answers `element.copy`. The test copies a script task and a user task, checks the clipboard tree has the user task only, then pastes directly: script tasks stay 1, user tasks 2. The create path is covered by the `elements.create` assertion.
- **H5**: `draw.ts` creates every shape with `bpmnFactory.create(type, { id })`, event definitions with ids (`<id>-definition`), flows with ids (`<from>-<to>`), never `appendShape` or `eventDefinitionType`. The history is cleared after drawing (like an import), so undo in tests stops at the drawing. Palette shapes keep random ids.
- **H14**: the palette's sub-process is created with an inner start event, as bpmn-js's own entry does; test `creates a sub-process with its own start event` saves through `createElements` and checks the child.
- **H16**: `mayHaveCondition` / `mayBeDefault` are called by the popup filter; `paletteLook` is used by the palette and the context pad; the kind signature stays an accepted pair with Task 5's C# coverage.
- **Plan rules**: one notion of "supported" (`matches.ts`, then the contract); the palette keeps entries with `group === 'tools'` and creates the contract's `palette: true` kinds in order; the pad drops every entry not in a kept list and replaces `append.append-task` with `append.user-task` and `append.service-task`; header switches: only `toggle-non-interrupting`, only on a boundary kind the contract has; rules answer `false` or nothing, so pools, lanes, groups and annotations fall through to bpmn-js; imported diagrams are not altered (test: script task stays and is saved).

## RED evidence per test file
- `restrict.test.ts`: with `RestrictModule` taken out of `createModeler`: 34 failed, 9 passed (the 9 are checks that bpmn-js alone already satisfies, e.g. no timer start inside a sub-process in its menu). After the module: 43 pass. Mutations, each red in the named tests only: popup keeps all (all `offers only supported kinds for …` rows); header keeps all (the new imported-message-boundary test); no copy rule (copy and paste test); message-flow check removed (`refuse a message flow between two pools`); `notInSubProcess` ignored (`refuse a timer start event inside a sub-process`); no inner start (`creates a sub-process with its own start event`); pad keeps all (11 tests). A first run also failed on my own draw helper (boundary created on the wrong target; history not cleared); fixed in `draw.ts`.
- `contract.test.ts`: contract.ts and the JSON restored to `HEAD`: all `finds the kind of …` rows and the palette-look test fail (missing exports); restored.
- `ModelerContractTests.cs`: the new tests were green at once; mutations of the JSON, restored: an added `bpmn:ScriptTask` kind and a `bpmn:IntermediateThrowEvent` end kind fail `Flow_element_kinds_are_the_parsers`; an added `bpmn:MessageFlow` fails `Connections_and_artifacts_are_the_parsers`; removing `notInSubProcess` fails `Kinds_not_allowed_in_a_sub_process_are_the_parsers`.
- Unit guard (`names no BPMN element type in the restriction code`) and `names only BPMN types`: written with the code; the first full run caught one of my own comments (a quoted `type` word in `provide.ts`, which the ext-name guard rejects) and one sloppy test.

## Verification (from `modeler/` unless noted)
| Command | After commit 1 | After commit 2 |
|---|---|---|
| `npm run typecheck` (three tsconfigs) | 0 errors | 0 errors |
| `npx vitest run --project unit` | 13 passed | 31 passed (3 files) |
| `npx vitest run --project browser` (installed Edge, headless, no download) | 56 passed | 100 passed (3 files) |
| `npm test` | 69 passed | 131 passed, no unhandled errors |
| `npm run build` | OK | OK (the 500 kB chunk note only) |
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj` | 937 passed (run before the C# commit; unchanged) | 947 passed (940 + 7), 0 failed |

No integration project touched, so no PostgreSQL. No server started. No package added, no `innerHTML`, no browser storage.

## Deviations and notes (please confirm)
1. `hasText` instead of a type-guard `isBlank` (reason above).
2. `paletteLook` holds `{ group, className }`, not `{ className, title }`: the titles are in `Messages.kindNames` (global rule: every visible text in `messages.ts`), and the verbs come from `Messages.createEntry/appendEntry` (palette "Create ...", pad "Append ..."). A unit test pins the key sets of `paletteLook` and `kindNames` to the contract's palette kinds.
3. Added to the plan's file list: `src/modeler/provide.ts` and `providerPriority.ts` (DRY: four new providers and the Task 2 provider share the factory form and the priorities); `EnginePropertiesModule` now uses `provide`.
4. The context pad keeps a fixed list of bpmn-js entry ids (a whitelist; they are bpmn-js ids, not element types). A functional test appends from every kind and checks everything created is supported, so an id added to the list that makes something else fails.
5. The plan said the engine-side check of the new sections is Task 5's; the instruction for this task asked for their C# facts, so four small facts are added (behavior against the parser). Task 5 still proves them with real modeler files.
6. A timer boundary event's `Toggle non-interrupting` switch is the only header switch kept; loop, multi-instance and compensation toggles are gone (test on a user task: header empty).
7. `elements.move` of a timer start event into a sub-process is not refused (H4 accepted); the engine names it at deploy.
8. Not looked at by eye: palette icons and titles in a real page (class names were checked to exist in `bpmn-embedded.css`; tests read the entries).
9. The implementation was drafted before the test file (not strictly test-first); the RED above was produced afterwards by taking the module out and by reverting the contract, as described.
10. Git warns LF to CRLF on new files (`core.autocrlf`), as in Tasks 1 and 2.
