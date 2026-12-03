# Plan 4, Task 1 report: skeleton (Vite + TypeScript, bpmn-js, panel, ext moddle)

Commit: `37a32b2701f3f65f3527245b1731171cd65b9fa3` on `claude/bpmn-project-review-4debd3` (parent `0420727`). Not pushed.

## Changes per file group
- **npm project** (`modeler/package.json`, `package-lock.json`, `.npmrc`, `.nvmrc`): exactly the ten D1 packages, `--save-exact`; the three peers (camunda-bpmn-js-behaviors, camunda-bpmn-moddle, zeebe-bpmn-moddle) come in through npm. 151 lock entries, `npm audit` 0 vulnerabilities, `ignore-scripts=true`, `engine-strict`. Scripts: `dev`, `build` (= check + vite build), `check`, `typecheck` (alias of `check`, S6 names it), `test`, `test:update`, `preview`.
- **Configs**: `tsconfig.json` (src and test, strict set from the plan, no Node types), `tsconfig.node.json`, `vite.config.ts`, `vitest.config.ts` (projects `unit` Node, `browser` Playwright; channel from `PLAYWRIGHT_CHANNEL`, default `msedge`; empty value or the sentinel `chromium-default` means Playwright's own Chromium, H17; `server.fs.allow` has the repo root in the Vitest config only).
- **Page**: `index.html` (the plan's CSP meta), `src/main.ts`, `src/styles.css`, `src/ui/{dom,messages}.ts`, `src/modeler/{createModeler,newDiagram}.ts`, `src/contract/moddle.ts`, `src/types/bpmn-io.d.ts`.
- **Tests**: `test/unit/sourceGuards.test.ts`, `test/browser/modeler.test.ts`, `test/browser/support/mountModeler.ts`.
- **C#**: `ProcessReader.ExtensionAttributes` `private` to `internal` (the only Core change); `tests/Engine.Core.Tests/Modeler/{ModelerFiles,ModelerContractTests}.cs`; the csproj links `modeler/ext-moddle.json` as `Fixtures/Modeler/ext-moddle.json`.
- `modeler/ext-moddle.json`: `retries` is `String` (S4). `.gitignore`: `modeler/dist/`, `modeler/.vitest/`, `modeler/.env*.local`.

## Rulings and findings applied
- **H2 + S4**: `retries` is `String`. `ExtProperty.type` is the moddle's type string (always `String`). Browser tests: `keeps ext:retries as written` with rows `5`, `2.5`, empty, `abc`, each round-tripped byte for byte. C#: `Retries_is_the_only_integer_attribute` became `Moddle_properties_are_strings`. `reads ext:retries as a number` was dropped.
- **H10**: `createModeler.ts` imports exactly the four stylesheets named.
- **H11**: `modeler/.vitest/` is ignored.
- **H17**: Git Bash forms; the sentinel `chromium-default` is handled in `vitest.config.ts`. No PowerShell docs yet (the docs file is Task 4).
- **H18**: the guard matches a quoted literal equal to a moddle property name, or `ext:` + name, in every `src/` file except `src/properties/fieldText.ts`. The names are read from the moddle JSON. No quoted `'type'` exists in `src/`.
- **H21**: `ModuleDeclaration` is a global type in `src/types/bpmn-io.d.ts`, derived from `Modeler`'s constructor option. No import from `didi`.
- **H16**: nothing for Task 1 beyond the DRY map. `ModelerFiles.cs` is in place for later linking.
- **S6**: the report gives the counts. No integration test touched, so no PostgreSQL was used.

## RED evidence
1. C# (compile): `dotnet build tests/Engine.Core.Tests` gave 3 x `CS0117 'ProcessReader' does not contain a definition for 'ExtensionAttributes'`.
2. C# (behavior): after the modifier change only, `Moddle_properties_are_strings` FAILED with `Collection: ["retries"]`; the other two passed. After the JSON edit all 3 passed.
3. TS: `npx vitest run` with no `src` modules: the browser suite failed to import (`Failed to resolve import ../../../src/modeler/createModeler`); unit `scans the source files` FAILED (`expected [] to include '/src/modeler/createModeler.ts'`). The four guard rules passed vacuously (no source yet). After implementing, a temporary `src/tmpbad.ts` (removed afterwards) containing `innerHTML`, `localStorage`, `eval(`, `'ext:retries'` and `"type"` made the four rules FAIL, which shows the regexes bite.

## Verification
| Command (from the repository root, or `modeler/`) | Result |
|---|---|
| `npm run typecheck` | 0 errors (both tsconfigs) |
| `npx vitest run --project unit` | 5 passed |
| `npx vitest run --project browser` (installed Edge, `channel: msedge`, headless, no download) | 8 passed |
| `npm test` | 2 files, 13 passed |
| `npm run build` | OK; one chunk-size warning (1.5 MB, a Vite note, not a build warning) |
| `npm audit` | 0 vulnerabilities |
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj` | 937 passed (934 + 3), 0 failed |
| CSP probe (throw-away script in the scratchpad, Edge via Playwright; Vite dev server and `vite preview` started and closed by the script) | dev and built `dist/` pages: the modeler, the panel and the context pad render; 0 CSP violations or page errors |

## Notes and uncertainties
- **moddle rewrites the descriptor.** bpmn-js/moddle prefixes the property names in the object passed to it (`assignee` became `ext:assignee`), which broke `extPropertiesFor`. `createModeler` therefore passes `structuredClone(extModdle)`. The Task 2 provider should read `extPropertiesFor`, never the registered descriptor.
- `ExtProperty.type` is `string`, not the literal `'String'`. A JSON import widens it, and the C# test pins that every value is `String`.
- `clear(node: Node)` loops over `firstChild`, because `replaceChildren` is not on `Node` in the DOM typings.
- `mountModeler` uses `onTestFinished` for the auto-destroy (a `afterEach` call inside a running test is not valid in Vitest).
- `ModelerFiles.RoundTrip` is not written (Task 5, H20).
- Line endings: Git warns LF to CRLF on the new files (`core.autocrlf`); nothing was changed for that.
- `.superpowers/.../progress.md` was already modified by the controller; I did not touch or stage it.
