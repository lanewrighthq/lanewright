# Plan 4 final whole-branch review (7eda467..db7a27e)

Reviewer: Fable/high, read-only. Scope: `review-7eda467..db7a27e.diff` (13 commits, 121 files, +10,279 lines).
Read in full at head: every file under `modeler/src/`, the configs (`package.json`, `.npmrc`, both Vite configs, the
three tsconfigs, `index.html`, `.env.example`), both contract files, every test and support file under
`modeler/test/unit` and `modeler/test/browser`, `docs/operations/modeler.md`, the C# changes in `src/` and `tests/`
with their callers (`DeploymentEndpoints`, `BpmnParser`, `ValueReader`, `ProcessReader`, `RunContext.Leave`,
`ExclusiveGatewayBehavior`, the API contracts). Requirements read: the plan (D1–D6, Global Constraints, Review Focus,
DRY map, File Structure, K85–K102), `rulings.md` (S0–S7), `preflight.md` (H1–H21), the spec (§2, §3, §5.7, §5.8, §6),
Plan 3's final review ("For Plan 4"), `progress.md` and the five task reviews (reports 3 and 4 in full).
Not read in full: `package-lock.json` (I checked the root entry and that all 151 packages resolve from
`registry.npmjs.org`) and the 23 golden `.bpmn` files (one `.errors.json` read).

What I ran (the suites, the build and `dotnet` were not re-run, as instructed; no database was touched):

- **Eight probes on the installed Edge 158** (Vitest browser mode, headless). The config and the test files are in
  the scratchpad (`…/scratchpad/probe/`), with a directory junction to `modeler/node_modules` that I removed
  afterwards. No tracked file changed (`git status` is clean except the ledger files).
  - A: copy and paste of two user tasks joined by a named sequence flow (finding I1).
  - B: an exclusive gateway with a conditional flow replaced by a parallel gateway. bpmn-js removes the condition
    itself, so no dead end comes from the replace menu.
  - C: a click on an error-list entry after its element was deleted. No error, nothing selected, the badge is gone.
  - D: `downloadDiagram` with its real default trigger. Edge saved `order-42.bpmn` with the right content.
  - E: an imported flow with a condition after a parallel gateway (finding M2).
  - F: a timer start event on the plane of a collapsed sub-process. `shape.create` is refused; a user task is allowed.
  - G: probe D again with the page's Content-Security-Policy (read from `index.html`) set on the test page. The file
    was saved and no policy violation was reported.
  - K: `me()` with tokens an HTTP header cannot carry, and `engineProxy('', …)` (findings M3, M4).
- **One Node script** over bpmn-js 18.33.1's `ReplaceOptions`: 119 options, 71 action names, none with two
  different targets (deferred item 2).
- **The page itself:** `vite` on `127.0.0.1:51790`, stopped by its PID. I looked at the page in the browser pane:
  toolbar, palette (the tools and the ten contract kinds, with icons), the context pad of the start event (end
  event, gateway, user task, service task, annotation, change, delete, connect), the properties panel. The console
  showed no policy violation. Deploy with no engine running sent `POST /engine-api/deployments`, got 502 from the
  proxy, and the page showed the standard text.

Everything else below is from reading the code. A finding says "executed" or "reasoned".
Line numbers are those of the files at head (`db7a27e`).

---

## Strengths

- **One notion of "supported", and it holds across four entry points.** Palette, context pad, replace menu and
  rules all ask `restrict/matches.ts`, which asks the contract. Every filter is a whitelist, so a new bpmn-js entry
  is hidden until someone allows it. A guard test keeps quoted `bpmn:` types out of `src/restrict/`. Probe F shows
  the net also holds where no task tested it: on the plane of a collapsed sub-process.
- **The contract is checked in both directions, by behavior.** The .NET tests do not keep a second list of the
  engine's elements. They parse documents: every contract kind must parse, and every BPMN-standard kind the
  contract lacks must be refused (`Unsupported_kinds_are_refused`). That closes K87's stated cost: an element the
  engine learns is a red test until the contract lists it.
- **One expectation file for both suites.** `invalid/*.errors.json` is read by the browser test (which elements
  are marked) and by the C# test (what the parser reports). The list of golden files comes from the build, not from
  the output folder, so a stale copy in `bin/` is never read (H20).
- **The token has one home.** One module variable (`deploy/token.ts:6`), one place that puts it on a request
  (`engineClient.ts:89`), `credentials: 'omit'`, and a policy with `connect-src 'self'`. It is never rendered,
  logged, stored or put in a URL; a browser test checks storage, cookie and address. The field is emptied when read.
- **One way to write the DOM.** `el()` makes text nodes only; there is no `innerHTML` in `src/` (guard test); the
  overlay badge is an `HTMLElement`. Each sink that shows foreign text has its own markup test: the panel, the error
  list, the badge, the list of import warnings.
