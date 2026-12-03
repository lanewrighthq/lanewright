
---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").
- **P3** The integration-test fixture negotiates the Docker API version itself (sets `DOCKER_API_VERSION` to the daemon's `ApiVersion` when it is below 1.44 and the variable is unset). Plain `dotnet test` must pass.
- **P4** `.gitattributes`: `*.sql text eol=lf`.
- **P5** `SchemaMigrator` accepts databases holding newer unknown migrations (rolling deploys); documented.
- **P7** If the version-guarded state write affects 0 rows, the commit reports `Conflict` even when a later command in the same batch would fail (e.g. a duplicate idempotency key); test "stale version + duplicate key" (Task 5).
- **P8** The runtime reads `Now` before `Execute` (so `started_at <= ended_at`), and a duplicate `ExpectedVersion = 0` start never reaches Runtime callers as an Npgsql exception type (Task 6).
- **P9** The idempotency-key insert uses `ON CONFLICT DO NOTHING`; `DuplicateKey` comes from its `RecordsAffected == 0` (only after the state write affected 1 row); the transaction is rolled back on a duplicate (Task 5).
- **P10** After an ambiguous commit failure (e.g. an error during `COMMIT`) the runtime never resubmits the same `InstanceCommit`: it reloads and re-executes. The unchanged-command path calls `ConsumeJobAsync` (CONTRACT 5 / R15). The input check rejects an empty idempotency key (Task 6).
- **P11** Job executor (Task 7): `EngineException(StateTooLarge)` on `CompleteJob` is a failed handler attempt (retries, then an incident), not a K30 infrastructure retry; handler error text passes `StorableText.Sanitize` before `FailJob`; after any `ExecuteAsync` exception the executor re-runs the whole job (P10). Timer starts (Task 8): `TimerStartRunner` builds a new `StartInstance` with a new id for every attempt.
- **P12** The job executor acquires continuously, with at most `MaxConcurrency` handlers in flight (no round waits for its slowest handler); `RunOnceAsync` remains the test entry (Task 7).
- **P13** Executor job commands fence the consumed-job DELETE by the lease (`locked_by`, `locked_until`); 0 rows → rollback with `JobGone`, which the executor treats as stale (Task 7; Task 8 reuses `JobGone`).
- **P14** A one-off timer start due exactly at deploy time is scheduled (`DueAt < now` is the only "past" case) (Task 8 follow-up, done in Task 9).
- **P15** History/maintenance robustness: `PollingLoop` backs off after consecutive failures (cap 60 s); a failing dispatch batch is retried row by row and only the failing rows are set aside (`history_failed`); a `DROP` lock timeout does not skip the key cleanup; `EnsureAsync` uses a 500 ms `lock_timeout` per `CREATE` (Task 10 first commit).
- **P16** (amends F10) The Task 11 mid-batch dispatcher crash uses a trigger that raises a non-data error (`RAISE EXCEPTION`, SQLSTATE P0001) on the last row: expect the whole batch to fail (outbox 20, history 0), then after dropping the trigger 100 events, unique.
- **P17** Timer lane: Timer/TimerStart jobs use a kind-filtered acquisition and their own slots (`TimerConcurrency`, default 4), never blocked by service handlers (final review I1).
- **P18** Final fix wave scope: I2–I4, DRY D1–D15, Minors M1–M4, M8, M10, M14, Task 6 M4; other Minors per the review triage.

## P19 (fix-wave re-review)
The re-review (final-fix-review.md) found every finding ADDRESSED and 1 Important + 3 Minor new breakage.
- N1: a shutdown release must not overlap a running handler. Release only work no handler is running (never-started jobs, timers, timer starts, finished service handlers). Wait `ShutdownGrace` (default 2 s, ≥ 0 and < HandlerTimeout) for a running handler; if it is still running after that, keep the lease. Pinned by a test.
- N2: in 0002, create the indexes first and drop `job_due` last (0002 has never run in any environment).
- N3: M14's stall is about 1.8 s. N4: option-check cases for TimerConcurrency and ShutdownGrace. Comment nit at PartitionMaintenance.cs:153.
- One commit. Then Plan 2 closes, with no further re-review unless verification fails (a small, well-specified diff; the controller checks the diff itself).
