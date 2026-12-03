# Plan 4 Task 5 review (Sonnet / low) — 03351c6..db7a27e

**Task quality: Approved.** Critical: none. Important: none.

Spec ✅ (D4, Task 5): 12 contract `flowElements` kinds each in a golden drawn with the real modeling API; connections and artifacts in `connections-and-artifacts`; 2 resaved fixtures, 8 invalid files with `.errors.json` (engine code + element id; C# asserts the exact ordered list, TS checks the page marks the same ids); C# names a missing kind; `The_build_listed_the_golden_files` fails on an empty folder; explicit ids (`RANDOM_ID` guard), LF via `.gitattributes`, `npm run test:update` the only writer; `docs/operations/modeler.md` commands valid (Git Bash and PowerShell forms).
Points: (1) nothing lost — the 4 old rows are in `PlainFlowNodes` or the event cross-product; the new test also fails the other way; (2) `save()` was correct, the test pins it; (3) the csproj list is sound, stale `bin/` copies never listed.

## Minor
1. `roundtrip.test.ts:318-320`: the "one resaved fixture per engine fixture and no other" test only asserts `length > 0`; no test fails on an orphan golden in `valid/` or `resaved/`.
2. `roundtripSamples.ts:597,617,618,620`: `bpmn:` type literals where `draw.ts` has constants.
3. `roundtripSamples.ts:631-689`: ids, sizes and x values repeat `DrawnIds`, `SUB_PROCESS_SIZE`, `COLUMNS` (DRY).
4. `roundtripSamples.ts:584-586`: `kind()` wraps `kindByKey`.
5. `ModelerContractTests.cs:1089-1096`: the standard-kinds universe omits multiple event definitions and a non-interrupting start in an event sub-process — say so.

## Controller decision
Task 5 accepted. Minors 1–5 go to the plan-end fix round with the final review's findings (owner rules: DRY, no magic strings; Minor 1 closes an orphan-file gap).