- **Failures are mapped once, by status first.** `failureOf` and `failureText` are the only path from a response
  to a text. No outcome carries a body or an exception message, and tests assert that.
- **Imported diagrams are not rewritten.** `ext:retries` is a string in the moddle (S4), the panel stores text as
  typed, the rules answer `false` or nothing. A file that cannot be imported leaves the open diagram and its
  unsaved-changes flag as they were.
- **The engine side stayed small.** Three constants and one modifier in `src/`; no route, response or behavior
  changed (S5). The new C# tests dispose what they open and make no blocking call.
- **Packages are exactly D1.** Ten exact versions, a committed lock file, `ignore-scripts=true`, and `src/` and
  the tests import only declared packages (no `didi`, no `preact` package of its own).

### Requirement coverage

| Requirement | Where met | Result |
|---|---|---|
| Spec §5.8: the `ext:` attributes | `ext-moddle.json`, `properties/extEntries.ts`; `Moddle_attributes_are_the_parsers` | Met. `ext:inputs/outputs` are out of scope (plan, "Gaps") |
| Spec §5.8: the panel shows only engine fields | `EnginePropertiesProvider.ts:37-49` (K96) | Met. One engine-read field can be hidden when it comes from a file (M2) |
| Spec §5.8: open and save XML, deploy, show deploy errors | `app.ts`, `io/`, `deploy/`, `errors/` | Met in tests with a stubbed client. The real engine behind the proxy was not exercised (triage 3) |
| Spec §5.8: the palette is limited to phase 1; an unsupported element cannot be drawn | `restrict/*`; `restrict.test.ts`; probe F | Met |
| Spec §2 anti-goal: no unsupported element accepted without a word | rules and menus (modeler); deploy errors listed and marked | Met on the modeler's side. The parser's message flows are S7's (triage 4) |
| D1 packages | `package.json:19-32`, lock file | Met |
| D2 same origin through a proxy, no CORS, no API change | `deploy/proxy.ts`, `vite.config.ts`, docs | Met (S5 constants only) |
| D3 pasted token, memory only, behind `TokenSource` | `deploy/token.ts`, `ui/toolbar.ts:50`, `token.test.ts` | Met |
| D4 committed contract, drift is a red `dotnet test` | `Modeler/ModelerContractTests.cs` (Core), `Api/ModelerContractTests.cs` | Met for kinds, ext names, ranges, required attributes, flow rules, roles, problem codes, paths and the part name. **Not for the response members the client reads (I3)** |
| D5 layout, D6 Node 24 | tree, `engines`, `.nvmrc`, `.npmrc` | Met |
| Global Constraints: DOM writes, storage, text, CSP, API use | guard tests, `messages.ts`, `index.html:6`, `routes.ts` | Met |
| Global Constraint and owner rule: no swallowed exception | `app.ts:59-61, 97` | **Not met (I2)** |
| Review Focus 1–5 | `decodeDiagramBytes.test.ts:17-28`, `deploy-ui.test.ts:148`; `properties.test.ts:259`, `highlight.test.ts:166`; `highlight.test.ts:56-76, 96`; `engineClient.test.ts:94-130`; `restrict.test.ts:291, 376`, `invalid/unsupported-script-task` | Met |
| Round trip through the C# parser (Task 5) | 23 goldens, 8 expectation files, `ModelerRoundTripTests.cs` | Met. An orphan golden is not noticed (M1) |
| DRY map: each shared piece written once | checked piece by piece | Met; the remaining copies are in the DRY pass |
| Plan 3 "For Plan 4": proxy or CORS; `/me`, bounded `errors[]`, M9 decided; `assignee=me` | D2 b; `me()`, `canDeploy`; PascalCase engine codes in `.errors.json` | Met; the third is not modeler scope |

### Rulings checked

S0–S7 and H1–H21 were checked against the code. I found no ruling that the code contradicts. Six notes:

- **H4** (the copy rule) is implemented as written, and it has a side effect the ruling did not see: a label is
  judged as if it were its target (I1).
- **Task 1's controller decision** (a caught failure is logged as a safe summary) and **Task 4's guard test**
  (`console.` only in `main.ts`) pull in opposite directions. The result is that the page drops failures (I2).
- **H8** named paths and the part name. Its reason applies to the response members too (I3).
- **H13** asked for the storage check "after a deploy" as well. The browser test checks storage after a token
  check; the deploy test checks the token and the field only (`token.test.ts:53-65`). Small (M7).
- **Plan Task 4, Step 4** (the manual smoke) was not done; the controller accepted that (triage 3).
- **Test-first:** Tasks 3 and 4 wrote code before tests and showed RED afterwards, by removal and by mutations.
  The controller accepted it. The mutation lists are credible, and my probes found one gap they missed (I1).

