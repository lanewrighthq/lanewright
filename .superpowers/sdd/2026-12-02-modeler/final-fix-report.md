# Plan 4 final fix round: report

Worktree `D:\AI\BPMN\.claude\worktrees\bpmn-project-review-4debd3`, branch `claude/bpmn-project-review-4debd3`, from `db7a27e`.
Six commits, 49 files, +1199 / -407. No push, no merge, no amend. The ledger files under `.superpowers/` are not staged.
The review was read in full (Issues, DRY pass, triage, "For the final fix round") and `rulings.md` (S0-S7). The owner's
decision of 2026-12-02 on M3 (502 and 504 show "The engine cannot be reached.") is implemented as given.

## Commits

### 1. `252c9506b48fbf5979803baaddc2c6627153b5fe` fix(modeler): labels pass the rules, and an imported condition stays visible

Closes **I1** and **M2**.

- RED (`restrict.test.ts`, new `rules > on a label`): 2 failed, 50 passed. The pasted named flow had one label, not two
  (`expected ['yes'] to deeply equal ['yes','yes']`), and the move rule refused the label of a timer start event. A third
  test (the label of an unsupported element stays out of the copy with it) was green before and after: it guards the fix.
- RED (`properties.test.ts`, new `that an imported file already has`): 2 failed, 49 passed (`conditionApplies` false for a
  condition after a parallel gateway and on a default flow).
- Files: `src/restrict/SupportRules.ts` (a label is passed on in `isAllowedElement` and in the move rule), `src/properties/conditionEntry.ts`
  (`conditionApplies` also true when the flow has a condition), `src/contract/contract.ts` (`isSequenceFlow`), tests
  `restrict.test.ts`, `properties.test.ts`, `support/diagramXml.ts` (flow `name`, `conditionMarkup`).
