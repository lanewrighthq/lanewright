# Plan 4, Task 4 report: open/save XML, deploy, mark refused elements

Two local commits on `claude/bpmn-project-review-4debd3`, not pushed:

1. `7986ef12034ed98b032aff15cb3d157a05c32c9e` `fix(modeler): Task 3 review follow-ups` (parent `d06a51b`)
2. `03351c61596a6c09f96ce540c1ba98bcfe23aadf` `feat(modeler): open, save, deploy and mark refused elements`

Ledger files under `.superpowers/` are not staged. This report is not committed.

## Commit 1: Task 3 review follow-ups
- Important 1: one `kindByKey` in `contract.ts`; `RestrictedContextPad`, `draw.ts` and `restrict.test.ts` use it (three copies removed).
- Minor 2: `engine-contract.json` gets `appendable: true` on `userTask` and `serviceTask`; `appendableKinds()` in `contract.ts`; the pad builds its append entries from it. Entry ids become `append.<kind key>` (`appendEntryId`), so `append.user-task` and `append.service-task` are unchanged for the two kinds today.
- Minor 3: `elements.move` rule in `SupportRules`: a shape that changes parent must be allowed in the new one (`isAllowedToMoveInto` in `matches.ts`). A kind the contract does not name, and artifacts, pass (imported diagrams are not altered). Moves within the same parent pass.
- Minor 4: comment on the `target.parent` mirror; verified against `BpmnRules.js:89-110` (the same `hints.targetParent` handling).
- Minor 6: decision: the collapsed replace option stays. Browser test `saves a collapsed sub-process with its children inside it` replaces an expanded sub-process by the replace-menu target and checks the saved XML: children stay inside `<subProcess>`, the DI shape has `isExpanded="false"`. The parser does not read the diagram, so C# fact `A_collapsed_sub_process_the_modeler_saves_parses_like_an_expanded_one` parses that same shape (a second `BPMNDiagram` plane for the children) and passes. Task 5's goldens can reuse it.

## Commit 2: changes per file group
- **Contract** (`engine-contract.json`, `contract.ts`): `api { deployments, me, filePart }`, `deployRoles`, `problemCodes { invalidDefinition, invalidIdentity }`, typed (`ApiPaths`, `ProblemCodes`).
- **C# (Engine.Api, constants only)**: `DeploymentEndpoints.Path`, `DeploymentEndpoints.FileField` (was private, now internal), `MeEndpoints.Path`; `MapPost`/`MapGet` use them. No route, response or behavior change.
- **C# tests**: `tests/Engine.Integration.Tests/Api/ModelerContractTests.cs` (3 facts); `Engine.Integration.Tests.csproj` links `engine-contract.json` and `ModelerFiles.cs`.
- **Deploy** (`src/deploy/`): `routes.ts` (default base, contract paths, `withoutTrailingSlashes`), `proxy.ts` (`engineProxy`), `token.ts`, `problem.ts`, `json.ts`, `engineClient.ts`.
- **IO** (`src/io/`): `decodeDiagramBytes.ts`, `download.ts` (`fileNameFor`, `downloadDiagram`, `DIAGRAM_EXTENSION`, `DIAGRAM_MEDIA_TYPE`).
- **Errors** (`src/errors/`): `highlight.ts`, `errorPanel.ts`.
- **Page**: `app.ts` (`mountApp(host, { client, token, confirm?, saveFile? })` returns `{ modeler, destroy }`), `ui/toolbar.ts`, `ui/failureText.ts`, `modeler/processId.ts`, `settings.ts`, `main.ts`, `styles.css`, `ui/messages.ts` (all new texts).
- **Config and docs**: `vite.config.ts`, `.env.example`, `docs/operations/modeler.md`.
- **Tests**: unit `decodeDiagramBytes`, `problem`, `engineClient`, `token`, `proxy`, `download`, `contract` (+2), `sourceGuards` (+2); browser `highlight`, `deploy-ui`, `token`, support `mountApp.ts`.

## How the rulings were applied
- **H8 / S5**: `engine-contract.json` holds the paths and the part name; `routes.ts` reads them. The integration test compares them with the two constants. The role test builds `AddAuthorizationBuilder().AddEnginePolicies()` and compares `deployRoles` with the `RolesAuthorizationRequirement` of `EnginePolicies.Deploy` (no copy of the roles in the test). Problem codes are checked against `ApiErrors.All`, `InvalidDefinition` and `InvalidIdentity`.
- **H9**: csproj link added (Files list). The test class needs no database, but the assembly fixture starts; it ran in Q5's mode (`ENGINE_TEST_POSTGRES`, `-maxThreads 3`, `-class`), nothing killed, no database of mine left (the fixture drops its own).
- **H12**: `vite.config.ts` uses `defineConfig(({ mode }) => ...)` and `loadEnv(mode, <config folder>, '')` for `VITE_ENGINE_API_BASE` and `ENGINE_API_URL`; the key is the base plus `/` and `rewrite` strips exactly the base (`engineProxy`, unit-tested); the default base is `ENGINE_API_BASE_DEFAULT` in `routes.ts`. Real check: dev server on a throw-away port with a dummy target: `/engine-api/deployments?x=1` with `Authorization` reached the target as `/deployments?x=1`; `/engine-api-other/x` was not forwarded (the SPA fallback answered); the target address came from a `.env.local` file (deleted afterwards). Both processes were stopped by PID.
- **H13**: the storage assertions are in the browser project (`token.test.ts`: `localStorage`/`sessionStorage` empty, cookie and address free of the token, the field emptied). The field is `type=password`, `autocomplete="off"`, no `name`, in no `<form>` (tested). `modeler.md` says to decline a save-password prompt. The Node `token.test.ts` only tests set/get/clear and says why.
- **H15**: status decides for 401, 403, 413, 503 whatever the body (an HTML 413 and an HTML 401 are mapped); a valid problem adds `traceId`, and for 403 `invalid-identity` gives reason `identity`; 400 and 415 map to `unexpected`; 422 is `invalid` only with the contract's code and a valid `errors` array. Rows added for 400, 415, 403 invalid-identity, HTML 413/401/502. `Retry-After` is read only as whole seconds.
- **K-items**: no path, part name, role, code or default base typed twice (guard test `types no API path or base path outside the routes module`); timeouts and caps in `settings.ts`; error ids go to `elementRegistry.get`, never a selector or `innerHTML` (guards); DOM only through `el()`; token only in the `Authorization` header (`credentials: 'omit'`); no outcome carries a body or exception text (tests).

