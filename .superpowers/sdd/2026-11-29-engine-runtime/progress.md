# SDD ledger — plan: docs/superpowers/plans/2026-11-29-engine-runtime.md

Spec: docs/superpowers/specs/2026-11-28-bpmn-engine-design.md (binding authority)
Plan written by a Fable/high subagent (decisions K1–K42 in the plan); model/effort per task in the plan's table.
Branch: feat/engine-runtime (from feat/engine-core 310683b); plan commit c47fc3c.
Carried from Plan 1: rulings R1–R52 (docs/superpowers/plans/2026-11-29-plan1-kararlar.md); Core contract src/Engine.Core/CONTRACT.md.
Process: persistent sessions (R35); from Task 5 on: implementer local_7afeef62… (p2-impl), reviewer local_c1327e6c… (p2-review) — see P6; scheduler cron 5f477b4e.
Docker Desktop 24.0.6 running (Testcontainers).

## Pre-flight scan
- Delegated to a fresh Opus/high subagent (plan is 1629 lines); results → preflight.md, rulings below.

## Rulings

## Tasks
- tick: pre-flight scan still running (or just written); sessions idle.
- Pre-flight scan (Opus/high subagent): 98 rows; 27 findings (6 High: Dapper DateTimeOffset handler map, invalid UTF-16 before Execute, keyed-scoped RecordingHandler, background services stopping the host, default-partition rows blocking EnsureAsync/startup, realTime vs fake clock in crash tests).
- Ruling P2: all 27 proposed rulings F1–F27 in preflight.md accepted as written — each is the smallest fix and the scan was independent — cost: see each F's "If wrong" line.
- Task 1: started — BASE c47fc3c; implementer → Sonnet/medium, reviewer → Sonnet/medium.
- Task 1: assignment sent to the persistent implementer (Sonnet/medium).
- Task 1: impl DONE at f335cd8 (found on a tick; controller verified: 0 warnings, 914/914). Review package review-t1-r0.diff (c47fc3c..f335cd8) → persistent reviewer (Sonnet/medium).
- Task 1: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 2 Minor).
- Task 1: minor (deferred): ProcessReader repeats the ext: check in 12 switch branches (a new case could forget it) → one call after the switch.
- Task 1: minor (deferred): an unsupported element with `default=` still gets InvalidDefaultFlow besides UnsupportedElement (CheckDefaultFlow runs before the switch).
- Task 1: complete (commits c47fc3c..f335cd8, review clean).
- Task 2: started — BASE f335cd8; implementer → Sonnet/high, reviewer → Opus/high. Docker 24.0.6 running.
- Task 2: assignment sent to the persistent implementer (Sonnet/high).
- Task 2: impl DONE at 2d01ba4 (controller verified: build 0 warnings, Core 914/914, but Integration 0/11 — plain `dotnet test` fails: Docker 24.0.6 max API 1.43, Testcontainers 4.17 asks 1.44; implementer ran with DOCKER_API_VERSION=1.43). Other concerns: CRLF would change migration checksums; newer unknown migrations accepted; Dapper type map is process-wide; credential-helper hang on first image pull (images now cached).
- Ruling P3: the test fixture negotiates the Docker API version (query /version over the socket; set DOCKER_API_VERSION to the daemon's ApiVersion when lower than 1.44; never override an explicit value) — plain dotnet test must pass here without user action, and a hard-coded 1.43 would break on newer daemons — cost: ~40 lines of test infrastructure.
- Ruling P4: `.gitattributes` `*.sql text eol=lf` — migration checksums must not depend on the OS.
- Ruling P5: SchemaMigrator accepts databases with newer unknown migrations (rolling deploys, expand-only); documented; Pg documents the process-wide Dapper handler.
- Task 2: follow-up (P3–P5) sent to the implementer before review.
- Task 2: follow-up committed 5188eed (controller verified with no DOCKER_API_VERSION: 0 warnings, Core 914/914, Integration 23/23). Review package review-t2-r0.diff (f335cd8..5188eed) → persistent reviewer (Opus/high).
- Task 2: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 5 Minor: empty catch in DockerApiVersion violates F11; socket lookup differs from Testcontainers (properties/contexts); unlock in finally can mask the script error; LoadScripts name checks untested; fixture passes no cancellation token) → folded into Task 3 as a separate first commit.
- Task 2: complete (commits f335cd8..5188eed, review clean).
- Task 3: started — BASE 5188eed; implementer → Sonnet/medium, reviewer → Sonnet/medium.
- Task 3: assignment sent to the persistent implementer (Sonnet/medium), Task 2 minors first as their own commit.
- Task 3: impl DONE at 948d9d3 (Task 2 follow-ups) + 5a0d983 (definition store) (found on a tick; controller verified: 0 warnings, Core 914/914, Integration 50/50). Review package review-t3-r0.diff (5188eed..5a0d983) → reviewer (Sonnet/medium).
- Task 3: review r0 → spec ✅, quality Approved (0 Critical, 0 Important, 2 Minor).
- Task 3: minor (deferred): no test that one caller cancelling a shared definition load leaves the other waiters unaffected.
- Task 3: minor (deferred): unlock-failure masking and DOCKER_CONTEXT skip (Task 2 follow-ups) have no automated test.
- Task 3: complete (commits 5188eed..5a0d983, review clean).
- Task 4: started — BASE 5a0d983; implementer → Sonnet/high, reviewer → Opus/high.
- Task 4: assignment sent to the persistent implementer (Sonnet/high).
- Task 4: impl DONE at e93a8bf (controller verified on a user turn: 0 warnings, Core 914/914, Integration 83/83).
- Ruling P6 (process): the user's "Try again" turn allowed session starts → sessions refreshed to shed context accumulated since Plan 1: fresh reviewer local_c1327e6c-ecba-4619-9f19-748ae1fd76e7 (p2-review, starts with the Task 4 review, Opus/high) and fresh implementer local_7afeef62-5f13-4c03-81ca-585c304fb21d (p2-impl, orientation, then Task 5); old reviewer local_8beb4a1d… archived; old implementer local_c8d79fa7… renamed "(Task 1–4, eski)" and kept only for Task 4 fixes, archived once Task 4 is clean — cost: the fresh implementer re-learns the persistence code once.
- Task 4: review package review-t4-r0.diff (5a0d983..e93a8bf) → fresh reviewer.
- Task 4: review r0 (fresh reviewer, Opus/high) → spec ✅, Approved (0/0/4 Minor). Minor (deferred): M1 partition-routing test lacks contrast; M3 no Terminated case; M4 extra ProcessesTests file (benign). M2 accepted limitation: id reuse on a first-command ending is not guarded in the DB — relies on IIdGenerator (Guid v7).
- Task 4: complete (commits 5a0d983..e93a8bf). Old implementer local_c8d79fa7… to be archived.
- Ruling P7 (forward check for Task 5): when the version-guarded state write affects 0 rows, the commit reports Conflict even if a later command in the batch would fail (e.g. duplicate idempotency key) — the re-read/re-execute path then sees the key; tested with "stale version + duplicate key".
- Ruling P8 (forward checks for Task 6): `commit.Now` is read before Execute (so started_at <= ended_at); a duplicate ExpectedVersion=0 start must not surface as an Npgsql type to Runtime callers.
- Task 5: started — BASE e93a8bf; fresh implementer → Opus/high, reviewer → Opus/high.
- Task 5: impl DONE_WITH_CONCERNS at f74dc5b (controller verified: 0 warnings, 914 + 115). Concern: P7 relied on undocumented RecordsAffected after a batch error.
- Ruling P9: idempotency key insert uses ON CONFLICT DO NOTHING; DuplicateKey from its RecordsAffected == 0 only when the state write hit 1 row; transaction rolled back on a duplicate — no inference from an error path — cost: deviates from the brief's "23505" wording.
- Task 5: P9 committed d85d184 (controller verified: 0 warnings, 914 + 116). Review package review-t5-r0.diff (e93a8bf..d85d184) → reviewer (Opus/high).
- Task 5: review r0 → spec ✅, Approved (0/0/5 Minor). Minor (deferred): M1 P7 holds only while the stale batch runs cleanly (→ P10 for Task 6); M2 history effect-type list written twice; M3 Pg.cs touched outside file list; M5 list-order test cannot catch every misordering. M4 empty idempotency key accepted → folded into Task 6's input check.
- Task 5: complete (commits e93a8bf..d85d184).
- Ruling P10 (Task 6): after an ambiguous commit failure (e.g. error during COMMIT) never resubmit the same InstanceCommit — reload and re-execute; the unchanged-command path calls ConsumeJobAsync (CONTRACT 5 / R15); the input check also rejects an empty idempotency key.
- Task 6: started — BASE d85d184; implementer Opus/high, reviewer Opus/xhigh.
- Task 6: impl DONE_WITH_CONCERNS at 9cdb243 (controller verified: 0 warnings, 914 + 174).
- Ruling P10 (clarified): the processor propagates a CommitAsync exception and never resubmits; the caller retries (job executor re-runs the job, API client retries with its key) — an internal re-run after a commit that actually succeeded would report TaskNotFound for a keyless success — cost: callers own the retry.
- Task 6: concern 2 (repeated straight-through start with the same InstanceId writes a second summary row) = Task 4 M2, accepted limitation (ProcessEngine always generates ids; keyed repeats are Duplicate).
- Task 6: review package review-t6-r0.diff (d85d184..9cdb243) → reviewer (Opus/xhigh).
- Task 6: reviewer turn failed with an API network error (ENOTFOUND); user said "devam" → resume message queued to the reviewer.
- Task 6: review r0 (Opus/xhigh) → spec ✅, Approved (0/0/5 Minor). Minor (deferred): M1 repeated straight-through start (= Task 4 M2, accepted); M2 Runtime knows a Persistence schema detail; M3 CommandProcessorOptions never validated; M4 no conflict-retry test with variables; M5 extra files (Backoff.cs etc., benign).
- Task 6: complete (commits d85d184..9cdb243).
- Ruling P11 (forward checks for Task 7): EngineException(StateTooLarge) on CompleteJob counts as a failed handler attempt (ends in an incident), not a K30 infrastructure retry; handler error text goes through StorableText.Sanitize before FailJob; on any ExecuteAsync exception the executor re-runs the whole job (P10). For Task 8: TimerStartRunner builds a new StartInstance (new id) per attempt.
- Task 7: started — BASE 9cdb243; implementer Opus/high, reviewer Opus/xhigh.
- Task 7: impl DONE at 2f1aa07 (controller verified: 0 warnings, 914 + 210). Review package review-t7-r0.diff (9cdb243..2f1aa07) → reviewer (Opus/xhigh).
- Task 7: review r0 → spec ✅, Needs fixes (0 Critical, 1 Important: handler ignoring its token stalls the worker; 5 Minor).
- Ruling P12 (Task 7 M1, plan-mandated round shape overruled): continuous acquisition with at most MaxConcurrency handlers in flight — spec p99 timer drift < 2 s cannot hold if a round waits for a 30 s handler — cost: more complex loop.
- Ruling P13 (Task 7 M2): executor job commands fence the consumed-job DELETE by the lease (locked_by, locked_until); 0 rows → rollback, JobGone (introduced here, reused by Task 8); the executor treats JobGone as stale — cost: one more outcome.
- Task 7: fix round 1/5 sent: I1 + M1 (P12) + M2 (P13) + M3–M5 (+ Task 6 M3 options validation).
- User: scheduler 20 → 10 min: cron 5f477b4e deleted, new job dafa7205 (3,13,23,33,43,53 * * * *).
- Task 7: fix round 1 committed 1cef021 (controller verified: 0 warnings, 914 + 226). Re-review package review-t7-r1.diff (2f1aa07..1cef021).
- Task 7: re-review 1 → all 6 ADDRESSED, implementer concerns accepted; 3 new Minors N1–N3 (deferred, see task-7-review.md); quality Approved.
- Task 7: complete (commits 9cdb243..1cef021, review clean after fix round 1).
- Task 8: started — BASE 1cef021; implementer Sonnet/high, reviewer Opus/medium.
- Task 8: impl DONE_WITH_CONCERNS at a35e600 (controller verified: 0 warnings, 914 + 257). Review package review-t8-r0.diff (1cef021..a35e600) → reviewer (Opus/medium).
- Task 8: review r0 → spec ✅, Approved (0/0/2 Minor). Implementer's "timer-start delete not lease-fenced" argument accepted by reviewer (first delete wins, no attempts to decide).
- Ruling P14 (Task 8 M1): a one-off timer start due exactly at deploy time is scheduled (comparison `DueAt < now`) — a due-now firing is not missed; PT0S = "start once on deploy" — folded into Task 9 as a separate commit together with M2 (no now() in test SQL).
- Task 8: complete (commits 1cef021..a35e600).
- Task 9: started — BASE a35e600; implementer Sonnet/high, reviewer Opus/medium.
- Task 9: impl DONE at ee07bf7 (P14 follow-up) + c5d72a3 (controller verified: 0 warnings, 914 + 301). Review package review-t9-r0.diff (a35e600..c5d72a3) → reviewer (Opus/medium).
- Task 9: review r0 → spec ✅, Approved (0/0/3 Minor, deferred — see task-9-review.md).
- Task 9: complete (commits a35e600..c5d72a3).
- Task 10: started — BASE c5d72a3; implementer Sonnet/medium, reviewer Sonnet/medium.
- Ruling P15 (Task 9 Minors, folded into Task 10 as a first commit): PollingLoop backs off after consecutive failures (cap 60 s); a failing dispatch batch is retried row by row and only failing rows are set aside as 'history_failed'; DROP lock timeouts don't skip key cleanup; EnsureAsync uses a 500 ms lock_timeout per CREATE — one poison row or lock must not stall history or every writer — cost: one more set-aside kind.
- Task 10: impl DONE_WITH_CONCERNS at 411a4ac (P15) + b7ac6f1 (controller verified: 0 warnings, 914 + 328). Review package review-t10-r0.diff (c5d72a3..b7ac6f1) → reviewer (Sonnet/medium).
- Ruling P16 (for Task 11, amends F10): the mid-batch dispatcher crash test fails the batch with a trigger that raises a non-data error (RAISE EXCEPTION, SQLSTATE P0001) on the last row — under P15 a CHECK violation is a refused row and is set aside, so F10's CHECK no longer simulates a crash — cost: none.
- Task 10 concern 2 accepted: a hand-added wrong constraint sets every row aside as history_failed; recoverable by flipping kind back to 'history'.
- Task 10: review r0 → spec ✅, Approved (0/0/4 Minor, deferred — see task-10-review.md).
- Task 10: complete (commits c5d72a3..b7ac6f1).
- Task 11: started — BASE b7ac6f1; implementer Opus/high, reviewer Opus/high.
- Task 10 minors: M1, M3, M4 folded into Task 11 as a first commit; M2 (≤ 500 savepoints in the fallback) accepted — it only runs when a batch already failed.
- Task 11: impl DONE at 7e35e96 (Task 10 follow-ups) + 1483ed6 (controller verified: 0 warnings, 914 + 359; no Core defect found). Review package review-t11-r0.diff (b7ac6f1..1483ed6) → reviewer (Opus/high).
- Task 11: review r0 → spec ✅, Approved (0/0/2 Minor, deferred — see task-11-review.md).
- Task 11: complete (commits b7ac6f1..1483ed6).
- Task 12: started — BASE 1483ed6; implementer Sonnet/medium, reviewer Sonnet/low.
- Task 11 minors M1 (job races cannot catch R15/P13 regressions; unbounded loop) and M2 (fragile month read) folded into Task 12 as a first commit.
- User asked to keep code quality / DRY in focus → Plan 2 final review must include an explicit DRY pass over the whole branch and fix the deferred duplication minors (Task 1 ext: check repeated in 12 branches; Task 5 M2 history effect list written twice; Task 6 M2 Runtime knowing a Persistence schema detail).
- Task 12: impl DONE at 13a7810 (Task 11 follow-ups) + 17150d2 (controller verified: 0 warnings, 914 + 378). Review package review-t12-r0.diff (1483ed6..17150d2) → reviewer (Sonnet/low).
- Task 12: review r0 → spec ✅, Approved (0/0/3 Minor, deferred — see task-12-review.md).
- Task 12: complete (commits 1483ed6..17150d2).
- ALL 12 PLAN 2 TASKS COMPLETE (feat/engine-runtime c47fc3c..17150d2; 914 + 378 tests). Next: final whole-branch review (Fable/high subagent) with an explicit DRY pass.
- Final review dispatched (Fable/high subagent) on review-310683b..17150d2.diff with a dedicated DRY pass; report → final-review.md.
- Final review (Fable/high) → "With fixes": 0 Critical, 4 Important (I1 timers starve behind slow handlers; I2 Runtime knows Persistence/Npgsql details; I3 history effect list twice; I4 ext: check in 12 branches), 15 Minor, 15 DRY items (D1–D15). All 9 CONTRACT duties honored.
- Ruling P17 (I1): separate timer lane — Timer/TimerStart jobs are acquired by a kind-filtered query into their own concurrency slots (`TimerConcurrency`, default 4), never blocked by service handlers; index adjusted; test with all service slots stalled — spec timer p99 < 2 s — cost: one more option and query.
- Ruling P18 (fix wave scope): I2–I4 as the review proposes; all DRY items D1–D15 (the user asked for DRY focus); Minors M1–M4, M8, M10 (request fingerprint on idempotency keys; reuse for a different command → InvalidInput), M14, and Task 6 M4 (conflict-retry test with variables); the rest of the Minors as the review's triage says (fix if "now", otherwise leave and list in the report). One fix commit per theme; Core change for I4 as its own fix(core) commit.
- Plan 3 constraint (from triage): the API never accepts a client-chosen instance id.
- Final fix wave sent to the implementer (Opus/high): 5 themed commits + triage; FIX_BASE = 17150d2.
- tick: disk had filled up (ENOSPC) — now 7.1 GiB free; implementer still running theme 5 (uncommitted changes in place) — untouched. Watch disk: Testcontainers/Docker can refill it.
- Final fix wave DONE_WITH_CONCERNS: 5 commits a4d7696, a566d68, 1dac33c, 7c0a4a4, e758993; final-fix-report.md written. Controller verified: build -warnaserror 0 warnings, Core 915/915, Integration 389/389. Concerns: migrations 0002 (lane indexes) and 0003 (fingerprint); fingerprint excludes variables (Plan 3 must document this); a shutdown release can overlap an abandoned handler; Docker Desktop VM went read-only and was restarted (exited test containers left behind). Disk now 18 GiB free.
- Re-review package review-fix-17150d2..e758993.diff (built by hand; the review-package script was not found) → reviewer set to Opus/high, scoped re-review → final-fix-review.md.
- tick: reviewer running the fix-wave re-review (no final-fix-review.md yet) — untouched. Disk 18 GiB free.
- Re-review (Opus/high) → all findings ADDRESSED; new breakage 1 Important (N1 shutdown release overlaps a running handler) + 3 Minor (N2 order in 0002, N3 timing in M14, N4 TimerConcurrency check) → ruling P19 → sent to implementer as one commit. The controller checks the diff itself (no further re-review).
- tick: P19 changes uncommitted in the tree; the implementer's test run is still going in the background (dotnet test running) — untouched.
- P19 round DONE at b7ccea1 (controller read the diff; verified build -warnaserror 0 warnings, Core 915/915, Integration 393/393).
- PLAN 2 COMPLETE: feat/engine-runtime c47fc3c..b7ccea1 + decisions doc docs/superpowers/plans/2026-11-29-plan2-kararlar.md. Not merged, not pushed.
- Next: Plan 3 (API + Host) — branch, plan written by a Fable/high subagent, pre-flight, then execution.
- Plan 3 started: ledger .superpowers/sdd/2026-11-29-engine-api/progress.md (the scheduler ticks now use this ledger).