---

## Issues

### Critical (Must Fix)

None found. I looked for a way the token leaves the page other than in the header (storage, URL, log, another
origin, a redirect), for a place where foreign text becomes markup, and for XML the modeler writes that the
engine reads differently from what the canvas shows (conditions on flows out of tasks and events, default flows,
collapsed sub-processes, replaced tasks that keep attributes of the old type, attached and detached timer events,
retries text). Each is closed by construction or by a test. Conditions on flows out of any node are evaluated by
the engine (`RunContext.cs:107-126`), so a conditional flow from a task means what the panel says.

### Important (Should Fix)

**I1. A pasted sequence flow loses its label: the copy rule refuses the label of every named flow.** *Executed.*
- **Where.** `modeler/src/restrict/SupportRules.ts:43-45` (`isAllowedElement`), `:90` (the `element.copy` rule),
  `:83-87` (the move rule reads a label the same way); `modeler/src/restrict/matches.ts:28-34`.
- **What happens.** diagram-js asks `element.copy` for every element of a copy, labels included
  (`diagram-js/lib/features/copy-paste/CopyPaste.js:689`). A label is a shape whose business object is its target's.
  For the label of a sequence flow, `isConnection` is false, so `isAllowedShape` gets a `bpmn:SequenceFlow`, finds
  no kind and answers `false`. Probe A: two user tasks joined by a flow named "yes"; the rule answers `false` for
  the label; the copy holds the two tasks and the flow; after the paste there are two flows named "yes" in the XML
  and the pasted one has no label on the canvas. The name is saved, so the label is back after save and open.
- **Why it matters.** Copying a gateway with its named branches is everyday work. The canvas then shows branches
  without names and differs from the file. It is a regression against plain bpmn-js, made by this branch's rule, in
  a path Task 3's test (`restrict.test.ts:376`, no named flow) and its mutation list did not reach.
- **Also (reasoned).** By the same reading the move rule refuses to drop the label of a timer start event on a
  sub-process.
- **Fix.** A label is not judged; its target is. In `isAllowedElement` and in the move rule, pass a label on
  (`isLabel` from `diagram-js/lib/util/ModelUtil`, already a dependency). diagram-js itself drops a label whose
  target is not in the copy (`CopyPaste.js:507`). Tests: probe A as a test (the pasted flow has one label), and a
  named script task whose label stays out of the copy with it.

**I2. The page swallows unexpected failures: no trace is left anywhere. Against the owner's rule.**
- **Where.** `modeler/src/app.ts:59-61` (`guarded`, around every user action), `:97-103` (a failed import),
  `:88-91` (a failed backup, for any cause); `modeler/test/unit/sourceGuards.test.ts:56-58` (the guard that allows
  `console.` only in `main.ts`). Compare `main.ts:13-15, 24`.
- **What is wrong.** The owner's rule is "no swallowed exception". Task 1's review found this pattern in `main.ts`
  (Minor 3), and the controller decided: log a safe summary, then show the standard text. Task 4 added the page's
  catch-all without it, and the guard written in the same task forbids it. So a fault in the page (a `TypeError` in
  an action, a bpmn-js failure in `saveXML`) shows "The operation failed. Contact your system administrator." with
  no trace id and an empty console. The administrator the text names has nothing to look at. The test
  `shows the standard message and enables deploy when the client throws` (`deploy-ui.test.ts:98-104`) pins the
  user's text only.
- **Fix.** One function, for example `reportFailure(action, error)` in `src/ui/failureLog.ts`, used by `main.ts`
  and `app.ts`: `console.error` with a fixed text per action and the error's `name` only. Not the message: moddle's
  parse errors quote the document, and the rule "no token or diagram in a log" should not depend on what today's
  libraries put in a message. The guard then allows `console.` in that one file. Tests: the console is called once
  with the name, and never with the message (`'secret detail'` is already in the test above).

**I3. The response members the client reads are typed in TypeScript and no .NET test checks them.** Nothing is
wrong today; this is the last hole in D4's promise.
- **Where.** `modeler/src/deploy/engineClient.ts:111-112` (`key`, `version`, `isNewVersion`), `:134, :138`
  (`userId`, `tenantId`, `roles`); `modeler/src/deploy/problem.ts:24-26` (`elementId`, `code`, `message`), `:54-57`
  (`code`, `title`, `traceId`, `errors`). Engine side: `src/Engine.Api/Contracts/Deployments.cs:9, 20`,
  `Contracts/Identity.cs:8`, `Problems/ApiProblem.cs:14-15`.
- **What is missing.** H8 moved the paths and the part name into the contract because "a rename on the API side
  gives a modeler that builds green and fails at runtime". The same is true of these names. The client tests stub
  the bodies with their own literals (`engineClient.test.ts:48, 151`), so they stay green whatever the API does.
