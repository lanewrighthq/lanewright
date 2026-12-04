# Plan 5 (load test) — controller rulings

Plan: `docs/superpowers/plans/2026-12-02-load-test.md`. Pre-flight: `.superpowers/sdd/2026-12-02-load-test/preflight.md` (J1–J22).
Date: 2026-12-02. Series: T (Plan 1 R, Plan 2 P, Plan 3 Q, Plan 4 S).

---

## Controller rulings (binding; they override the plan text wherever they differ)

- **T0** Earlier rulings still hold where they apply: R, P, Q0–Q11 and S0–S7. Q6 is hand-written parameterized SQL in `Engine.Persistence` through `Pg`. Q9 governs logging. Q8 governs problem+json.
- **T1** The owner approved D1–D7 on 2026-12-02 with the recommended options:
  - an in-repo open-loop driver, with no new package;
  - a dedicated PostgreSQL 18 in Docker (`postgres:18.7-bookworm`, `127.0.0.1:55432`);
  - `pg_stat_statements` and settings only in that container;
  - 2M instances in a template database, cloned per run;
  - laptop results labelled `indicative`;
  - a `load.ps1 ci` gate with `ci-baseline.json`;
  - deferred items decided by measurement with the owner.

  Owner gates G1–G5 bind. No tuning change, schema, index, fillfactor or migration lands without the owner's measured approval.
- **T2** Implementers work and commit in `D:\AI\BPMN\.claude\worktrees\bpmn-project-review-4debd3` on branch `claude/bpmn-project-review-4debd3`, which starts at `d05e466` = `main`. Never switch branches. Push and merge only with the owner's explicit approval.
- **T3** Pre-flight rulings J1–J22: every proposed ruling in `preflight.md` is accepted as written and binds, with the notes in T4–T6.
- **T4** (J11, disk) The owner kept the disk budget at **80 GB** (2026-12-02). The probe projects 80–95 GB in total for a 2M dataset; the template alone is ~11–15 GB. Task 1 runs the 1 % seed (gate G2), measures the real footprint (template + one clone + WAL + logs/results) and reports the projection. If it exceeds 80 GB, the full seed does not start: the report gives the options (fewer clones kept at once, smaller result/WAL retention, a smaller dataset) and the owner decides. The budget is a named setting checked by `load.ps1` before seeding and cloning.
- **T5** (J3) `CREATE EXTENSION pg_stat_statements` runs in every `engine_load_*` database inside the dedicated container. This stays within D3, and it is never run on the shared server.
- **T6** Safety:
  - Never touch the shared PostgreSQL server on 5432.
  - Never touch the user's other Docker containers (`col`, `signoz-local`, `clickhouse`, `zookeeper`, `telemetrystore-migrator`, `init-clickhouse`).
  - Never commit a real secret. The load host's signing key is generated or read from a git-ignored env file (J18).
  - Containers and volumes you create are named with the `bpmn-load` prefix and are removed by name only.
  - Never kill a repo test run.
- **T7** Verification: as in Plan 3's G8/Q5 for the repo suites. Load results go to git-ignored result files, except `ci-baseline.json`. Every report gives exact commands, counts and the hardware label.

## Rulings each task must read

| Task | Rulings |
|---|---|
| All | T0–T7, J20 (DRY), J21 (CI list) |
| 1 Load environment, load host, seeded dataset | J1, J2, J3 + T5, J11 + T4, J13, J16, J17, J18, J19 |
| 2 Open-loop driver, mix, scenarios, result file | J2, J7, J9, J14, J15 |
| 3 Baseline measurement and report | J4, J5, J6, J8, J10, J22 |
| 4 Tuning rounds | J5, J10, J22 (each round owner-approved) |
| 5 Short load test and gate | J12, J14, J21 |

- **T8** (G2) The owner approved the full 2M seed on 2026-12-02 with the budget at **80 GB** and **one run database at a time** (template + one run database ≈ 58 GiB). Before/after comparisons run one after the other, not side by side. The seed starts after Task 2 commits, so it does not skew Task 2's run-growth measurement. If Task 2's measured growth changes RunGrowthGb, the owner is told before Task 3.

- **T9** (owner, 2026-12-03) The repo test suites (Core, Integration) run on the local PostgreSQL on 5432, as in Plans 3 and 4 (G8/Q5: ENGINE_TEST_POSTGRES with pgpass, -maxThreads 3, drop only your own engine_test_<run id>_* databases, never kill a run). This overrides T6's 5432 ban for the repo suites; nothing else on that server is touched. Docker is not a precondition for a test run or a commit.

- **T10** (owner, 2026-12-03) No more Docker: everything in Plan 5, the load runs included, works on the local PostgreSQL (18.3 on Windows, 127.0.0.1:5432, data on C:). This replaces D2 and T6's container rules. Only engine_load_* and engine_test_<run id>_* databases are created and dropped there; nothing else on that server is touched. The local server runs defaults (shared_buffers 128MB, max_wal_size 1GB, no shared_preload_libraries): pg_stat_statements (D3) and any server setting need a postgresql.conf change and a service restart, which waits for the owner's explicit OK. load.ps1 and DatabaseGuard are retargeted to the local server (no docker verbs) before Task 3; the 2M dataset is seeded again there. The bpmn-load-pg container and the bpmn-load-pgdata volume (~30 GB inside docker_data.vhdx) stay as they are until the owner decides.