## RED evidence per test file
- `contract.test.ts` (commit 1): 2 failed, 22 passed with `kindByKey` and `appendableKinds` missing. Commit 2 additions (`api`, `deployRoles`, `problemCodes`): green at once at runtime (the JSON had the fields; `tsc` would have failed first).
- `restrict.test.ts` (commit 1): the file failed to import (missing exports); after the contract change, the 2 move tests failed (`expected { replacements: ... } to be false`), 47 passed. The collapsed test passed at once (nothing to implement).
- C# Core `A_collapsed_...`: green at once (the parser reads no DI); no RED possible.
- Integration `ModelerContractTests`: compile errors CS0117 for `DeploymentEndpoints.Path`, `FileField` and `MeEndpoints.Path`; after the constants, 3 passed. Mutation (`deployRoles` plus `engine-service`, `filePart` `files`): `Deploy_roles_are_the_deploy_policys` and `Api_paths_and_the_file_part_are_the_endpoints` failed; restored.
- Unit `decodeDiagramBytes`, `problem`, `engineClient`, `token`, `proxy`: 5 files failed to import (modules missing), 36 other tests passed. After the implementation one `engineClient` test failed because of my own test helper (a default parameter swallowed `undefined`); fixed in the test. `download.test.ts` was written after `download.ts` and passed at once.
- Browser `highlight`, `deploy-ui`, `token`: written before the code but first run after it. RED: with `app.ts` and `errors/` moved away, all 3 files failed to import. Mutations, each restored: autocomplete removed (1 red), `show` without the first clear (1 red), badge text changed (2 red), never asking before replacing (1 red), `dirty` forgotten after a failed import (first survived; a test was added, then 1 red), deploy button never disabled (1 red). The `if (deploying)` guard alone is not covered: it is redundant with the disabled button, because a disabled button fires no click.
- Source guards (+2): green at once.

## Verification
| Command | After commit 1 | After commit 2 |
|---|---|---|
| `npm run typecheck` (three tsconfigs) | 0 errors | 0 errors |
| `vitest --project unit` | 33 passed | 113 passed (9 files) |
| `vitest --project browser` (installed Edge 158, headless, no download) | 105 passed | 145 passed (6 files) |
| `npm test` | 138 passed | 258 passed, no unhandled errors |
| `npm run build` | OK | OK (500 kB chunk note only) |
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors | 0 warnings, 0 errors |
| Core | 948 passed (947 + 1) | 948 passed |
| Integration (`-class` ModelerContractTests, DeploymentTests, OpenApiTests, AuthorizationMatrixTests, PolicyTests; `ENGINE_TEST_POSTGRES`, `-maxThreads 3`) | not run (no C# in Engine.Api) | 150 passed, 0 failed, 152 s |

## Deviations and notes (please confirm)
1. The plan's full Integration suite was not run; the change to `Engine.Api` is two constants and a modifier, so the five affected classes ran (the contract class, the deployment endpoint, the OpenAPI document, the authorization matrix, the policies).
2. The manual smoke (host on 5080, a real deployer token, deploy 201 then 200, a refusal, a 403) was not done: it needs a token from the identity provider. Covered instead by the unit and browser tests with a stubbed `fetch` and client, and the proxy check above.
3. `FailureReason` gained `identity` (H15). `DeploymentError` lives in `problem.ts` and is re-exported from `engineClient.ts`. `MeOutcome`'s failure also carries `retryAfterSeconds`.
4. Added to the plan's file list: `src/deploy/{proxy,json}.ts` (the proxy rule is a Node-free module so a unit test can pin H12; `isObject` and `isStringArray` shared by the problem reader and the client), `src/ui/failureText.ts`, `src/modeler/processId.ts`, `test/browser/token.test.ts`, `test/browser/support/mountApp.ts`, `test/unit/{proxy,download}.test.ts`.
5. Context pad entry ids for the appended kinds are now `append.<key>` (see commit 1); same values for the two kinds today.
6. bpmn-js types `importXML` warnings as `string[]`; at runtime they are objects with `message`. `warningText` in `app.ts` handles both.
7. A failed import after a successful parse empties the canvas in bpmn-js, so the page saves the open diagram first and re-imports it on failure (the undo history is lost then; the unsaved-changes flag is kept).
8. The first Bash heredoc of the session failed on a quote; the files were written with the Write tool instead. A `/tmp` backup was refused by the auto-mode classifier; the mutation was redone with a backup in the scratchpad. Nothing else was affected.
9. Git warns LF to CRLF on new files (`core.autocrlf`), as in earlier tasks.
10. Not looked at by eye: the page in a real browser window (marker colour, badge position, toolbar layout). Tests read the DOM and classes only.