- **Why it matters.** The failure mode is bad: after a rename of `isNewVersion`, every successful deployment is
  shown as "The operation failed", so the user deploys again. I compared both sides by reading: they agree today.
- **Fix.** A contract section with the member names the client reads (for example `api.members`), read by the
  client; one fact in `Engine.Integration.Tests/Api/ModelerContractTests.cs` that serializes `DeploymentResponse`,
  `CallerResponse` and `DeploymentErrorResponse` with the API's JSON options and compares the names, and compares
  the problem members with `ApiProblem.CodeMember` and `TraceIdMember`. If the owner prefers the names to stay in
  TypeScript, add only the .NET fact over a list in the contract, and say so in the K-table.

### Minor (Nice to Have)

**M1. No test fails on an orphan golden file, and one test's name promises a check it does not make (Task 5
Minor 1).** `modeler/test/browser/roundtrip.test.ts:75-77`: "has one resaved fixture for each engine fixture and no
other" asserts only that there is at least one fixture. A golden left in `valid/` after its drawing is gone is
still parsed by the C# tests, and it can satisfy `Every_contract_kind_is_in_a_valid_file` with a file the modeler
no longer writes. An orphan in `resaved/` is caught only when its fixture is gone too. Fix: compare the keys of
`import.meta.glob('../roundtrip/valid/*.bpmn')` with the contract's kind keys plus the composite name, and the keys
of `resaved/*.bpmn` with `fixtureNames` (no file needs loading), and give the test a name that says so.

**M2. A condition after a parallel gateway that comes from a file cannot be seen or removed in the page.**
*Executed (probe E).* `modeler/src/properties/conditionEntry.ts:17-19`, `EnginePropertiesProvider.ts:44-46`. The
rule is plan-mandated (`properties.test.ts:301`). The engine refuses such a file (`ConditionOnParallelGateway`),
the list entry selects the flow, and the panel then shows `general` and `documentation` only; the replace menu is
empty. The user must delete and redraw the flow. Fix: show the entry whenever the flow has a condition, so it can
be read and cleared; offer a new one only where the contract allows it.

**M3. Four failure texts point the wrong way.**
- A 502 or 504 from the proxy gets the standard text. *Executed in the dev page with no host running.* The
  mapping is plan-mandated ("502 with HTML → unexpected"), but it is the most common mistake in development.
  "The engine cannot be reached." is the true text for 502 and 504.
- A token with a character a header cannot carry (probe K: a letter beyond Latin-1, a line break) makes `fetch`
  throw, and the page says "The engine cannot be reached." (`engineClient.ts:94-96`). Check the token before the
  request and say the token is not valid.
- A 403 on `GET /me` says "The token does not allow deploying" (`messages.ts:56`, `engineClient.ts:130-131`).
- *Reasoned:* a timeout while the body is read ends as `unexpected`, not `timeout` (`engineClient.ts:69-75`).

**M4. A blank `VITE_ENGINE_API_BASE` makes the dev proxy catch every path.** *Executed for the key.*
`modeler/vite.config.ts:14`, `src/main.ts:21`, `src/deploy/proxy.ts:15-18`. `??` keeps an empty string, the base
becomes `''`, the proxy key becomes `/`, and the page itself is forwarded to the engine. Fix: treat a blank value
as unset, in one place both callers use.

**M5. Two silent fallbacks, by the letter of the rule.** `modeler/src/app.ts:140, 185`: `xml ?? ''` would save or
deploy an empty file. bpmn-js 18 always gives `xml` when `saveXML` resolves, so this cannot happen today; throw
instead. `app.ts:33-36`: a warning without a message is listed as "The operation failed. Contact your system
administrator."; use a text of its own.

**M6. The production section of the operations guide leaves out four things.** `docs/operations/modeler.md:45-57`.
(1) The page must be served over HTTPS only: the bearer token travels on that link. (2) `frame-ancestors 'none'`
belongs in the header: a `<meta>` policy cannot carry it, and the page holds a token and a Deploy button. (3) The
built page uses absolute `/assets/…` URLs, so it must be served at the root of its origin (or Vite's `base` must be
set). (4) The proxy must not log the `Authorization` header. Also: `npm run preview` has no proxy, so Deploy
answers the standard text there.

**M7. Three tests are weaker than they read.**
- `modeler/test/browser/deploy-ui.test.ts:144`: the file has 30 warnings, the cap is `settings.maxShownWarnings`
  (20), and the test accepts anything up to the literal 21. Assert the cap itself.
- `modeler/src/io/download.ts:18-23`: the default save trigger is never run by a test (every test injects one).
  Probes D and G ran it on Edge 158: it works, also under the page's policy.
- `modeler/test/browser/token.test.ts:53-65`: no storage check after a deploy (H13).

