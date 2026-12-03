# Plan 4 Task 1 review (Sonnet / low) — 0420727..37a32b2

**Task quality: Approved.** Critical: none. Important: none.

Spec compliance ✅: exactly the 10 D1 packages pinned (`.npmrc` save-exact, engine-strict, ignore-scripts); `.gitignore` adds `modeler/dist/`, `.vitest/`, `.env*.local` (H11); H2/S4 `retries` is `String`, round trip tested (`5`, `2.5`, empty, `abc`); H10 four stylesheets; H17 `msedge` default, `chromium-default` sentinel; H18 guard matches quoted literals or `ext:` + name only; H21 `ModuleDeclaration` derived without `didi`; `structuredClone(extModdle)` keeps the one JSON source unmutated; `dom.ts` text nodes only, guards ban `innerHTML`/storage/`eval`; the .NET contract test compares `BpmnNamespaces.Extension` and `ProcessReader.ExtensionAttributes` with the JSON and was shown RED; the C# change is the modifier only.
⚠️ Counts and lock-file agreement taken from the report.

## Minor
1. `ModelerContractTests.cs:11`: static `JsonDocument` never disposed.
2. `modeler/tsconfig.json:15`: test `types` visible to `src`.
3. `modeler/src/main.ts:22`: `catch` drops the cause (no log).
4. `modeler/test/browser/modeler.test.ts:47`: `businessObject()` cast to `never`; the panel test only checks that the container has children.

## Controller decision
Task 1 accepted. Minors 1–4 go as a small first commit (`fix(modeler): Task 1 review follow-ups`) of the Task 2 implementer: dispose the document (owner rule), a test tsconfig, `console.error` of a safe summary (type and message of the error, no data) before the standard text, a typed helper and a named-group assertion.
