# Plan 4 Task 3 review (Sonnet / low) — c1ee793..d06a51b

**Task quality: Approved** (one Important DRY item to fix before Task 4 builds on it). Critical: none.

Spec compliance ✅: whitelist only from `engine-contract.json` (source guard keeps quoted `bpmn:` names out of `src/restrict/`); palette, context pad and replace menu are whitelists; create/paste/copy checked (H4); message flows refused on create and reconnect; `ReplaceOptions` targets (H1); only `bpmn-replace` (H3); sub-process with inner start (H14); one flow rule (H16); stable ids (H5); Task 2 Minors closed. ⚠️ Nothing run.
Points: (1) paste, message-flow and palette tests fail on plausible wrong code; replace/append loops assert through the same helpers as the code (weaker); (2) departures acceptable (`hasText` false branch types `'  '` as undefined — harmless; `optimizeDeps.include` deep paths fragile but justified); (3) the C# facts are fine.

## Important
1. DRY: one key lookup written three times — `kindByKey` (`RestrictedContextPad.ts:521`), `kindKeyed` (`restrict.test.ts:1197`), `kindWithKey` (`draw.ts:1611`). Export one from `contract.ts`.

## Minor
2. `RestrictedContextPad.ts:442` hard-codes `userTask`/`serviceTask` as appendable kinds.
3. `SupportRules.ts`: no `shape.move`/`elements.move` rule — a timer start event can be dragged into a sub-process (breaks `notInSubProcess`).
4. `SupportRules.ts:746-756`: temporary `target.parent` mutation needs a comment naming the bpmn-js behavior it mirrors.
5. `matches.ts:786` imports bpmn-js internal `ReplaceOptions` (pinned, guarded — acceptable).
6. Collapsed sub-process offered (`isExpanded` ignored); not checked against the parser.

## Controller decision
Task 3 accepted. The Task 4 implementer's first commit (`fix(modeler): Task 3 review follow-ups`): Important 1; Minor 2 (appendable kinds from the contract); Minor 3 (move rules, tested: a timer start cannot be moved into a sub-process); Minor 4 (comment); Minor 6 (a test that a collapsed sub-process saved by the modeler parses, or refuse the collapsed replace option if it does not). Minor 5 accepted.