**M8. The collapsed sub-process is checked by a hand-written copy, not by a golden.**
`tests/Engine.Core.Tests/Modeler/ModelerContractTests.cs:246-265` writes by hand "what the modeler saves", and
`modeler/test/browser/restrict.test.ts:349-361` checks the real output only for two attributes. This was the right
fix before Task 5. Now the golden mechanism exists: draw the sub-process, replace it by the collapsed one, save it
as `valid/collapsed-sub-process.bpmn`, and drop the hand-written fact.

**M9. Save marks the diagram clean even if the user cancels the browser's save dialog.** `modeler/src/app.ts:138-142`.
Plan-mandated, and a page cannot see what a download link did. Accept; one sentence in the guide.

**M10. The flow-rule drift check has no start event and no boundary event among its sources.**
`tests/Engine.Core.Tests/Modeler/ModelerContractTests.cs:24-32`. The modeler offers a condition on flows out of
both (`contract.ts:140-143`), and the engine evaluates it, but `Sequence_flow_rules_are_the_parsers` does not parse
those two cases. Add two templates.

**M11. Members nobody reads, and one thing seen in the page.** `ExtProperty.type` (`contract/moddle.ts:24, 35`),
`Problem.status` and `Problem.title` (`deploy/problem.ts:12, 14, 55, 66, 68`) are filled and never used. In the
page the word "Token" touches its field (`ui/toolbar.ts:62`).

**M12. Source duplication across tasks** (DRY pass D1–D9).

**M13. Test duplication across tasks** (DRY pass T1–T8).

---

## DRY pass

Method: I compared every constant and literal of `modeler/src/` across files, the helpers of every test and
support file, the XML documents the tests write, the C# test files with each other, and each row of the plan's
DRY map for a second implementation. Quoted `bpmn:` types in `src/` are six, each written once.

