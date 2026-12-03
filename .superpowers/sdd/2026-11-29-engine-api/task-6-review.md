# Task 6 review (Opus / medium) — bd6a304..b737d3d

**Task quality: Approved.** Critical: none. Important: none.

## Spec compliance: ✅
- Files list complete; `TaskFilter` + `PageQuery` replace `TaskListQuery` (G14), `property:` targets on both attributes (G1 by reading; the document check is Task 7's).
- Claim is G7's guarded `UPDATE … AND assignee IS NULL AND ($4 OR candidate_groups && $5) RETURNING {Columns}`, no read before it; the follow-up `FindAsync` only names the reason; Q4 comment on `ClaimAsync`; a holder's re-claim is `Claimed` without a write (`xmin` test).
- G15: find and claim tenant-filtered; t2 claiming t1's task → `NotFound`, assignee stays null; the test fails if either statement loses its tenant filter.
- Completion path: the five steps exactly in `TaskAccess.CheckCompletionAsync`; `NotFound` defers to the engine (`Retried_keyed_completion_replays_instead_of_404`).
- Listing: non-admins only their own user id or a group they hold; tenant-filtered; one SQL text per list from `Paging.Start`; LIMIT from `Paging.ReadAsync`.
- G11 optional `CompleteRequest` with a body-less row; required tests as the brief says.
- Implementer's points judged: "a claim stays after a refused completion" is K77's text, documented (`TaskAccess`) and tested; a non-keyed retry by the same user works (step 3). Blank filter → 400 consistent with `CallerResolver`. The three RED-pass tests can fail on plausible wrong implementations. `Pg.GetDateTimeOffsetOrNull` correct.
- Races traced: two completers of one unassigned task → one claims, the other 409; the engine deleting the task between read and claim → 404 from the engine; an admin claim in between → 409. Variables are checked before the claim, so a bad body never leaves a claim.
- ⚠️ G1 against the real OpenAPI document (Task 7's guard); the runtime's own refusal codes (taken from the green run).

## Minor
1. `TaskAccess.cs:69` repeats `ClaimAsync`'s classification (`holder == caller.UserId ? Claimed : ClaimedByOther`); Q4 names both places for a future unclaim/reassign. One static classifier on the store.
2. `A_user_completing_their_own_task_makes_no_claim_write` cannot tell "skips the claim" from "claims and matches no row" (the guard makes both write nothing); it proves G7's no-row-write goal only.
3. Candidate-group list: the GIN index is on `candidate_groups` alone, so each page bitmap-scans the group across tenants and top-N sorts (plan-mandated, K78). Final review / p99 budget (§5.11), e.g. a later `btree_gin (tenant_id, candidate_groups)`.
4. Coverage: `DueAt` with a value never read (`GetDateTimeOffsetOrNull` non-null branch); `Refused_completion_keeps_the_claim` does not retry to 200.
5. Test magic numbers: `new string('a', 257)`/`('g', 257)` → `EdgeLimits.MaxNameLength + 1`; `pageSize=201` → the options' maximum.
6. `AssigneeAsync` duplicated in `TaskTests` and `UserTaskStoreTests`.
7. `JobStore.cs:154` reads a nullable `DateTimeOffset` inline like the new helper (pre-existing; final review).

## Controller decision (small fix round, one commit; then a narrow re-review, Sonnet / low)
- Minor 1 (DRY is an owner rule): one static classifier on `UserTaskStore` used by `ClaimAsync` and `CheckCompletionAsync`; the Q4 comment names that one place.
- Minor 2: keep the test, but its name/comment says what it proves (no row write for the caller's own task).
- Minor 4: a task with a due date read back through the store and the API; `Refused_completion_keeps_the_claim` retries with a valid body → 200.
- Minors 5, 6: fix (test-only).
- Minors 3, 7: for the final review (3 plan-mandated, 7 pre-existing).

## Fix-round re-review (Sonnet / low) — b737d3d..e5fc49c
Verdict: Approved
- ✅ Minor 1: `UserTaskStore.Classify` is the only holder-vs-user rule; used by `ClaimAsync` (UserTaskStore.cs, end of ClaimAsync) and `TaskAccess.CheckCompletionAsync` (TaskAccess.cs:~73). No `holder == userId` copy is left in the API. The remarks (TaskAccess.cs:~58, UserTaskStore.cs ClaimAsync remarks) name `Classify`.
- ✅ Completion path traced: admin returns null; no task gives NotFound, so null and the engine answers; own task gives Claimed, so null and no write; unassigned gives NotCandidate, so `ClaimAsync` decides (Claimed/NotCandidate/ClaimedByOther/NotFound as before); other's task gives ClaimedByOther, so 409. Same behavior as before.
- ✅ Minor 2: test renamed `Completing_ones_own_task_writes_no_row_of_the_task`; its comment claims only "no UPDATE of the task row" and says what it cannot tell.
- ✅ Minor 4: `A_due_time_is_listed` (TaskTests) and `A_due_time_is_read_back` (UserTaskStoreTests) cover the non-null `dueAt` through the API and through Find/List. `Refused_completion_keeps_the_claim` now retries with a valid body and expects 200 and 0 open tasks.
- ✅ Minor 5: no 257/201 literals left in the two touched test files; they use `EdgeLimits.MaxNameLength + 1` and `new ApiOptions().MaxPageSize + 1`.
- ✅ Minor 6: one `AssigneeAsync` in Infrastructure/TaskRows.cs:10; old private copies gone; both SQL statements are parameterized (Dapper, `@taskId`, `@dueAt`).
- Extra: `Classify_says_how_a_task_stands_for_a_user` covers the four branches directly; it can fail.
- New findings: none Critical or Important.
- Minor: `TaskRows` opens its own connection and uses raw SQL, while `DatabaseTest` has `ScalarAsync` for the same job. It is test-only and the helper is shared between two classes, so I accept it.
- Not run: build and tests (another agent does that). I did not check that `EdgeLimits` is accessible from the test project.
