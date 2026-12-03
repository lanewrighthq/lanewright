# Pre-flight consistency scan: Plan 4 (modeler)

Plan: `docs/superpowers/plans/2026-12-02-modeler.md` (5 tasks, 614 lines, uncommitted). Owner decisions D1–D6 approved on 2026-12-02 as recommended.
Authority: spec `docs/superpowers/specs/2026-11-28-bpmn-engine-design.md` (§2, §3, §5.1, §5.7, §5.8, §5.9), roadmap Plan 4, `src/Engine.Core/CONTRACT.md`, `modeler/ext-moddle.json`, the parser in `src/Engine.Core/Parsing/`, the API in `src/Engine.Api/`, `docs/operations/engine-host.md`, Plan 3 rulings Q0–Q11 (`.superpowers/sdd/2026-11-29-engine-api/rulings.md`), Plan 3 final review "For Plan 4 (modeler)", Plan 1 hand-over (`plan1-kararlar.md:95`).
Date: 2026-12-02. Machine: Windows 11, Node v24.14.1, npm 11.11.0, .NET SDK 10.0.404, Microsoft Edge 158.0.4370.45. Base `7eda467`. Mode: read-only. I wrote only this file. Probes ran in the scratchpad (`…/scratchpad/plan4-probes/`); the .NET probe compiled `Engine.Core` and `Engine.Expressions` into their own (ignored) `bin/obj` folders. No tracked file changed.