**Already single-sourced (checked, nothing to do):** the `ext:` names (moddle, guard test, C# fact); element
kinds, ranges, required attributes, flow rules, roles, problem codes, paths and the part name (the contract, read
through `contract.ts` and `routes.ts`); "supported" (`matches.ts`); provider priorities and the didi factory
(`providerPriority.ts`, `provide.ts`); `mayHaveCondition` / `mayBeDefault` for the panel and the menu; `kindByKey`
and `appendableKinds`; page texts (`messages.ts`, `fieldText.ts`); DOM writes (`dom.ts`); failure text
(`failureText.ts`); JSON guards (`json.ts`); the media type and extension of a diagram file; the base path's
default and `withoutTrailingSlashes`; the proxy rule (config and test use `engineProxy`); test mounting
(`mountModeler`, `mountTestApp`); drawing (`Drawing`, `drawSample`); `ModelerFiles` (linked into both .NET test
projects); `ElementSignature`.

| # | Duplication | Where | Matters? | Smallest fix |
|---|---|---|---|---|
| D1 | The qualified name of an ext property (`prefix:name`) is built in two source files and three test files | `src/contract/moddle.ts:34`, `src/properties/fieldText.ts:14`; `test/browser/support/diagramXml.ts:5`, `test/unit/contract.test.ts:7`, `test/unit/fieldText.test.ts:8` | Yes (owner rule: one place per rule) | Export `qualifiedNameOf(name)` from `moddle.ts`; all five use it |
| D2 | The contract file has two readers, and the API paths two doors (`contract.api` and `routes`) | `src/contract/contract.ts:3, 67, 74`; `src/deploy/routes.ts:2, 13` | Little; `routes.ts` must stay free of bpmn-js for the Vite config | Take `api` out of `EngineContract`, so `routes` is the only door (`contract.test.ts:131-133` reads `routes`) |
| D3 | A failure summary for the console exists in one file; the other catch sites have none | `src/main.ts:13-15` against `src/app.ts:59, 97` | Yes (I2) | I2's one function |
| D4 | `Object.fromEntries(Object.entries(x).filter(…))` four times | `RestrictedPalette.ts:34-35`, `RestrictedContextPad.ts:74-81`, `RestrictedPopupMenu.ts:45, 51` | No | Leave; it is an idiom, not a rule |
| D5 | The page's policy text twice | `modeler/index.html:6`, `docs/operations/modeler.md:54-55` (plan-mandated copy) | Little | Leave, or one guard test that compares them |
| D6 | The contract's file name four times in C# | `ModelerContractTests.cs:13`, `ModelerRoundTripTests.cs:68, 82`, `Api/ModelerContractTests.cs:18` | Little | `ModelerFiles.Contract()` |
| D7 | "Strings of a JSON array" twice | `Api/ModelerContractTests.cs:22` (`Names`) against `ModelerFiles.cs:19` (`Strings`) | Little, but the helper is linked in | Use `ModelerFiles.Strings` |
| D8 | `BpmnPrefix` twice | `ElementSignature.cs:13`, `ModelerContractTests.cs:14` | Little | One internal constant on `ElementSignature` |
| D9 | A valid sub-process body four times and the timer body twice, in one test file | `ModelerContractTests.cs:31, 189, 231, 251` and `:18, 30` | Little | Two constants in the file |
| T1 | The BPMN namespace declarations and document frame three times; a two-pool and a one-pool document written apart | `support/diagramXml.ts:53`, `highlight.test.ts:18-41`, `restrict.test.ts:271-288` | Yes (owner rule: no copies across test files) | `diagramXml.ts` exports the frame and one `collaborationXml` |
| T2 | Layout numbers under the same names in three files; a sub-process size as a literal (Task 5 Minor 3) | `support/draw.ts:12-16`, `support/diagramXml.ts:22-24`, `support/roundtripSamples.ts:8-11, 123` | Yes | Export them from `draw.ts` |
| T3 | BPMN type names as constants and literals in several files (Task 5 Minor 2) | timer definition: `restrict.test.ts:25`, `contract.test.ts:57`, `draw.ts:18`; script task: `restrict.test.ts:26`, `roundtripSamples.ts:24`; `draw.ts:11, 19` repeat two private constants of `src/`; `roundtripSamples.ts:46, 66, 67, 69` | Yes | One `support/bpmnTypes.ts`, or export the two from `src/` |
| T4 | Values that have a constant, typed again | `'/engine-api'`: `engineClient.test.ts:7`, `token.test.ts:8` (there is `ENGINE_API_BASE_DEFAULT`); `'http://localhost:5080'`: `proxy.test.ts:5`, `vite.config.ts:7`; problem media type: `engineClient.test.ts:10`, `problem.test.ts:4`, `src/deploy/problem.ts:19` | Yes (owner rule: no magic string where a constant exists) | Import the constants; export the media type |
| T5 | "A panel removed when the test ends" and "has the error marker" written twice or three times | `highlight.test.ts:47-52`; `roundtrip.test.ts:102-103, 107-112`; `deploy-ui.test.ts:80` | Little | Move both to `support/` |
| T6 | Three ways to get the root element; registry lookups typed inline where `elementOf` exists | `restrict.test.ts:62`, `support/draw.ts:46`, `highlight.test.ts:74`; `deploy-ui.test.ts:120, 142`, `modeler.test.ts:36` | Little | One `rootOf` in `support/elements.ts` |
| T7 | bpmn-js entry ids in source and in tests | `RestrictedPopupMenu.ts:11`, `restrict.test.ts:31-37` | No | Leave: the tests pin bpmn-js's ids on purpose, so an upgrade fails there |
| T8 | `kind()` only wraps `kindByKey` (Task 5 Minor 4) | `support/roundtripSamples.ts:33-35` | Little | Call `kindByKey` |

D1, D3, T1–T4 are worth fixing now. The rest can ride along with the same test-only commit.

---

## Deferred-minor triage

| # | Item | Status at head | Decision | Why |
|---|---|---|---|---|
| 1a | Task 5 Minor 1: no test fails on an orphan golden | open (`roundtrip.test.ts:75-77`) | **Fix in the final fix round** (M1) | The goldens are the contract between two suites; a file nobody writes any more can keep a coverage test green. The fix is one test over two folder listings |
| 1b | Task 5 Minor 2: `bpmn:` literals in `roundtripSamples.ts` | open | **Fix in the final fix round** (T3) | Owner rule; the same names are constants two files away |
| 1c | Task 5 Minor 3: ids, sizes and x values repeat `draw.ts` | open | **Fix in the final fix round** (T2) | Same |
| 1d | Task 5 Minor 4: `kind()` wraps `kindByKey` | open | **Fix in the final fix round** (T8) | One line |
| 1e | Task 5 Minor 5: the standard-kinds list omits multiple event definitions and a non-interrupting start in an event sub-process | open (`ModelerContractTests.cs:269-283`) | **Fix**: one comment that says so | The list is a deliberate bound; a reader should not take it for the whole standard |
| 2 | Task 3 Minor 5: `matches.ts` imports bpmn-js's `ReplaceOptions` | open (`matches.ts:1-2`) | **Accept** | It is a `lib/` module with shipped typings, the version is exact and locked, a moved module fails the build, and an unknown action name is hidden (the safe side) while `restrict.test.ts` expects known ones. I checked the one quiet failure left: two options with one action name and different targets. There is none in 18.33.1 (script, executed). Optional: let the map throw on such a pair |
| 3 | Task 4: no real-token smoke | open | **Accept for this branch; run once before the first real use** (owner, or the first step of Plan 5, which needs tokens anyway) | What no test has seen: a browser's `FormData` body through Kestrel's form reader, and the real 201, 200, 403 and 422 through the proxy. Each part is tested apart: Plan 3's API tests post multipart to real Kestrel with real tokens; the pre-flight sent a 4 MiB multipart body with `Authorization` through Vite's proxy; the client is tested against every status. The endpoint needs no antiforgery token and does not read the part's content type (`DeploymentEndpoints.cs:55-78`). I saw the proxy path only as far as a 502. Risk: low. Cost: ten minutes with a token |
| 4a | S7: the parser drops `collaboration` message flows without a word | open, not this branch's | **Owner: approve a small `fix(core)`** | Risk: medium, for imported multi-pool diagrams only. The modeler cannot draw a message flow (rule, tested), but a file from another tool deploys without them, against spec §2. The modeler already has the place to show the error |
| 4b | S7: no CI pipeline | open, not this branch's | **Owner: the next thing to add** | Risk: medium and growing. The drift checks are worth what they are run: today that is a person running seven commands in two toolchains. A contract edit with only `npm test` run is trusted and unchecked (K86's stated cost) |
| 4c | S7: the hand-over note is out of date | open, not this branch's | **Owner: update at the merge** | Risk: low; it misleads a reader, not the code |
| 5a | Task 3 follow-up: the copy rule, accepted as closing H4 | **changed by the whole-branch view** | **Fix** (I1) | Labels were not in any test or mutation |
| 5b | Task 2: "offers no condition on a flow from a parallel gateway" | **changed by the whole-branch view** | **Fix** (M2) | Right for drawing; a dead end for a file the engine refuses |
| 5c | Task 1 Minor 3's decision against Task 4's console guard | **changed by the whole-branch view** | **Fix** (I2) | Two accepted decisions that cancel each other |
| 5d | Task 3 Minor 6: the collapsed sub-process test | open | **Fix** (M8) | The golden mechanism came one task later |
| 5e | Tasks 3 and 4: "not looked at by eye" | closed here | **Accept** | I looked at the running page: it renders, the palette and pad show the right kinds, the console is clean |
| 5f | Task 4 Minor 5: status numbers as literals in one map | open (`engineClient.ts:43-48, 109, 116, 130`) | **Accept** | They are HTTP's own numbers, each beside its reason |

