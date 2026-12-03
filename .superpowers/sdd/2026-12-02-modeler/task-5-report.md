# Plan 4, Task 5 report: round trip of modeler-saved XML through the engine parser

Two local commits on `claude/bpmn-project-review-4debd3`, not pushed. This report and the ledger files are not committed.

1. `1301624327aaee55b429e4acc972d75fbb40b64f` `fix(modeler): Task 4 review follow-ups` (parent `03351c6`)
2. `db7a27ec6262f8bbe7c592f6efd4ba8886589c2f` `test(modeler): round trip of modeler-saved XML through the engine parser`

## Commit 1: Task 4 review minors 2-4
- Minor 3: `toolbar.ts` gets `clearTokenField()`; `app.ts` "Forget token" calls it after `token.clear()`. Test `forgets the token and empties the field when asked` (token.test.ts).
- Minor 4: `engineClient.ts`: a 422 is `invalid` only with a non-empty `errors` array; an empty one falls to `unexpected`. Unit row `422 invalid-definition with an empty errors list`.
- Minor 2: `save()` already cleared `dirty` only after `downloadDiagram` returned (a throwing trigger skips it), so the code did not need to change. The test `stays unsaved when the browser cannot be handed the file` pins it (green at once). Mutation (`dirty = false` moved before the trigger): red.

## Commit 2: changes per file group
- **Golden files** (`modeler/test/roundtrip/`, 13 valid, 2 resaved, 8 invalid with 8 `.errors.json`): written by `npm run test:update`, all read before committing, LF, no bpmn-js random id in a drawn file.
- **Browser test** `test/browser/roundtrip.test.ts` (34 tests): per contract kind, composite, resaved fixtures (glob of `tests/Engine.Core.Tests/Fixtures/bpmnjs-*.bpmn?raw`), invalid samples, "marks exactly the elements the engine names" (feeds each `errors.json` to `showDeployErrors`), a guard for the random-id pattern, a test that drawings and expectations match name for name.
- **Support**: `draw.ts`: `Drawing` is exported (create, node, attach, flow returning the connection, condition, makeDefault, timer, rename) and `root` is a getter, because drawing a pool replaces the root; new `fillSampleValues` (required attributes from the contract, timers) and `SampleValues`. `roundtripSamples.ts`: the composite and the eight invalid drawings.
- **C#**:
  - `ElementSignature.cs`: one kind-signature (name, event definition, cancelActivity, triggeredByEvent) for a contract kind and for an XML element, plus `NameOf`.
  - `ModelerFiles.cs`: `Strings`, `RoundTripFiles` (from assembly metadata), `RoundTripFilesIn`, `RoundTrip`, `OriginalOf`.
  - `ModelerRoundTripTests.cs` (27 tests).
  - `ModelerContractTests.cs`: its private `ElementName` and `Names` are gone (it uses the shared ones).
  - `Engine.Core.Tests.csproj`: links `modeler/test/roundtrip/**` and writes the file list into `AssemblyMetadata` in a target.
- **Other**: `.gitattributes` (`modeler/test/roundtrip/** text eol=lf`); `docs/operations/modeler.md` (golden files, the exact check commands; no pipeline added).

## Rulings and K-items
- **H5**: every shape, flow and event definition has an explicit id (`bpmnFactory.create(type, { id })`, `<id>-definition`), no `appendShape`, no `eventDefinitionType`. bpmn-js's own names (collaboration, lane set, lanes, category, category value) are renamed with `updateProperties` / `updateModdleProperties`, with the lane DI ids renamed too. Every drawn golden is checked against `/"[A-Za-z]+_[0-9a-z]{7}"/` (the resaved ones are not: they hold the fixtures' ids). A small test checks that the pattern matches bpmn-js ids and not ours. Rerun without `-u` and under `CI=true`: no diff, 34 pass.
- **H7**: most of it was already there from Tasks 1-4 (`Sequence_flow_rules_are_the_parsers`, `Kinds_not_allowed_in_a_sub_process_are_the_parsers`, a generic `Required_attributes_are_the_parsers`). Added:
  - `Unsupported_kinds_are_refused` replaces `Types_outside_the_contract_are_refused`. It holds the BPMN standard's flow nodes (17 plain types, event sub-process, 5 event kinds x none + 10 definitions, boundary also non-interrupting). For each signature the contract lacks, the parser must report `UnsupportedElement` for the element. It also checks that every contract kind is in the standard list.
  - The flow-rule table got `IntermediateCatchEvent` and `SubProcess`.
  - Mutation: removing `timerCatchEvent` from the contract gives "The engine no longer refuses 'intermediateCatchEvent + timerEventDefinition': list it in engine-contract.json".