- Note: `countOf` in `restrict.test.ts` now skips labels (a label shares its target's business object).

### 2. `19e37bcef0fed3596ddfe4c451b4754fa15466d0` fix(modeler): log unexpected failures safely and refuse an empty engine base

Closes **I2**, **M4**, **M5** (and DRY **D3**).

- RED (before `failureLog.ts` existed): `failureLog.test.ts` and `deploy-ui.test.ts` failed to import it; `proxy.test.ts` 3 failed
  (bases `''`, `'/'`, `'//'` not refused); `routes.test.ts` 5 failed (`engineApiBase` missing); `sourceGuards.test.ts` 3 failed.
  Then, with only `failureLog.ts` written and the app not using it: `deploy-ui.test.ts` 8 failed, 20 passed (28).
- Files: `src/ui/failureLog.ts` (new: `FailedActions`, `reportFailure(action, error)`; `console.error(fixed text, error.name)`,
  `typeof` for a non-error; the only file with `console.`), `src/app.ts` (`guarded(name, action)` logs and shows the standard text;
  a failed import is logged; `diagramText()` throws when bpmn-js gives no XML, so save and deploy never send `''`; a warning without
  a text has `Messages.importWarningWithoutText`), `src/main.ts` (`reportFailure('start', error)`, which drops the old
  `name: message` summary), `src/deploy/routes.ts` (`engineApiBase`: a blank setting is the default), `src/deploy/proxy.ts`
  (an empty base throws), `vite.config.ts`, `src/ui/messages.ts`.
- Tests: `failureLog.test.ts` (once, name only, never the message; `'secret detail'` checked), `routes.test.ts`, `proxy.test.ts`,
  `deploy-ui.test.ts` (client throws, token check throws, no XML on deploy and on save, a failed import logs once, the backup
  failing stops the import, a warning without text), `sourceGuards.test.ts` (console only in `failureLog.ts`; that file
  does not read `.message`, `.stack` or `.cause`).
- **Found while doing I2:** the two source guards "logs only from the page entry" and "types no API path outside routes.ts"
  held a literal backspace character (0x08) where `\b` was meant, so neither regex could ever match and both guards were
  vacuous. Both are repaired. The repaired path guard then flagged a comment in `proxy.ts` (a doc comment spelled an API path),
  which is reworded.
- Behavior notes (judgment, within the review's intent): the backup before an import is now taken only when a diagram is open
  (`getDefinitions()`), and if that save fails the import does not start (before: the failure was swallowed for any cause and
  the import went on without a backup). A failed first import throws to `main.ts`, so the page shows the standard text and
  logs it instead of staying blank.

### 3. `e89829d51332be217ec2f057e109abb41a8c3d0e` fix(modeler): failure texts that point the right way

Closes **M3**, with the owner's decision.

- RED (`engineClient.test.ts`): 14 failed, 41 passed (55): 502 and 504 as "cannot be reached" for deploy and for the check (4),
  a token with a line break, a letter beyond Latin-1, a space or a control character (4), a stalled body is a timeout for a
  deployment, a refusal, an unreadable problem and the caller (4), a 403 on the check (2). One more test (a stalled body keeps the
  status's reason, `unavailable`) was green before and after.
- Files: `src/deploy/engineClient.ts` (502 and 504 map to reason `network`; `TOKEN_CHARACTERS` is checked before the request and
  gives the new reason `invalid-token`; a 403 on `GET /me` without the identity code gives `token-refused`; `interpret()` turns an
  "unexpected" into `timeout` when the request's timeout signal has fired while the body was read), `src/ui/messages.ts` (two new
  texts, type-checked complete by `satisfies Record<FailureReason, string>`).
- The plan's "502 with HTML is unexpected" is overridden as the owner decided; the old test row now expects `network`.

### 4. `bd3cf0683a6bb06666daaa422ce284d5f25f6d13` test(contract): the response members the client reads, and two more flow sources

Closes **I3**, **M10**, and the DRY rows **D2**, **D7** (and part of **D9**); part of **M11** (the unused `Problem.status` and `Problem.title`).

- RED: TypeScript: `contract.test.ts` 1 failed, `engineClient.test.ts` failed to run (`contract.members` undefined), `problem.test.ts` 3
  failed. C#: the new Integration fact did not compile (`DeploymentEndpoints.ErrorsMember` missing), then, with the constant but
  without the contract section, `Response_members_are_the_apis` failed with `KeyNotFoundException` (no `members`).
- M10 has no RED by nature (it checks existing behavior). Mutation instead: with `bpmn:StartEvent` added to `defaultFrom` and
  `bpmn:BoundaryEvent` to `noConditionFrom` in the contract, `Sequence_flow_rules_are_the_parsers` fails; the file was restored.
- Files: `modeler/engine-contract.json` (new top-level `members`: `deployment`, `caller`, `deploymentError`, `problem`),
  `src/contract/contract.ts` (`ApiMembers`; `api` is no longer part of `EngineContract`, so `routes.ts` is the only reader of the paths),
  `src/deploy/routes.ts`, `src/deploy/problem.ts` and `src/deploy/engineClient.ts` (read the names from the contract at the moment they
  read a body; `PROBLEM_MEDIA_TYPE` exported), tests `contract.test.ts`, `engineClient.test.ts` (including one that renames a member in the
  contract and sees the client follow), `problem.test.ts`; C#: `tests/Engine.Integration.Tests/Api/ModelerContractTests.cs` (one fact:
  serializes `DeploymentResponse`, `CallerResponse`, `DeploymentErrorResponse` with `JsonSetup`'s options, reads each member back with a
  value of its own, checks that an error without an element is written as `null`, and compares the problem members with
  `ApiProblem.CodeMember`, `TraceIdMember` and `DeploymentEndpoints.ErrorsMember`), `tests/Engine.Core.Tests/Modeler/ModelerContractTests.cs`
  (a flow source is now a function from attributes and flow body to a document; two sources added, a start event and a boundary event;
  `SubProcessBody` and `TimerBody` written once).
- **Engine.Api change: constants only.** `DeploymentEndpoints.ErrorsMember` (`internal const string`, value `"errors"`), used where the
  literal `"errors"` was. No route, response or behavior changed.
- Deviation: the review proposed `api.members`; the members are a top-level `members` section, so `api` stays exactly the three paths
  that `Api_paths_and_the_file_part_are_the_endpoints` counts.

### 5. `77fe32ed53d57bcc69b7465d0441745813b77bc1` test(modeler): one source per fact across the tests, and goldens that cannot be orphaned

Closes **M1**, **M7**, **M8**, **M11** (rest), DRY **D1**, **D6**, **D8**, **D9** (rest), **T1**, **T2**, **T3**, **T4**, **T5**, **T6**, **T8**, and Task 5 Minors 1-5.

- M1: `roundtrip.test.ts` compares the three golden folders with what is drawn and with the engine fixtures (listing only). RED with
  one orphan `.bpmn` temporarily put in each of `valid/`, `resaved/`, `invalid/`: 4 failed, 32 passed (three "no other" tests and the
  collapsed golden, which did not exist yet).
- M8: `valid/collapsed-sub-process.bpmn` (new golden, drawn through the replace menu; bpmn-js's random diagram and plane ids are
  renamed) replaces the hand-written Core fact `A_collapsed_sub_process_the_modeler_saves_parses_like_an_expanded_one`, which is removed;
  the new file is parsed by `Valid_modeler_file_parses`. Under `CI=true` with the file removed: 2 failed, 34 passed.
- M7: the warning cap is asserted as `settings.maxShownWarnings`, with 30 warnings; the default save trigger runs in a browser test
  (`download.test.ts`: the real click, content and name read at the click, address released); storage, cookie and address are checked
  after a deployment too (`token.test.ts`). These bite, by mutation (restored after each): the app listing `cap + 1` warnings fails the
  cap test (1 failed, 23 passed); `token.set` writing to `localStorage` fails the two token tests (2 failed, 5 passed); a save link
  without `download` makes the download test abort (the page navigates).
- Refactors (no golden changed): `qualifiedNameOf` (moddle.ts; D1); `definitionsXml` and `collaborationXml` (T1; the two pool
  documents and the collapsed one); `support/layout.ts` (T2); `BpmnTypes` in `src` gets `sequenceFlow`, `participant`,
  `formalExpression` (the three types the sources spelled twice) and `test/support/bpmnTypes.ts` the rest (T3); `ENGINE_API_URL_DEFAULT`
  exported from `proxy.ts`, `ENGINE_API_BASE_DEFAULT` and `PROBLEM_MEDIA_TYPE` imported by the tests (T4); `support/errorMarkers.ts` and
  `rootOf` / `findElement` in `support/elements.ts` (T5, T6); `kind()` removed (T8). C#: `ModelerFiles.Contract()` (D6),
  `ElementSignature.BpmnPrefix` (D8), one comment that the standard list is a bound (Task 5 Minor 5).
- M11: `ExtProperty.type` removed; `.toolbar label` has a gap, so "Token" no longer touches its field.

### 6. `e3e2a4e06539de2e78a0700cdfe9f849f56539d2` docs(modeler): production notes and two behaviors a page cannot hide

Closes **M6** and **M9**. `docs/operations/modeler.md` only: HTTPS only, the page at the root of its origin (checked: the built page
loads `/assets/...`), `frame-ancestors 'none'` in the header, no `Authorization` in the proxy's log, `npm run preview` has no proxy;
the cancelled save dialog; what the console gets when the page fails; the new failure texts, the collapsed golden and the member check.

## Verification

Before every commit: `npm run typecheck`, the full `npm test`, `npm run build`, `dotnet build BpmnEngine.slnx -warnaserror`, Core.
Edge (installed, headless, no download). No server was started, so none had to be stopped.

| Check | At `db7a27e` (given) | At the last commit |
|---|---|---|
| `npm run typecheck` | clean | clean |
| `npm test` | 301 tests, 16 files | 342 passed, 19 files (unit 11 files, browser 8) |
| `npm run build` | built | built |
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings | 0 warnings, 0 errors |
| Core (`Engine.Core.Tests`) | 972 | 972 passed (one fact removed, one golden theory row added) |
| Integration (`ENGINE_TEST_POSTGRES`, `-maxThreads 3`, classes below) | | 227 passed, 0 failed, 138 s |

Per commit `npm test` counts: 301 (1), 319 (2), 333 (3), 338 (4), 342 (5 and 6). Core was 972 at each.
Integration classes run after the last commit: `Api.ModelerContractTests` (4 tests incl. the new fact), `Api.DeploymentTests`,
`Api.OpenApiTests`, `Api.ProblemShapingTests`, `Api.ProblemCatalogTests`, `Api.UploadFaultTests`, `Api.AuthorizationMatrixTests`,
`Api.PolicyTests`. Mode: local server named by `ENGINE_TEST_POSTGRES`, `-maxThreads 3`, the run was not killed, no other database touched.

## Review items judged wrong, or done differently

- None judged wrong. Where I deviated:
  - **I3**: `members` is top-level, not `api.members` (reason above).
  - **I2**: the review's list of what to change did not include the vacuous source guards (found while doing it, fixed).
  - **M5 / backup**: beyond "throw instead of `?? ''`", an unsaveable open diagram now stops an import instead of being swallowed
    (the review called the swallow "for any cause" a defect). A first import that fails now fails the page start visibly.
  - **M2**: a condition on a default flow that already has one is also shown (the review said "whenever the flow has a condition").
  - **T5, T6**: done where the pattern repeated in `highlight.test.ts`, `deploy-ui.test.ts`, `modeler.test.ts`, `restrict.test.ts`,
    `draw.ts`; the inline panel setup in `roundtrip.test.ts` (one place) was left as it is.
- Left as the review decided: the `ReplaceOptions` import (accepted), the real-token smoke, S7 (message flows in the parser, CI,
  the hand-over note), and DRY **D4**, **D5**, **T7** (marked "leave").
- Nothing in the review needed an engine behavior or a public API change; `DeploymentEndpoints.ErrorsMember` is the only `src/` change
  outside `modeler/`, and it is a constant.