---

## Declined to judge

- The inside of bpmn-js, diagram-js and the properties panel as HTML sinks (labels, search, direct editing). I read
  our code and the paths it calls. The policy's `script-src 'self'` is the second line if a vendor sink exists.
- Browsers other than Edge/Chromium. Save releases the blob address right after the click and clicks a link that is
  not in the document; that works on Edge 158 (probes D, G). Firefox and Safari were not tried.
- What a password manager does with the token field (H13 could not observe it either).
- Real tokens, the real engine behind the proxy, and a production reverse proxy (IIS, nginx, ingress).
- The Linux CI path (`npx playwright install chromium`, `PLAYWRIGHT_CHANNEL=chromium-default`).
- The engine's BPMN semantics (Plans 1 and 2). I read `RunContext.Leave` and `ExclusiveGatewayBehavior` only to
  see that conditions out of any node are evaluated and that a condition on a default flow is ignored.
- The content of the 23 golden files beyond what the tests assert, and the lock file's 151 entries.
- Decisions with a stated cost: K93 (no pool in the palette), K96 (`documentation` stays in the panel though the
  engine ignores it), K97 (no client-side expression or timer check), K99 (English), K100, K101, K102.
- Looks, accessibility and the 500 kB chunk note of the build.

---

## Recommendations

### For the final fix round

1. `fix(modeler)`: I1 (labels pass the rules; two tests) and M2 (an existing condition is shown).
2. `fix(modeler)`: I2 (one failure reporter, the guard, the tests), with M4 (blank base) and M5 (no `?? ''`).
3. `test(contract)`: I3 (the member names in the contract, one integration fact) and M10 (two flow sources).
4. One test-only commit: M1, M7, M8, the T rows, D1, D6–D9, Task 5 Minors 2–5.
5. M3 needs the owner's word first, because one mapping is plan-mandated: 502 and 504 as "cannot be reached".
6. One docs commit: M6 and M9.

### For the owner

1. Run the smoke once with a real deployer token (triage 3): deploy (201), deploy again (200), a service task
   without a type (marker and list), a token without the role (403).
2. Decide the Core fix for message flows (triage 4a) and the hand-over note.

### For CI

- The seven commands of `docs/operations/modeler.md:101-109`, with `CI=true` so a missing golden fails.
- Run the modeler job first and the .NET job on the same commit, and fail on `git diff --exit-code` after
  `npm test`: a golden or contract file changed by a run must never pass.
- Add `npm audit --audit-level=high` (0 advisories on 2026-12-02) and cache `~/.npm`, not `node_modules`.
- A pipeline is where K86's cost ends: a contract edit can then no longer skip the .NET tests.

