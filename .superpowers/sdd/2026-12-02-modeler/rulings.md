# Plan 4 (modeler) — controller rulings

Plan: `docs/superpowers/plans/2026-12-02-modeler.md`. Pre-flight: `.superpowers/sdd/2026-12-02-modeler/preflight.md` (H1–H21).
Date: 2026-12-02. Series: S (Plan 1 used R, Plan 2 P, Plan 3 Q).

---

## Controller rulings (binding; they override the plan text wherever they differ)

- **S0** Plans 1–3's rulings still hold where they apply: R1–R52, P0–P20, Q0–Q11 (`.superpowers/sdd/2026-11-29-engine-api/rulings.md`). Q8 applies to every error the modeler reads: problem+json, a `code`, fixed safe details. Q6 applies to any C# the plan adds.
- **S1** The owner approved D1–D6 on 2026-12-02 with the recommended options. The approved package list is closed: adding any other npm package needs the owner. The pre-flight probes found no ERESOLVE and 0 `npm audit` advisories, and Vitest ran on the installed Edge 158 with no download.
- **S2** Implementers work and commit in the controller's worktree `D:\AI\BPMN\.claude\worktrees\bpmn-project-review-4debd3`, on branch `claude/bpmn-project-review-4debd3`, which starts at `7eda467` = `main`. Never switch branches. The plan's suggested `feat/modeler` branch is not created (H19). Where the accepted work goes, and every push or merge, waits for the owner's explicit approval.
- **S3** Pre-flight rulings H1–H21: every proposed ruling in the "Findings and proposed rulings" section of `preflight.md` is accepted as written and is binding, with the notes in S4–S6. Read the ones that name your task before you start (index below).
- **S4** (H2) `ext:retries` becomes `String` in `modeler/ext-moddle.json`. This is Plan 1's file, but the change only stops the modeler from rewriting imported values; the engine's parser and its checks do not change. The controller accepts it inside Plan 4 (Task 1).
- **S5** (H8) The two `internal` constants in `Engine.Api` (the deployment path, the multipart part name, or whatever H8 names) only give the existing literals one name, so the .NET contract test can read them. No route, response or behavior changes, so this stays within D2's "no API change".
- **S6** Verification:
  - Each task's report gives the counts for `npm run typecheck`, the Node and browser Vitest projects, and every .NET test project it touches. `dotnet build BpmnEngine.slnx -warnaserror` must stay at 0 warnings.
  - A task that touches C# also runs Core and the affected integration classes, using the local PostgreSQL rule from Plan 3 (G8/Q5): `ENGINE_TEST_POSTGRES`, `-maxThreads 3`, never kill a run, and drop only your own run's databases.
  - Use no browser download, no global install, and no files outside the worktree. Servers you start are stopped by PID.
- **S7** Out of scope, left to the owner, and NOT done in Plan 4:
  - the parser silently drops `collaboration` message flows (a Core fix);
  - an Azure DevOps CI pipeline;
  - updating the hand-over note `2026-12-01-devir.md`.

  Task 3 still refuses to create message flows, as the plan says (K94).

## Rulings each task must read

| Task | Rulings |
|---|---|
| All | S0–S7, H16 (DRY), H17 (Windows/CI commands) |
| 1 Skeleton, bpmn-js, panel, `ext-moddle.json` | H2 + S4, H10, H11, H18, H21 |
| 2 Engine properties provider | H6, H16 |
| 3 Palette, context pad, menus, rules | H1, H3, H4, H5, H14, H16 |
| 4 Open/save, deploy, highlight | H8 + S5, H9, H12, H13, H15 |
| 5 Round trip through the C# parser | H5, H7, H20 |