- **H20**: `ModelerFiles.RoundTripFiles` reads an `AssemblyMetadata` entry the csproj target builds from the same item group that links the files. I renamed a golden: the test named the missing kind. I put a broken `valid/stale.bpmn` into `bin/` by hand: it was not read.
- **K90**: the .NET tests read the files, with no Node on that side. Each K-item named in the Task 5 text holds. `Every_invalid_file_has_its_expectation_and_back` and the TS name-match test make the expectation file the single source for both suites.

## Goldens, by contract element
| Golden | Covers |
|---|---|
| `valid/startEvent`, `timerStartEvent`, `endEvent`, `terminateEndEvent`, `timerCatchEvent`, `timerBoundaryEvent`, `nonInterruptingTimerBoundaryEvent`, `userTask`, `serviceTask` (`ext:type="sample"`), `exclusiveGateway`, `parallelGateway`, `subProcess` | the 12 `flowElements` kinds, one file each (timers `PT5M`) |
| `valid/connections-and-artifacts` | `bpmn:SequenceFlow` (conditional from a task and from a gateway, default), `bpmn:Association`, `bpmn:TextAnnotation`, `bpmn:Group`, `bpmn:Participant`, `bpmn:Lane` |
| `resaved/bpmnjs-leave-request`, `bpmnjs-purchase-order` | the two Core fixtures, saved again; the same process and `ext:` values |
| `invalid/missing-handler-type` | `MissingHandlerType` on the service task |
| `invalid/no-outgoing-flow` | `NoOutgoingFlow` |
| `invalid/invalid-condition` | `InvalidExpression` on the flow (drawable in the UI) |
| `invalid/invalid-timer` | `InvalidTimer` (drawable in the UI) |
| `invalid/condition-after-parallel-gateway` | `ConditionOnParallelGateway` on the flow |
| `invalid/default-flow-from-task` | `InvalidDefaultFlow` on the task |
| `invalid/timer-start-in-subprocess` | `UnsupportedElement` on the timer start |
| `invalid/unsupported-script-task` | `UnsupportedElement` on the script task |

I wrote the eight expectations by reading the parser, before running it; the parser agreed on the first run.

## RED evidence
- `engineClient.test.ts`: the empty-errors row failed (`kind: "invalid"`). `token.test.ts`: `forgets the token...` failed (`expected 'header.payload-secret.signature' to be ''`). `deploy-ui.test.ts`: green at once; red under the mutation above.
- `ModelerContractTests` `Unsupported_kinds_are_refused`: green at once (no engine change); red under the contract mutation above.
- `ModelerRoundTripTests` before the csproj link: 7 failed (`No data found for ...Valid_modeler_file_parses`, `Collection was empty`, `No valid file holds 'bpmn:SequenceFlow'`).
- `roundtrip.test.ts` under `CI=true` with no goldens: all sample, resaved and invalid golden tests failed (`Snapshot ... mismatched`), and `has a drawing for each expectation` failed. After the `.errors.json` files and `-u`, 2 real failures were my drawing code (a flow id clash `sub-end`; a stale root after drawing a pool), both fixed.
- Mutations, each restored: `SampleValues.timer` `PT5M` to `PT6M` (4 timer goldens red); a golden without `ext:type` (`Valid_modeler_file_parses` red); an expectation with the wrong code (`Invalid_modeler_file_has_exactly_the_expected_errors` red); `ext-moddle.json` type `Integer` (`Moddle_properties_are_strings` red).

## Verification
| Command | After commit 1 | After commit 2 |
|---|---|---|
| `npm run typecheck` | 0 errors | 0 errors |
| `npm test` (unit + browser, Edge, headless) | 15 files, 261 passed | 16 files, 295 passed; same under `CI=true` |
| `npm run build` | OK | OK |
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors | 0 warnings, 0 errors |
| Core | 948 passed | 972 passed (948 - 4 + 1 + 27) |
| Integration | not run | not run |

## Deviations and notes
1. Minor 2 needed no code change (see above); only the test was added.
2. The plan's `toMatchFileSnapshot` works in browser mode as the pre-flight probed. The paths are relative to the test file.
3. The invalid "marks exactly" test draws the sample itself instead of reading the golden, so a first `test:update` run does not depend on files written in the same run. The golden test proves the drawing equals the golden.
4. The Integration suite was not run: no `Engine.Api` or Integration change; `ModelerFiles.cs`, which that project links, grew and the slnx builds clean.
5. `Types_outside_the_contract_are_refused` (4 inline rows) was removed; `Unsupported_kinds_are_refused` includes those four.
6. Git warns LF to CRLF on non-golden new files (`core.autocrlf`), as before. The goldens are `i/lf w/lf`.
7. A first Bash call of mine used a stray `cp` to a path outside the worktree (denied; nothing was copied).
8. Not looked at by eye: the composite's layout (the lane geometry bpmn-js made is odd but valid).