### For OIDC (D3 b)

- `TokenSource` is the only seam the client knows; keep it that way, with the user store in memory.
- The policy's `connect-src` must then name the identity provider's origin, in `index.html` and in the guide.
- The authorization code arrives in the URL: remove it with `history.replaceState` before anything is rendered,
  and extend `token.test.ts`'s address check to that moment.
- A 401 from the client should start a new login; the `identity` reason and `GET /me` already fit.

### For Plan 5 (load test)

1. Its token setup is the natural place for the smoke above.
2. One 4 MiB deployment through the real reverse proxy, to see the body limit of the proxy and not only Kestrel's.

### Later

- Phase 2 elements: `Unsupported_kinds_are_refused` goes red when the engine learns one. The work on this side is
  a contract entry, a palette look and name, and a golden.
- A Turkish page: the texts are in two files, `ui/messages.ts` and `properties/fieldText.ts`.

---

## Assessment

**Ready to merge?** With fixes.

**Reasoning:** No Critical issue. The token stays in memory and leaves only in the header, foreign text reaches
the DOM only as text, and what the modeler can draw is what the engine runs, checked in both directions by the
real parser. The five tasks fit together: I ran the page and eight probes across task borders and found one real
fault. Three things should be settled first: a pasted flow loses its label (I1, executed), the page drops
unexpected failures against the owner's rule (I2), and the response members are outside the drift checks (I3).
All three are small and local. The real engine behind the proxy has still not been seen by anyone; that is an
owner step, not a defect of the branch.

Counts: Critical 0 / Important 3 / Minor 13. DRY items: 17.

## Final fix round re-review (Sonnet / medium) — db7a27e..e3e2a4e

**Verdict: Ready to merge.** Critical 0, Important 0, Minor 3. I read the diff and the tests; I did not run the suites.

1. ✅ I1: a label is passed in `SupportRules.ts` (`isAllowedElement` and the move rule, via `isLabel`). `restrict.test.ts` "on a label" checks the copy and paste keeps `['yes','yes']`; the old rule gave one label. Two guard tests are included.
2. ✅ I2: one `reportFailure(action, error)` in `src/ui/failureLog.ts:17`, used by `main.ts` and `app.ts` (`guarded`, `import`). It logs a fixed text and `error.name` (or `typeof`); no message, stack or error object. `sourceGuards.test.ts` allows `console.` only there and forbids `.message/.stack/.cause` in that file. `failureLog.test.ts` covers it with a "secret" message.
   - Import stops when the open diagram cannot be saved (`app.ts:103`): right and safe. No data is lost, the user sees the standard text, and it is logged.
   - A failed first import throws, so the page shows the standard text (`app.ts:223`, `main.ts:19`): right, no longer a blank page.
3. ✅ M3: 502/504 map to `network` (`engineClient.ts:61,63`), text "The engine cannot be reached." (`messages.ts:63`). `TOKEN_CHARACTERS` is checked before `fetch` (`engineClient.ts:111`). A 403 on `/me` is `token-refused` (`:178`). `interpret()` makes a stalled body a `timeout` (`:119`). Tests at `engineClient.test.ts:115,143,172,182,271`.
4. ✅ I3: the top-level `members` section is a fair choice: `api` stays about paths and `routes.ts` reads it alone. `Response_members_are_the_apis` (Integration `ModelerContractTests.cs`) writes each response with the API's JSON options, reads each member back with its own value, and counts members. The engine change is only `ErrorsMember` (`DeploymentEndpoints.cs:26,96`), no behaviour change.
5. ✅ (see Minor 1) No control character is left in `modeler/src` or `modeler/test`. The regexes `/\bconsole\./` and `/...\b/` (`sourceGuards.test.ts:56,60`) now match. The report says the repaired path guard flagged a `proxy.ts` comment, and the console guard flagged `main.ts`, so both were seen to bite once.
6. ✅ M1: `roundtrip.test.ts:90,95,109` compares the file listing of `valid/`, `resaved/` and `invalid/` with what is drawn. An orphan fails.
7. ✅ T5 accepted: it is test-only setup in one file; no behaviour or safety effect.

New findings
- Minor 1: no standing proof that the two repaired guards can fail; the proof was a one-time RED run. A small test on sample strings would keep a future edit from making them vacuous again (`sourceGuards.test.ts`).
- Minor 2: the failed-first-import path (`app.ts:223-226`) has no test. Also it destroys the modeler but keeps the `beforeunload` listener and the canvas listeners (`app.ts:208-224`); harmless now (`dirty` is false), but not clean.
- Minor 3: `main.ts:19` logs `start` after `import` already logged: two lines for one failure. Acceptable.
- No DRY break, no `innerHTML`, no token or diagram content in a log, no silent fallback found.
