# Plan 4 Task 2 review (Sonnet / medium) — 37a32b2..c1ee793

**Task quality: Approved.** Critical: none. Important: none.

Spec compliance ✅: the provider (priority 500) returns `general`, `documentation`, `timer` + `engine`, `engine-condition`; `ext:` entries from `extPropertiesFor`, checks from the contract; H6 (`setValue` returns on `error`; `validate` depends on primitives; `refuses` rows check the stored value, `canUndo()` false, error survives `elements.changed`); H16 (`mayHaveCondition`/`mayBeDefault` once in `contract.ts`); the condition entry writes a `bpmn:FormalExpression` in one undo step, blank removes it, the C# parser reads its text; no `innerHTML`, Preact encodes; commit 1 closes Task 1 Minors 1–4. ⚠️ The saved condition XML is checked against the C# parser by reading only (goldens are Task 5). Mutation claim spot-checked: credible.

Deviations judged sound: `sequenceFlows` in the JSON now (+ C# fact); H7's two-way required-attributes fact; `validateExtValue(qualifiedName, …)`; didi `['factory', fn]` (no guard change); `contextPad.close()` before `destroy()` (test-only teardown race).

## Minor
1. `extEntries.ts:380-386, 413`: clearing a required field shows the error but keeps the old value; no test pins it.
2. `extEntries.ts:385`: `value!` after `isBlank` — make `isBlank` a type guard.
3. `contract.ts:130-133`: `mayBeDefault` has no caller or direct test until Task 3; unit-test both predicates.
4. `modeler.test.ts:593-595, 605-608`: `ext()`/`saved()` and a diagram builder repeat support helpers (DRY).
5. `fieldText.ts:462-464`: `wholeNumberMessage` page text outside `Messages`.
6. `mountModeler.ts:1069-1071`: `close()` throwing skips `destroy()`/`remove()`; `try/finally`.

## Controller decision
Task 2 accepted. Minors 1–6 go as the first small commit of the Task 3 implementer (`fix(modeler): Task 2 review follow-ups`).
