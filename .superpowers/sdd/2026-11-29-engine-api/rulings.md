# Plan 3 (engine-api) — controller rulings

Plan: `docs/superpowers/plans/2026-11-29-engine-api.md`. Pre-flight: `.superpowers/sdd/2026-11-29-engine-api/preflight.md` (G1–G21).
Date: 2026-12-01. Series: Q (Plan 1 used R, Plan 2 used P).

---

## Controller rulings (binding; they override the plan text wherever they differ)

- **Q0** Plan 1's rulings (R1–R52, `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`) and Plan 2's rulings (P0–P20, `.superpowers/sdd/2026-11-29-engine-runtime/rulings.md`, `docs/superpowers/plans/2026-11-29-plan2-kararlar.md`) still hold where they apply. P20 (net10.0) is done as Task 0.
- **Q1** Implementers work and commit in the controller's worktree `D:\AI\BPMN\.claude\worktrees\bpmn-project-review-4debd3` (branch `claude/bpmn-project-review-4debd3`, which starts equal to `feat/engine-api`). When a task is accepted, the controller fast-forwards `feat/engine-api` (checked out in `D:\AI\BPMN`) to it. Never switch branches. Never push and never merge without the user's explicit approval. On 2026-12-01 the user had `main` and `feat/engine-api` fast-forwarded to `3d4bf9f` and pushed; `main` is not a work branch.
- **Q2** Baseline: the plan was written before three commits that are now part of every task's starting point:
  - `2a3930a`: repo-level `nuget.config` (nuget.org only). Probe and package steps restore through it.
  - `315d737`: stack guards in `Engine.Expressions` (`Parser`, `Evaluator`); Core has 916 tests.
  - `3d4bf9f`: `PostgresFixture` uses the server named by `ENGINE_TEST_POSTGRES` when it is set (run-prefixed databases, dropped at the end); otherwise the container as before.
- **Q3** Pre-flight rulings G1–G21: every ruling in the "Findings and proposed rulings" section of `preflight.md` is accepted **as written** and is binding, with the amendments in Q4–Q6. Read the ones that name your task before you start (index below).
- **Q4** (amends G7) The claim's race-freedom rests on "an assigned task never changes its assignee": there is no unclaim and no reassign, and the guarded `UPDATE` requires `assignee IS NULL`. `ClaimAsync` carries a comment saying so, and any later unclaim/reassign feature must revisit the completion path. Admin completion on behalf of another user (spec §5.9) neither claims nor reassigns; it stays as specified.
- **Q5** (amends G8) The Docker path stays valid (another machine, CI): the fixture uses the container when `ENGINE_TEST_POSTGRES` is unset. With the local server:
  - the run's databases are dropped after the last test (about 4 minutes on this machine, ~0.7 s per `DROP DATABASE` on Windows); wait for the process to exit;
  - a killed run leaves `engine_test_<run id>_*` databases behind; drop only those of your own run id, never anything else on that server (it holds the user's other databases);
  - each task report states the mode (container or `ENGINE_TEST_POSTGRES`) and the `-maxThreads` value.
- **Q6** (G18) The project keeps its established data-access pattern (spec §6, Plan 2): parameterized hand-written SQL in `Engine.Persistence` only, Dapper only through `Pg`, no SqlKata/linq2db package. This is a project-level exception to the user's global rule. The user was shown the conflict on 2026-12-01 and asked for these rulings to be written; if the user overrules it, the controller amends this ruling before Task 1 starts. The controller still mentions it once when Plan 3 closes.
- **Q7** Verification stays as in Plan 2: `dotnet build BpmnEngine.slnx -warnaserror` with 0 warnings, then Core (`dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj`) and the integration suite (G8/Q5). A task is done only with both suites green and the counts in its report (G13).

- **Q8** (Task 3 review) Error bodies ignore content negotiation: the API registers one `IProblemDetailsWriter` of its own whose `CanWrite` is always true; it runs `ProblemShaping.Customize` and writes `application/problem+json`, whatever the request's `Accept` says. So every non-2xx response of the application pipeline is problem+json and counted once, also for a client that asks only for `text/xml` or `text/html` (G9's Kestrel exception stays). A `BadHttpRequestException` (binding, body size, media type) never shows the framework's message: its `detail` is a fixed text per status from the catalog, because those messages name C# parameters and can echo raw input (owner rule: errors returned to users are short and safe). Engine refusals keep the engine's message as `detail` (K65: it carries only the caller's own values).

- **Q9** (final review I3, owner decision 2026-12-02) Logs go to a daily rolling file through Serilog, for now. The owner chose this over both offered designs (no message text in logs; redaction by pattern), so exception objects, messages included, stay in the log calls as they are (`UnexpectedFailure`, the host's pool check, the runtime's 12 sites; `InternalErrorTests` keep pinning that the logger receives the exception). The engine's own log calls still never write a token, password, authorization header, cookie or connection string. The risk that a foreign exception message carries a secret or a data value is accepted for now: the operations guide says the log file must be protected like a secret store, and the decision is revisited when logs leave the node (central shipping) or before production. Serilog lives in `Engine.Host` only; `Engine.Api` and the runtime keep logging through `ILogger`. Tests write no log files.
- **Q10** (final review I4, owner decision 2026-12-02) A service-task handler's exception text (`"{Type}: {Message}"`) stays the incident message and the history event's message, and the API returns it to `engine-admin` (incidents) and `engine-admin`/`engine-service` (history) callers, as Plan 2 built it. Accepted in writing: `docs/operations/engine-host.md` and the XML doc of `IServiceTaskHandler` say that a handler's exception message is stored for the history retention time and shown to those callers, so it must hold no secret and no system detail the tenant should not see.
- **Q11** (final review M5, deferred minor 8) The health endpoints (`/health/live`, `/health/ready`) are probes of the host, not API operations: anonymous, not in the OpenAPI document, not counted, and their non-2xx bodies are the health writer's, not RFC 7807. This is an exception to the global "every non-2xx body is RFC 7807" constraint, beside G9's Kestrel exception; the operations guide says so.

## Rulings each task must read

| Task | Rulings |
|---|---|
| All | Q0–Q7, G8, G18 |
| 1 Plan 2 hand-over: runtime client surface | G3, G13, G17 |
| 2 Host: roles, options, pool sizing, health, telemetry, shutdown | G2, G21 |
| 3 Authentication, authorization, problem pipeline | G5, G9, G10, G12, G14 (tenant pattern), G20 |
| 4 Deployment and definition endpoints | G4, G9, G14 (process key length, read models) |
| 5 Instance endpoints, `Idempotency-Key`, paging | G1, G5, G6, G11, G16, G19 |
| 6 Task endpoints: queries, claim, complete | G1, G7 + Q4, G11, G14 (`TaskFilter` + `PageQuery`, read models), G15 |
| 7 Incident endpoints and OpenAPI | G1 (`Document_is_served_anonymously` is the guard), G14 (read models) |
| 8 API integration and authorization-matrix tests | G8 + Q5, G9, G21 |