Method notes:
- I read every name, signature and default the Interfaces blocks assume in the C# source (table C) and in the installed npm packages' source and `.d.ts` files. Plan lines are `plan:<n>`.
- **npm probe** (`plan4-probes/npm`, `.npmrc` as in the plan: `engine-strict`, `save-exact`, `ignore-scripts`): `npm install` of the ten D1 packages at their exact versions, then Vitest (Node + browser projects), `tsc`, `vite`, `vite build`, `vite preview`.
- **.NET probe** (`plan4-probes/dotnet`, the repo's `nuget.config` and `global.json`, project references to `src/Engine.Core` and `src/Engine.Expressions`, no package): runs the real `BpmnParser` + `ExpressionCompiler` on files saved by the real modeler.
- **Proxy probe:** a Node stub server on 127.0.0.1:51732 behind Vite 8.3.8's `server.proxy` on :51731. I stopped both (and the preview/dev servers on :51741/:51742) by their PIDs. No database was created; the engine host was not started.
- Probe results in short (table N has the details):
  - **Install:** no ERESOLVE; 151 packages; the three peers are exactly `camunda-bpmn-js-behaviors` 1.18.0, `camunda-bpmn-moddle` 8.0.2, `zeebe-bpmn-moddle` 2.0.1; none is imported by `bpmn-js-properties-panel`'s ESM entry. **`npm audit`: 0 vulnerabilities** (0 high, 0 critical). **No package in the tree has an install script** (`npm query` on pre/post/install). The lock file holds the Linux and Windows native bindings of rolldown and lightningcss, so `npm ci` works on both.
  - **Browser:** Vitest 5.1.2 browser mode with `@vitest/browser-playwright` and `launchOptions: { channel: 'msedge' }` ran headless on the installed Edge (user agent `… Edg/158.0.0.0`). Nothing was downloaded.
  - **Types:** TS 6.0.3 with the plan's options type-checks `bpmn-js/lib/Modeler` (options `moddleExtensions`, `propertiesPanel`, `additionalModules`), diagram-js types, `ReplaceOptions`, `vite/client`, `vitest/browser` and the JSON import. The only errors were TS7016 for `bpmn-js-properties-panel` and `@bpmn-io/properties-panel`, as the plan says.
  - **Moddle:** bpmn-js loads `ext-moddle.json`; `getPackage('ext').uri` is `urn:bpmn-engine:ext:1.0`. `saveXML` writes `xmlns:ext="urn:bpmn-engine:ext:1.0"` once and every `ext:` attribute. **But** the `Integer` type rewrites `ext:retries` on import (H2).
  - **Round trip:** a diagram drawn with the real modeler parsed with the real C# parser (success, 7 nodes, 6 flows). It had ext attributes, a markup name, a condition with `>` and `&&`, a default flow, a timer `PT5M`, and a group with its `bpmn:category`. Both Core fixtures, resaved by the modeler, also parse (6/5 and 12/12 nodes/flows, as the originals).
  - **Panel:** the group ids are `general`, `documentation`, `timer`, as the plan says. A provider registered at priority 500 sees them. DOM `data-group-id` is `group-<id>`. `TextFieldEntry` passes invalid values to `setValue` (H6).
  - **Menus:** palette, context pad and replace header ids are as the plan says. The replace entries have no `target` (H1). No `bpmn-append` or `bpmn-create` provider exists (H3). A direct paste skips the create rules (H4). A drawn element keeps a random business-object id unless one is given (H5).
  - **Proxy:** a 4 MiB multipart POST (4,192,477 bytes) is forwarded with `Content-Length` and `Authorization`. `Location` and `Retry-After` come back. The prefix also catches `/engine-api-other/…` (H12).
  - **CSP:** the plan's CSP meta, on both the dev page and the built `dist/` page, gives no CSP violation while the modeler, the panel and a context pad render. Vite's build emits one external module script and no inline script.
  - **File snapshots** work in browser mode. Under `CI=true` a missing one fails and is not written.
- I did not run the repo's suites. "OK" means nothing was found for that row; "H*n*" points to a finding.

---

## A. Task pairs that share a file or an interface (20 rows)

| # | Tasks | Earlier task produces → later task consumes | Result |
|---|---|---|---|
| A1 | T1–T2 | `createModeler` default module list → T2 adds `EnginePropertiesModule` (plan:210, 328) | OK. T2 lists `createModeler.ts` under Modify |
| A2 | T1–T2 | `extPropertiesFor`, `ExtProperty.type: 'String' \| 'Integer'` → `validateExtValue`, `toStoredValue`, `fieldText` | OK as an interface; the `Integer` type is the cause of H2 |
| A3 | T1–T2 | `src/types/bpmn-io.d.ts` → T2 declares `TextFieldEntry`, `TextAreaEntry`, `isTextFieldEntryEdited`, `isTextAreaEntryEdited`, `useService` | OK. All five are exported by the installed packages. `setValue` semantics: H6 |
| A4 | T1–T2–T5 | `ModelerFiles.Json/RoundTrip` + csproj links (`Fixtures/Modeler/…`) → C# contract and round-trip tests | OK. Stale copies: H20 |
| A5 | T1–T3 | `createModeler` defaults → `RestrictModule` | OK |
| A6 | T1–T4 | `dom.ts` (`el`, `clear`), `messages.ts` → `errorPanel`, `toolbar`, `app` | OK |
| A7 | T1–T4/T5 | `newDiagramXml` (fixed ids) → "New" in `app.ts`, goldens | OK for the new diagram itself. Elements drawn later get random ids: H5 |
| A8 | T1–T2…T5 | `mountModeler(xml?, modules?)`, auto-destroy → every browser test | OK |
| A9 | T1–T4 | guard tests (no storage, no `innerHTML`) → token and error list | OK. Node-side token test is vacuous: H13 |
| A10 | T2–T3 | `conditionApplies` → reads `sequenceFlows` in T3; the popup filter reads the same section | Two consumers, two predicates: H16 |
| A11 | T2–T3–T4 | `contract.ts` extended section by section | OK. Each task lists `contract.ts` and the JSON under Modify |
| A12 | T2–T5 | `requiredAttributes` → goldens fill `ext:type="sample"` | OK if `drawSample` reads the contract rather than a literal list |
| A13 | T3–T5 | `drawSample`, `shapeOf`, "fixed ids and positions" → byte-exact goldens | Ids are not fixed by `createShape({ id })`: H5 |
| A14 | T3–T5 | `contract.flowElements` → `it.each` in the round-trip test; C# coverage test | OK |
| A15 | T3 (rules) – T5 (invalid files) | invalid samples drawn "with `modeling` directly, bypassing the UI's limits" | OK. `modeling.createShape`/`connect` consult no rule (verified: the probe drew a script task while a rule refused it) |
| A16 | T4–T5 | `showDeployErrors(errors: DeploymentError[])` ← `invalid/*.errors.json` (`elementId`, `code` only) | `DeploymentError.message` is required; the browser test must add a message when it builds "the 422 shape". Say so in T5 |
| A17 | T1–T4 | `vite.config.ts` (T1) → proxy (T4) | OK. Key and env loading: H12 |
| A18 | T4 – Plan 3 API | `DeployOutcome` mapping ↔ statuses the endpoint really sends | Missing rows (400, 415, 403 `invalid-identity`): H15 |
| A19 | T4 – Integration tests | `ModelerContractTests` "needs no database" | The assembly fixture starts one: H9 |
| A20 | T1/T5 – repo files | `.gitignore` (T1), `.gitattributes` (T5) | OK; `.vitest/` missing: H11 |

## B. Each task against itself (5 rows)

| # | Task | Result |
|---|---|---|
| B1 | T1 skeleton | **Tests:** the five browser tests match the Rules. `reads ext:retries as a number` pins the coercion that H2 removes. The guard test "spells no ext attribute name" must handle `type` (a moddle name and a common word): H18. **Files:** complete for the code. `.gitignore` lacks `modeler/.vitest/`: H11. **C#:** `ExtensionAttributes` is `private static readonly` today (ProcessReader.cs:156); the three facts fail to compile as Step 2 says |
| B2 | T2 properties | **Tests:** `refuses retries…` and `marks a service task without type…` hold only if `setValue` ignores a call that carries a validation error: H6. `keeps only the general, documentation and timer groups` matches the probe: a timer catch event gives general, documentation, timer, and a user task gives general, documentation. `Required_attributes_are_the_parsers` checks only `MissingHandlerType`: H7. **Files:** complete |
| B3 | T3 restrict | **Tests:** `offers only supported kinds in the append menu` has no menu to test (H3). `offers only supported kinds in every replace menu` cannot read `entry.target` (H1). `rules refuse to … paste` fails if the paste is direct (H4). The palette, context-pad, header and sequence-flow rows match the probe's ids. **Files:** complete |
| B4 | T4 open/save/deploy | **Tests:** `keeps the token in memory only` runs in Node, where `localStorage` is `undefined` (H13). `deploy-ui.test.ts` mounts "the app with a stubbed client", but `app.ts` has no interface in Produces: give it one (`mountApp(host, { client, token })`). **Files:** `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj` (the link) is not listed (H9) |
| B5 | T5 round trip | **Tests:** byte-exact goldens need H5. The `toMatchFileSnapshot` fallback the plan anticipates is not needed (probe: works in browser mode, `CI=true` fails on a missing file). **Files:** complete. Step 4's proof ("change `retries` to `String` → red") changes with H2 |

## C. Interface blocks that name existing types, files or endpoints (12 rows)

| # | Task | Existing names used | Result |
|---|---|---|---|
| C1 | T1 (C#) | `ProcessReader.ExtensionAttributes` (`IReadOnlyDictionary<string, string[]>`, `userTask` → assignee, candidateGroups, formKey; `serviceTask` → type, retries; ProcessReader.cs:156–160), `BpmnNamespaces.Extension` (internal, BpmnNamespaces.cs:10), `Fixtures.Read` (Harness/Fixtures.cs:6), `InternalsVisibleTo Engine.Core.Tests` (Engine.Core.csproj:4) | OK. Names and order equal `ext-moddle.json` |
| C2 | T2 (C#) | `ServiceTask.DefaultRetries/MinRetries/MaxRetries` = 3/1/100 (FlowNodes.cs:42–48), `ParseErrorCodes.MissingHandlerType` (ParseResult.cs:36), `BpmnXml.Wrap` | OK |
| C3 | T4 (C#) | `EngineRoles.Admin/Deployer` (EngineRoles.cs), `EnginePolicies.Deploy` = Admin, Deployer (EnginePolicies.cs:257), `ApiErrors.All`, `ApiErrors.InvalidDefinition` (ApiErrors.cs:27, 35) | OK. The test repeats the policy's roles instead of reading the policy: H8 |
| C4 | T4 (API) | `POST /deployments` (DeploymentEndpoints.cs:73), part `file` (`private const FileField`, :64), 201/200 `DeploymentResponse(id, key, version, isNewVersion, timerStarts)` (Deployments.cs), 422 `invalid-definition` + `errors[{ elementId, code, message }]` (:130–133), 413/415 (:79–80), body limit 4 MiB (ApiOptions.cs:17) | OK. The endpoint also sends 400 `invalid-request` (not UTF-8/16, no `file` part, malformed form; :87–124) and 415: H15 |
| C5 | T4 (API) | `GET /me` → `CallerResponse(tenantId, userId, groups, roles)`, policy `engine.tasks` (MeEndpoints.cs:203–208; Identity.cs) | OK |
| C6 | T4 (API) | problem shape: `code`, `traceId` (ApiProblem.cs:15; ProblemShaping.cs:52), `Retry-After` 5 on `database-unavailable` (ProblemCatalog.cs:24, 64–67), 401 `unauthenticated` from the JWT challenge (JwtSetup.cs:34–42), always `application/problem+json` (Q8; ProblemWriter.cs:18) | OK. 403 also means `invalid-identity` (ProblemCatalog.cs:39): H15 |
| C7 | T4 (host) | `http://localhost:5080` (Engine.Host `launchSettings.json`) | OK |
| C8 | T5 (C#) | `BpmnParser(IExpressionCompiler)`, `ExpressionCompiler`, `ParseError(ElementId, Code, Message)`, codes for the invalid set (`MissingHandlerType`, `NoOutgoingFlow`, `InvalidExpression`, `InvalidTimer`, `ConditionOnParallelGateway`, `InvalidDefaultFlow`, `UnsupportedElement` ×2), the two Core fixtures | OK. "invalid-condition" is code `InvalidExpression` (ValueReader.cs:96–99) |
| C9 | T1, T2 (npm) | `bpmn-js/lib/Modeler` options; `moddle.getPackage`; `BpmnPropertiesPanelModule`, `BpmnPropertiesProviderModule`, `useService` (bpmn-js-properties-panel ESM exports); `propertiesPanel.registerProvider(priority, provider)` (its `index.esm.js:1740`); `TextFieldEntry`, `TextAreaEntry`, `isTextFieldEntryEdited`, `isTextAreaEntryEdited`; Preact at `@bpmn-io/properties-panel/preact` and `…/preact/hooks` (types shipped there) | OK. The panel CSS is `@bpmn-io/properties-panel/dist/assets/properties-panel.css`; `bpmn-js-properties-panel` ships none. `ModuleDeclaration` exists only in `didi` (a transitive package): H21 |
| C10 | T3 (npm) | palette ids `hand-tool`, `lasso-tool`, `space-tool`, `global-connect-tool`, `tool-separator` (group `tools`), `create.*`; context pad `append.end-event`, `append.gateway`, `append.append-task` (`bpmn:Task`), `append.intermediate-event` (`bpmn:IntermediateThrowEvent`), `replace`, `append.text-annotation`, `connect`, `delete`; header `toggle-parallel-mi`, `toggle-sequential-mi`, `toggle-loop`, `toggle-non-interrupting` | OK (probe) |
| C11 | T3 (npm) | popup providers `bpmn-replace`, `bpmn-append`, `bpmn-create`; entry `target` | Only `bpmn-replace` exists (H3). Entries are `{ label, className, action }` (H1) |
| C12 | T3/T4 (npm) | `RuleProvider.addRule(actions, priority, fn)`, rules `shape.create`, `elements.create`, `connection.create`, `connection.reconnect`, `element.copy`; `bpmnRules.canConnect`; `canvas.findRoot/setRootElement/scrollToElement/addMarker/removeMarker`; overlays with an `HTMLElement` | OK. `rules.allowed('connection.create')` between two pools answers `{ type: 'bpmn:MessageFlow' }`, so `SupportRules` can ask `bpmnRules.canConnect` and test `type`. Direct paste: H4 |

### Library behaviors the plan relies on (probed; 18 rows)

| # | Assumption (plan) | Probe result | Result |
|---|---|---|---|
| N1 | D1 versions install together, exact, no ERESOLVE (plan:36–51) | Clean; peers as listed; publish dates 2026-04-16 (TS) to 2026-11-25 (Vitest) | OK |
| N2 | `npm audit` | 0 vulnerabilities of any level | OK |
| N3 | "none of the D1 packages has an install script" (plan:90) | None in the whole tree | OK |
| N4 | Edge channel, no download (plan:49, K89) | Edge 158.0.4370.45 installed; tests ran on it headless | OK |
| N5 | Vitest 5 browser + Node projects in one config | `projects` with `playwright({ launchOptions: { channel } })` works | OK |
| N6 | `import.meta.glob('/src/**/*.ts', { query: '?raw', … })` in the Node project (plan:220) | Returns every file's text (it leaves out only the importing file) | OK |
| N7 | `toMatchFileSnapshot` in browser mode; `CI=true` refuses to write (plan:545) | Both hold | OK |
| N8 | `server.fs.allow` lets a browser test import `tests/Engine.Core.Tests/Fixtures/*.bpmn?raw` (plan:100) | Works; fixture text arrives with CRLF (autocrlf), `saveXML` writes LF | OK |
| N9 | Types: bpmn-js/diagram-js ship them; the panel packages do not (plan:92) | Exactly so (TS7016 ×2 only) | OK |
| N10 | `saveXML` keeps `ext:` attributes, declares `xmlns:ext` once | Yes; a misplaced `ext:assignee` on a gateway is kept as written and gives the import warning `unknown attribute <ext:assignee>` | OK |
| N11 | `ext:retries` read as a number, "an imported NaN integer as ''" (plan:231, 288) | `"2.5"`→2, `"1e2"`→1, `"5x"`→5, `"07"`→7, `"abc"`→NaN, `""`→NaN; written back as `2`, `1`, `5`, `7`, `NaN`, `NaN` | H2 |
| N12 | `modeling.updateProperties(el, { 'ext:x': v })` is one undoable command; `undefined` removes the attribute | Both hold | OK |
| N13 | Modeler-saved XML passes the C# parser (Task 5) | Yes, including the condition `${amount > 100 && ok}`, default flow, timer, group + category, markup name | OK |
| N14 | Base provider groups and the lower-priority updater (plan:287) | As planned; `data-group-id="group-general"` etc. | OK |
| N15 | Invalid value "shown with its error and not written" (plan:289) | `TextfieldEntry` calls `setValue(newValue, newValidationError)` even when invalid (`@bpmn-io/properties-panel/dist/index.esm.js:2468`) | H6 |
| N16 | Vite proxy: 4 MiB multipart, `Authorization`, `Location`, `Retry-After` (D2 b) | All pass; `Content-Length` kept, no chunking | OK; prefix: H12 |
| N17 | CSP meta does not break bpmn-js, the panel or Vite (plan:97) | No CSP violation in dev or in the built page (one 404, the missing favicon) | OK |
| N18 | `vite build` | Builds; warns that a chunk is over 500 kB (a warning, not an error) | OK |

## D. Hand-over items into Plan 4 → the task that implements each (22 rows)

| # | Item (source) | Implemented by | Result |
|---|---|---|---|
| D1 | Draws only the elements the engine runs (roadmap output; spec §5.8 last bullet) | T3 palette, menus, rules | OK after H1, H3, H4 |
| D2 | Edits the `ext:` fields (roadmap output, task 2; spec §5.8 bullet 1) | T2 | OK after H2, H6 |
| D3 | Deploys to the engine (roadmap output, task 4) | T4 `engineClient.deploy` | OK |
| D4 | Skeleton: Vite + TS, bpmn-js, panel, `ext-moddle.json` loaded (roadmap task 1) | T1 | OK |
| D5 | Open/save XML, highlight refused elements (roadmap task 4; spec §5.8 bullet 3) | T4 | OK |
| D6 | Round trip through the parser as a CI test (roadmap task 5) | T5 + documented commands (no pipeline exists) | OK; the plan reports the missing pipeline as the owner's call |
| D7 | Roadmap dependency: Plan 4.4 needs the deployment endpoint | `POST /deployments` exists at `7eda467` (DeploymentEndpoints.cs:73) | OK |
| D8 | Spec §5.8: the five `ext:` attributes; `ext:inputs/outputs` "if needed" | `ext-moddle.json`; inputs/outputs out of scope (plan:611) | OK |
| D9 | Spec §5.8: the panel shows only engine fields | T2 K96 (base groups filtered, condition entry added) | OK |
| D10 | Spec §5.7 phase-1 list | `flowElements` has all 12 kinds (none/timer start, none/terminate end, user, service, exclusive with default, parallel, timer catch, timer boundary ×2, embedded sub-process) | OK |
| D11 | Spec §5.9: deploy needs `engine-admin` or `engine-deployer` | T4 `deployRoles` (+ C# test) | OK; H8 on how the test reads them |
| D12 | Spec §2 anti-goal: no unsupported element accepted silently | T3 rules; T4 lists what deploy refuses | Message flows dropped by the parser (plan:609, owner's call; reproduced: a collaboration with a `messageFlow` parses with success). H2 is a second silent change |
| D13 | Spec §3: bpmn-js + properties panel + own moddle | D1 table | OK |
| D14 | Plan 3 final review #1: no CORS; same-origin proxy or CORS with `Location`, `Idempotent-Replayed`, `Retry-After` | D2 b, T4 proxy | OK (probe: headers pass) |
| D15 | Plan 3 final review #2: `GET /me` for roles; 422 `errors[]` bounded | T4 `me()`, `canDeploy`; error list (≤ 101) | OK |
| D16 | Plan 3 final review #2: "decide M9 before the page reads `errors[].code`" | Decided in Plan 3's fix round: `OpenApiSetup.CodesNote` (problem `code` kebab-case, `errors[].code` PascalCase from the engine) | OK. The plan does not cite it; `.errors.json` uses the PascalCase engine codes, consistent with it |
| D17 | Plan 3 final review #3: `assignee=me` alias | Not modeler scope (no inbox UI, spec §2 non-goal) | N/A |
| D18 | Plan 3 review DRY D4: numbers inside texts come from constants | Global "Text" constraint, `fieldText.ts` | OK |
| D19 | Q8: every pipeline error is problem+json; `detail` fixed for framework refusals | T4 `readProblem`, fixed messages; engine messages shown only for 422 | OK |
| D20 | G9 / Q11: Kestrel refusals and health bodies are not problem+json | T4: non-problem body → fixed message | OK; H15 for status-first mapping |
| D21 | Plan 1 hand-over: "Plan 4'te modeler'dan yeniden üretilecek fixture'lar" (`plan1-kararlar.md:95`) | T5 `resaved/*.bpmn` (probe: both resave and parse) | OK |
| D22 | Q1: work in the controller's worktree, never switch branches | plan:101 suggests `feat/modeler` | H19 |

Rows checked: A 20 + B 5 + C 12 + N 18 + D 22 = **77**.

---

## Findings and proposed rulings

Each ruling is worded to paste into task briefs. "If wrong" is the cost if the ruling is the wrong call.

### High

**H1 — Task 3: the replace-menu entries have no `target`, so the planned filter cannot work.**
- Evidence: the plan drops "every entry whose `target` fails `isAllowedTarget`" (plan:386). In bpmn-js 18.33.1, `ReplaceMenuProvider.prototype._createEntry` returns `{ label, className, action }` (`bpmn-js/lib/features/popup-menu/ReplaceMenuProvider.js:458–480`).
- Probe: every entry of a user task's replace menu has exactly the keys `label, className, action`. The entry key is the option's `actionName` (`replace-with-service-task`, …). The targets are in `bpmn-js/lib/features/replace/ReplaceOptions.js`: exported arrays of `{ actionName, target }` and the map `TYPED_EVENT`, with typings (`ReplaceOptions.d.ts`).
- Why it matters: read literally, `entry.target` is `undefined`, so every entry is dropped or none is. The test "every replace entry's target passes `findKind`" cannot be written.

*Ruling:*
- "`matches.ts` builds one map from action name to target, from every option in `bpmn-js/lib/features/replace/ReplaceOptions` (all exported arrays plus the values of `TYPED_EVENT`).
- The replace filter keeps an entry only if its key is in that map and the target passes `isAllowedTarget`. An unknown key is dropped: the filter is a whitelist.
- The sequence-flow entries (`replace-with-default-flow`, `replace-with-conditional-flow`, `replace-with-sequence-flow`) are decided by the `sequenceFlows` rule (H16).
- `findKind` ignores `isExpanded` (a DI property: expanded and collapsed sub-processes are the same XML for the engine) and `eventDefinitionAttrs`.
- The test takes the target from the same map by the entry's key."

*If wrong:* none. The map is bpmn-js's own data.

**H2 — Tasks 1–2 (and K102): the `Integer` type of `ext:retries` makes the modeler rewrite imported values.**
- Evidence: `ext-moddle.json:23` (`"type": "Integer"`). Task 1 pins it: `reads ext:retries as a number` (plan:231) and `Retries_is_the_only_integer_attribute` (plan:242). K102 says "Imported diagrams are never rewritten" (plan:605).
- Probe, moddle import then `toXML`:

  | Written | Read | Saved | Engine on original | Engine on saved |
  |---|---|---|---|---|
  | `2.5` | 2 | `2` | `InvalidAttribute` | success, 2 retries |
  | `1e2` | 1 | `1` | `InvalidAttribute` | success, 1 retry |
  | `5x` | 5 | `5` | `InvalidAttribute` | success, 5 retries |
  | `""` | NaN | `NaN` | success, default 3 | `InvalidAttribute` |

  Engine results are from the .NET probe (ValueReader.cs:17–21 treats a blank as absent; :49–50 uses `NumberStyles.None`).
- With `"type": "String"`, the same probe reads and writes all six values unchanged.
- Why it matters: opening and saving a file changes what it deploys, with no warning. A refused file becomes deployable with another value, and a valid one becomes refused. That is against K102 and the spirit of spec §2's anti-goal.

*Ruling:*
- "`modeler/ext-moddle.json`: `retries` becomes `"type": "String"`. This is the one change to that file. The engine is unaffected: the parser reads attribute text.
- Integer-ness lives in `engine-contract.json` `integerRanges` only. `ExtProperty.type` is `'String'`. The panel validates a value as a whole number in range when the contract has a range for its qualified name. The panel stores the text as typed (trimmed; blank removes the attribute).
- Task 1: `reads ext:retries as a number` becomes `keeps ext:retries as written`, with rows `"5"`, `"2.5"`, `""`, `"abc"` round-tripping byte for byte. `Retries_is_the_only_integer_attribute` becomes `Moddle_properties_are_strings`, and `Integer_ranges_are_the_engines` (Task 2) keeps the range check.
- Task 5 Step 4's proof uses another mutation, for example renaming `formKey` → `Moddle_attributes_are_the_parsers` fails."

*If wrong:* the panel compares strings, not numbers; nothing else.

### Medium

**H3 — Task 3: bpmn-js 18.33.1 has no `bpmn-append` or `bpmn-create` popup menu.**
- Evidence: plan:25, 386, 387 ("the generic append menu (filtered above)"), test `offers only supported kinds in the append menu` (plan:409).
- Probe: `popupMenu` has one provider for `bpmn-replace`, none for `bpmn-append` or `bpmn-create`. Only `ReplaceMenuProvider` registers with `popupMenu` in `bpmn-js/lib` (plus `align-elements`). Those menus come from `bpmn-js-create-append-anything`, which is not in D1. The context pad's `append.*` entries are fixed actions, not a menu.

*Ruling:*
- "The popup filter registers for `bpmn-replace` only.
- Replace the test `offers only supported kinds in the append menu` with `has no append or create menu`: `popupMenu.isEmpty(element, 'bpmn-append')` and `popupMenu.isEmpty(element, 'bpmn-create')` are true for a task. If a bpmn-js upgrade adds them, the test fails and the filter is extended then.
- The context-pad test (plan:408) covers appending."

*If wrong:* none.

**H4 — Task 3: a direct paste skips the create rules; `SupportRules` also needs `element.copy`.**
- Evidence: the rules cover `shape.create` / `elements.create` (plan:388). The test pastes a copied `scriptTask` (plan:410).
- `CopyPaste.paste({ element, point })` goes to `_paste` → `modeling.createElements` (diagram-js `CopyPaste.js:274–275, 388`) without asking any rule. Only the interactive paste (`create.start`) asks `elements.create`.
- Probe: with a priority-3000 rule refusing a script task for both actions, `copyPaste.copy([legacy])` then `copyPaste.paste({ element: root, point })` raised the script tasks from 1 to 2.

*Ruling:*
- "`SupportRules` also answers `element.copy`: `false` for an element that fails `isAllowedShape` and is not a connection or artifact the contract lists. A copied tree then never holds it, whatever the paste path.
- The test copies `legacy` and asserts that the clipboard tree has no element for it (`copyPaste.copy` returns the tree), then pastes both ways (direct and through `create`): no new script task.
- Moving a timer start event into a sub-process (`elements.move`) is not refused. The engine names it at deploy (`UnsupportedElement`, ProcessReader.cs:321–327). Accepted."

*If wrong:* users cannot copy an imported unsupported element. They can still delete or replace it.

**H5 — Tasks 3 and 5: the drawn diagrams get random ids, so the goldens are not deterministic.**
- Evidence: `drawSample` promises "fixed ids" (plan:379, 127) and Task 5 compares byte for byte (plan:545).
- In bpmn-js, `elementFactory.createShape({ type, id })` sets only the element's id; the business object gets `bpmnFactory.create(type)` (ElementFactory.js:155–164).
- Probe:
  - The element `user` was saved as `Activity_1ee4j5y`.
  - `appendShape` adds flows such as `Flow_1arzrfy`.
  - `modeling.connect(a, b, { id })` keeps `Flow_0rnb0ln`.
  - `eventDefinitionType` creates `TimerEventDefinition_0gvpwi6`.
  - A group creates `Category_1uj0zva` / `CategoryValue_05emv4b`.
  - With `businessObject: bpmnFactory.create(type, { id })` for shapes and flows, and explicit event-definition ids, two drawings gave the same XML except for the one event definition created through `eventDefinitionType`.
- Why it matters: every golden changes on each run, and the highlight tests look ids up by the business-object id the engine reports.

*Ruling:*
- "`draw.ts` creates every element with an explicit business object: shapes `elementFactory.createShape({ type, businessObject: bpmnFactory.create(type, { id, … }) })`; flows `modeling.connect(a, b, { type: 'bpmn:SequenceFlow', businessObject: bpmnFactory.create('bpmn:SequenceFlow', { id }) })`; event definitions created with an id (`<node id>-timer`) and passed in `eventDefinitions`, not through `eventDefinitionType`. It never uses `appendShape`.
- For a group, the test sets the ids of its `categoryValue` and `category` with `modeling.updateModdleProperties`.
- A unit-level helper test asserts that a saved golden contains no id matching `/"[A-Za-z]+_[0-9a-z]{7}"/`. The palette (Task 3) keeps bpmn-js's random ids for users: that is not a golden."

*If wrong:* none.

**H6 — Task 2: `TextFieldEntry` passes invalid values to `setValue`.**
- Evidence: "An invalid value is shown with its error and **not** written" (plan:289).
- In `@bpmn-io/properties-panel` 3.60.2, `TextfieldEntry.onInput` computes `validate(newValue)` and then always calls `setValue(newValue, newValidationError)` (`dist/index.esm.js:2468`; the same in the text area and number entries).
- It re-validates the stored value in an effect keyed on `[value, validate]`. A `validate` that is a new function on every render can clear the error shown for a value that was not stored.

*Ruling:*
- "The entry's `setValue(value, error)` returns without a command when `error` is set.
- `validate` and `setValue` are stable per element and property (`useCallback`, or functions built once outside the component).
- `refuses retries that are not whole numbers in range` also asserts that the error text stays visible after the refused input, and that `commandStack.canUndo()` is unchanged."

*If wrong:* none.

**H7 — D4 / K87: the contract-to-engine checks miss three sections, and engine-to-contract drift for element kinds is not caught.**
- Evidence:
  - `sequenceFlows` (defaultFrom, noConditionFrom) and `notInSubProcess` are never compared with the parser. The Task 3 note covers only `flowElements`, `connections`, `artifacts` (plan:390). The invalid goldens test fixed examples drawn with `modeling` directly (plan:542), so an edit of `defaultFrom` to add `bpmn:UserTask` stays green.
  - `Required_attributes_are_the_parsers` looks only for `MissingHandlerType` (plan:323), so a new required attribute (for example on `userTask`) is not seen.
  - K87 accepts that a newly supported engine element stays invisible. Spec §5.7's phase 2 is exactly that drift (inclusive gateway, message events, call activity).
- Why it matters: D4's promise is "drift is a red `dotnet test`". It holds today for `ext:` names, ranges, roles and the problem code only.

*Ruling (all in `ModelerContractTests`, Core, by behavior, no Core change):*
- "`Sequence_flow_rules_are_the_parsers`: for each `flowElements` type that can have outgoing flows, parse a document with a default flow from it and one with a conditioned flow from it. Accepted ⇔ the type is in `defaultFrom` / not in `noConditionFrom`.
- `Kinds_not_allowed_in_a_sub_process_are_the_parsers`: each kind inside an embedded sub-process is refused ⇔ `notInSubProcess`.
- `Required_attributes_are_the_parsers` becomes: for each moddle-extended element, the bare element parses ⇔ `requiredAttributes` is empty for it; for each listed attribute, the element with all other ext attributes but that one is refused naming it.
- `Unsupported_kinds_are_refused`: the test holds the BPMN 2.0 flow-node local names and event-definition names (from the BPMN standard, not from the engine). For each (name, definition) pair the contract lacks, the parser reports `UnsupportedElement`. A newly supported element then fails the test until the contract lists it. K87's 'Cost if wrong' is closed."

*If wrong:* one list of BPMN standard names to maintain. It changes only with the BPMN standard.

**H8 — Task 4: API paths and the part name are typed in TS with no engine check; the role test repeats the roles.**
- Evidence: the Architecture says that "everything the modeler knows about the engine comes from two committed JSON files" (plan:7). But `routes.ts` holds `/deployments`, `/me` and `file` (plan:98, 130), and `FileField` is a `private const` in `DeploymentEndpoints.cs:64`.
- `Deploy_roles_are_the_deploy_policys` compares with `{ EngineRoles.Admin, EngineRoles.Deployer }` written in the test (plan:517), a third copy of the policy (EnginePolicies.cs:257).
- Why it matters: a rename on the API side gives a modeler that builds green and fails at runtime.

*Ruling:*
- "`engine-contract.json` gets `api: { deployments: "/deployments", me: "/me", filePart: "file" }` (Task 4). `routes.ts` reads them; only the base path stays a Vite setting.
- `Engine.Integration.Tests/Api/ModelerContractTests` checks them: `DeploymentEndpoints.FileField` becomes `internal` and gains `internal const string Path = "/deployments"`; `MeEndpoints` gains `Path` the same way. These are two modifier and constant changes in `Engine.Api`, with no behavior change; the plan's "one Core change" (K88) grows by these.
- The role test reads the policy itself: build `AddAuthorizationBuilder().AddEnginePolicies()` on a `ServiceCollection` (internal, visible to the integration tests) and compare `deployRoles` with the `RolesAuthorizationRequirement.AllowedRoles` of `EnginePolicies.Deploy`."

*If wrong:* two `Engine.Api` lines change for a test. The owner may prefer the routes to stay in TS; then say so in K-table.

### Low

**H9 — Task 4: the integration contract test needs the database, and the Files list misses its csproj.**
- `Engine.Integration.Tests` declares `[assembly: AssemblyFixture(typeof(PostgresFixture))]` (PostgresFixture.cs:6). xunit v3 builds assembly fixtures before any test of the assembly. Its `InitializeAsync` starts a container or uses `ENGINE_TEST_POSTGRES` and migrates a template database (:38–49). So "it needs no database" (plan:475) is wrong, and Step 2's filtered run needs Q5's mode.
- Task 4's Files list lacks `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj`.

*Ruling:* "Task 4 modifies `Engine.Integration.Tests.csproj`: link `../../modeler/engine-contract.json` as `Fixtures/Modeler/engine-contract.json` and link `../Engine.Core.Tests/Modeler/ModelerFiles.cs` as a `Compile` item, as the project already does for `BpmnXml.cs` and `Fixtures.cs`. Step 2 runs in Q5's mode (`ENGINE_TEST_POSTGRES`, the test executable with `-class`), and the report says so."
*If wrong:* none.

**H10 — Task 1: which package the panel CSS comes from.**
- plan:213 says "bpmn-js and panel CSS … from their `dist/assets` paths". `bpmn-js-properties-panel` ships no CSS. The panel's stylesheet is `@bpmn-io/properties-panel/dist/assets/properties-panel.css` (the path `bpmn-js-properties-panel`'s README names); a second, different file also exists at `@bpmn-io/properties-panel/assets/properties-panel.css`.

*Ruling:* "`createModeler.ts` imports exactly four stylesheets: `bpmn-js/dist/assets/diagram-js.css`, `bpmn-js/dist/assets/bpmn-js.css`, `bpmn-js/dist/assets/bpmn-font/css/bpmn-embedded.css` (the font as a `data:` URI, which the CSP allows) and `@bpmn-io/properties-panel/dist/assets/properties-panel.css`." (Probe: the same set, with the panel file taken from `assets/`, rendered under the CSP with no violation; I did not render the `dist/assets` variant.)
*If wrong:* a styling difference only.

**H11 — Task 1: Vitest's browser attachments are not ignored.**
- Vitest 5 writes failure screenshots and attachments to `<root>/.vitest/attachments/…` (probe). Nothing in `.gitignore` covers `modeler/.vitest/`.

*Ruling:* "Task 1 adds `modeler/.vitest/` to `.gitignore` with `modeler/dist/` and `modeler/.env*.local`."
*If wrong:* none.

**H12 — Task 4: the proxy key, env loading and the base default.**
- The string key `/engine-api` also matches `/engine-api-other/x`. The probe got that request proxied to the engine as `/-other/x`.
- `process.env.ENGINE_API_URL` is not filled from `.env` / `.env.local` files: Vite loads those only through `loadEnv`. `.env.example` (plan:473) suggests they work.
- The default `/engine-api` is typed in `vite.config.ts` and in `src/`.

*Ruling:*
- "`vite.config.ts` uses `defineConfig(({ mode }) => …)` with `loadEnv(mode, process.cwd(), '')` for both variables.
- The proxy key is the base with a trailing slash (`/engine-api/`), and `rewrite` strips exactly that prefix.
- The default base is one exported constant in `src/deploy/routes.ts`, imported by `vite.config.ts` (a Node-free module)."

*If wrong:* none.

**H13 — Task 4: token storage checks.**
- `keeps the token in memory only` runs in the Node project, where `globalThis.localStorage` and `sessionStorage` are `undefined` (probe). It passes whatever the code does.
- A `type="password"` input can trigger the browser's offer to save a password. The token would then be stored by the browser, against D3 a.

*Ruling:* "The storage assertion moves to the browser project (`localStorage.length === 0 && sessionStorage.length === 0` after set/get/clear and after a deploy). The token input has `autocomplete="off"`, no `name`, and no enclosing `<form>` (the CSP already has `form-action 'none'`). `docs/operations/modeler.md` tells users to decline a save-password prompt."
*If wrong:* none.

**H14 — Task 3: the palette's sub-process needs an inner start event.**
- A sub-process without a none start event is refused (`MissingStartEvent`; probe). bpmn-js's own palette adds one (`PaletteProvider.js:92–111`). The plan's palette entry uses `elementFactory.createShape({ type, eventDefinitionType })` (plan:385).

*Ruling:* "The `subProcess` palette entry creates the expanded sub-process with an inner none start event, as bpmn-js's `createSubprocess` does."
*If wrong:* none.

**H15 — Task 4: failure mapping by status first, and the missing statuses.**
- The endpoint also sends 400 `invalid-request` (no `file` part, malformed form, not UTF-8/16; DeploymentEndpoints.cs:87–124) and 415.
- 403 is also `invalid-identity` (ProblemCatalog.cs:39). A message about a missing role would be wrong there.
- A proxy in front can answer 401, 413 or 502 with HTML. The rule "anything else, including any non-problem body → unexpected" (plan:471) leaves open whether an HTML 413 is `too-large`.

*Ruling:* "The status decides the reason for 401, 403, 413 and 503, whatever the body. The body (if a valid problem) adds only `traceId`, and for 403 the code: `invalid-identity` → reason `identity` ('The token does not name a user or tenant the engine accepts.'). 400 and 415 → `unexpected`. 422 → `invalid` only with `code === invalidDefinition` and a valid `errors` array. Add rows for 400, 415, 403 `invalid-identity` and a 413 with an HTML body."
*If wrong:* one more `FailureReason` member.

**H16 — DRY map gaps.**
- `sequenceFlows` is interpreted twice: by `conditionApplies` (panel, plan:291, 389) and by the popup filter's sequence-flow entries (plan:386).
- These pieces are not in the map: `paletteLook` (palette and context pad), `newDiagramXml` (app "New", tests, goldens), and the kind signature written twice, in C# (plan:547) and in TS (`kindOf`).

*Ruling:*
- "`contract.ts` exports `mayHaveCondition(flow)` and `mayBeDefault(flow)`; the panel and the popup filter both call them.
- The DRY map lists `paletteLook` (3 → 3), `newDiagramXml` (1 → 4, 5) and the linked `ModelerFiles.cs` (1 → 4 integration).
- The C#/TS kind signature is an accepted cross-language pair: both state the same defaults (`cancelActivity` true, `triggeredByEvent` false), and Task 5's coverage test pins them."

*If wrong:* none.

**H17 — Windows and CI command forms.**
- `CI=true npm test` (plan:575) and `PLAYWRIGHT_CHANNEL=` (plan:550) are POSIX shell. In PowerShell, setting an empty variable removes it, so the channel stays `msedge`.
- `dotnet test --project … filtered to ModelerContractTests` (plan:521) has no filter syntax given. Under Microsoft.Testing.Platform (`global.json`), xunit v3 takes `--filter-class`; Q5 uses the executable with `-class`.

*Ruling:* "Commands are given for Git Bash, as written, plus PowerShell forms in `docs/operations/modeler.md` (`$env:CI='true'; npm test`). The CI recipe sets `PLAYWRIGHT_CHANNEL=chromium-default`, or another explicit non-empty sentinel that `vitest.config.ts` maps to 'no channel'. Filtered .NET runs use the test executable with `-class` (Q5)."
*If wrong:* none.

**H18 — Task 1: the guard test "spells no ext attribute name" meets `type`.**
- `type` is a moddle property name (`ext-moddle.json`) and a common word: `'type'` can occur legitimately (DOM `getAttribute('type')`, event types).
- The guard also has to allow `fieldText.ts` (plan:224–225).

*Ruling:* "The guard matches a quoted literal equal to a moddle property name, or to `ext:` + that name. It allows `src/properties/fieldText.ts` and nothing else. Code that needs the DOM attribute `type` sets it through `el()`'s attribute object key (not a quoted literal)."
*If wrong:* a renamed DOM call. None at runtime.

**H19 — Git: the suggested branch conflicts with Q1.**
- plan:101 suggests `feat/modeler`. Q1 says implementers commit in the controller's worktree on `claude/bpmn-project-review-4debd3` and never switch branches.

*Ruling:* "Q1 holds for Plan 4: work and commit on `claude/bpmn-project-review-4debd3`. Any `feat/modeler` branch is created and fast-forwarded by the controller with the owner's approval."
*If wrong:* none.

**H20 — Task 5: renamed or deleted goldens survive in `bin/`.**
- The linked goldens are copied with `PreserveNewest`. MSBuild never deletes an output file whose source is gone. `ModelerFiles.RoundTrip(folder)` lists the output folder (plan:205), so a renamed golden is parsed twice until `dotnet clean`.

*Ruling:* "`ModelerFiles.RoundTrip` lists the files from an MSBuild-generated list instead of the folder. Use an `AssemblyMetadata`, or a generated `Fixtures/Modeler/roundtrip.txt` written by a small target from the same item group. Otherwise the report states that a golden rename needs `dotnet clean`."
*If wrong:* a stale file is parsed; it passes or fails visibly.

**H21 — Typings: `ModuleDeclaration` is only in `didi`.**
- diagram-js and bpmn-js alias `import("didi").ModuleDeclaration` without exporting it (Diagram.d.ts:136, BaseViewer.d.ts:314). `didi` 12.0.0 is transitive and not in D1. `elementRegistry.get` returns `ElementLike`, which `canvas.findRoot` does not accept without narrowing (tsc TS2345 in the probe).

*Ruling:* "`src/types/bpmn-io.d.ts` defines `ModuleDeclaration` as `NonNullable<ConstructorParameters<typeof Modeler>[0]>['additionalModules']` element type (or its own minimal type). No import from `didi`. Registry lookups narrow to `Shape | Connection` before use."
*If wrong:* none.

---

## Must any approved package version or option (D1–D6) change?

No. All ten exact versions install together, audit clean, with no install script, and run as the plan needs on this machine (Edge 158, no download). D2 b (proxy), D3 a (pasted token), D4 c (committed contract), D5 (flat layout) and D6 (Node 24) hold.

Two rulings touch files outside the plan's stated change set, which the controller can rule on but the owner may want to see:
- H2: one line of `modeler/ext-moddle.json` (Plan 1's file).
- H8: two `internal` constants in `Engine.Api`. The plan's D2 b said "no API change"; these change no behavior.

## Not verified

- **The real engine through the proxy:** I used a stub server; no database was created and the host was not started. The Task 4 manual smoke (deploy 201/200, 403, a refused file with markers) is the implementer's.
- **xunit v3 assembly-fixture timing (H9):** by reading `PostgresFixture.cs` and my knowledge of xunit v3, not by running the integration executable. The permission to inspect the user-level environment for `ENGINE_TEST_POSTGRES` was denied, so I did not start that executable.
- **Linux CI path:** `npx playwright install chromium` (a download) and `PLAYWRIGHT_CHANNEL` empty were not run.
- **Browser password-manager behavior (H13):** not observed; it depends on the browser's heuristics.
- **Collapsed sub-process planes** (`canvas.findRoot` / `setRootElement` for an element in a drill-down plane): the methods exist; I did not draw that case.
- **The repo's suites:** not run (Core 934, integration 951 per the brief).
