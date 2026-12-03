# Task 6 report: task queries, guarded claim and complete

Commit: `b737d3d4cd5ffe4a074c1f224dd71ea5c8e17c60` (`feat(api): task queries, guarded claim and complete`), on `claude/bpmn-project-review-4debd3`; `src/` and `tests/` only (10 files, +1127).

## Changes
- Persistence: `Tasks/UserTaskStore.cs` (`UserTaskView`, `ClaimStatus`, `ClaimResult`, `UserTaskStore`: `ListByAssigneeAsync`, `ListByCandidateGroupAsync`, `FindAsync`, `ClaimAsync`). One `Columns` constant is shared by the four statements (find, by assignee, by candidate group, claim `UPDATE ... RETURNING`) and one `ReadView`. Both list statements have no first-page variant: `after` defaults to `Paging.Start` and `Paging.ReadAsync` adds the LIMIT. `Pg.cs`: `Boolean(bool)` and `GetDateTimeOffsetOrNull` (next to the other `...OrNull` readers).
- Api: `Contracts/Tasks.cs` (`TaskFilter`, `TaskResponse`, `CompleteRequest`), `Endpoints/TaskAccess.cs` (`CheckListFilter`, `ProblemFor`, `CheckCompletionAsync`), `Endpoints/TaskEndpoints.cs` (`GET /tasks`, `POST /tasks/{id:guid}/claim`, `POST /tasks/{id:guid}/complete`, one `ToResponse`), `EngineApiExtensions` (`UserTaskStore` registered, module mapped).
- Tests: `UserTaskStoreTests` (10), `TaskTests` (36 rows), `Processes.GroupTask` plus its row in `ProcessesTests`.

## How the rulings and notes were applied
- **G1**: `TaskFilter` uses `[property: MaxLength(EdgeLimits.MaxNameLength), Storable]`; `PageQuery` (Task 5) already has `[property: Range]`. `StorableAttribute` unchanged. `Unusable_filter_is_400` (256+ chars, `%00`, for both members) and `Bad_paging_is_400` exercise them. Not probed against the OpenAPI document (Task 7's `Document_is_served_anonymously` is the guard; no OpenAPI wiring exists yet).
- **G14**: `GET /tasks` takes `[AsParameters] TaskFilter` and `[AsParameters] PageQuery`; no `TaskListQuery`. `UserTaskView` (Persistence) and `TaskResponse` (API) are separate; `TaskEndpoints.ToResponse` is the one mapping.
- **G15**: the classification read is `FindSql` = `SELECT {Columns} FROM user_task WHERE tenant_id = $1 AND id = $2`. `Other_tenant_tasks_are_not_listed` has the t2 claim (`anyGroup: true`) on a t1 task: `NotFound`, assignee still null; `Group_listing_is_filtered_by_tenant` and `Claim_of_another_tenants_task_is_404` repeat it through the API.
- **G11**: `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CompleteRequest?`. `Completing_an_unassigned_task_claims_it` is a Theory with `{}` and a body-less row.
- **G8/Q5**: tests ran on the local server (`ENGINE_TEST_POSTGRES`), `-maxThreads 3`.
- **Q8**: every problem is an `ApiProblem`; no second writer. Tests assert codes, not framework wording.
- **G7 + Q4, the claim**: `ClaimSql` is `UPDATE ... WHERE tenant_id = $1 AND id = $2 AND assignee IS NULL AND ($4 OR candidate_groups && $5) RETURNING {Columns}`. When it returns no row, `FindAsync` classifies: no row -> `NotFound`; no assignee -> `NotCandidate`; assignee is the user -> `Claimed` with the row, no write; another assignee -> `ClaimedByOther`. `ClaimAsync` carries the Q4 comment (race-free because an assigned task never changes its assignee: no unclaim, no reassign; a future unclaim/reassign must revisit this and the completion path). `A_claim_by_the_assignee_writes_nothing` checks `xmin` of the row before and after.
- **G7 + Q4, the completion path** (`TaskAccess.CheckCompletionAsync`, called by `TaskEndpoints.CompleteAsync` after the variables are shaped):
  1. Admin: nothing is read or claimed; the engine completes directly (`completedBy` = admin's user id; `Task_claimed_by_another_is_409_for_users_and_completable_by_an_admin`).
  2. Others: one `UserTaskStore.FindAsync` (the same statement the claim classifies with; tenant-filtered).
  3. No row -> `NotFound` -> no refusal, the engine answers (replay for a keyed retry: `Retried_keyed_completion_replays_instead_of_404`; else `task-not-found`: `Completing_an_unknown_task_is_404`).
  4. Assigned to the caller -> complete at once, no claim write (`A_user_completing_their_own_task_makes_no_claim_write`).
  5. Unassigned -> `ClaimAsync(..., anyGroup: false)`; `Claimed` or `NotFound` (the task vanished) -> complete, `NotCandidate` -> 403 `forbidden`; assigned to someone else -> `task-claimed` 409 (`ProblemFor`).
  A claim stays when the engine then refuses (`Refused_completion_keeps_the_claim`: `{"s":"\u0000"}` -> 400 `invalid-variables`, assignee bob, task still open). A non-object `variables` is refused before any claim (`Variables_that_are_not_an_object_are_400_and_claim_nothing`).
- **Listing rules** (`TaskAccess.CheckListFilter`): exactly one of `assignee`/`candidateGroup` else 400 `invalid-request`; a blank value is also 400; a non-admin may ask for `assignee == caller.UserId` or a group in `caller.Groups` else 403 `forbidden`; an admin may ask for any. A group listing includes assigned tasks.
- **No-claim-write test** reads the database: a trigger created in the test's own database logs every `UPDATE` of `user_task` (the engine only deletes rows). The holder's completion leaves the log at 0; a positive control in the same test (bob completes an unassigned task) takes it to 1.

## Decisions the brief did not settle
- `CheckCompletionAsync` lives in `TaskAccess` (the access rules of tasks), next to the other two members the brief names; the endpoint stays thin.
- Blank filter values are 400 (`?assignee=`, `?candidateGroup=%20`): a user id or group is never blank (`CallerResolver`), so a blank filter is a malformed request, not an empty list.
- `FindAsync` is public on the store (the brief's interface lists three members; the "single find statement" needs a caller outside the store).
- Claim is registered with `EngineQuery` plus `ProducesProblem(409)` (no `IdempotentCommand`: K81); complete with `EngineCommand`.
- Detail strings of the new problems are fixed texts that name no value.
- The admin's completion does not claim or reassign (Q4).

## RED evidence (Step 2)
A compiling stub of `UserTaskStore` (lists empty, `FindAsync` null, `ClaimAsync` `NotFound`) and no endpoints. `-class "*.UserTaskStoreTests" -class "*.TaskTests" -class "*.ProcessesTests"`: Total 59, Failed 43.
- `UserTaskStoreTests` (10): 9 failed at behavior level, for example `Claim_sets_the_assignee_once` (`Expected: Claimed / Actual: NotFound`), `Tasks_of_an_assignee_page_by_creation` (`Expected [2, 2, 1] / Actual [0]`), `Concurrent_claims_have_one_winner` (`Assert.Single() ... collection was empty`). `Other_tenant_tasks_are_not_listed` passed against the stub (empty and `NotFound` are also its expected answers); its guard is real only with the store: it asserts after rows exist in t1.
- `TaskTests` (36 rows): 34 failed, every route unmapped: `Expected: OK / Actual: NotFound`, `Expected 403, got 404 ... not-found`, `Expected 400, got 404`. Two passed: `Listing_needs_a_token` and `Task_routes_need_a_token_and_a_guid` (the fallback policy answers 401 and an unmapped route 404 before any endpoint exists).
- `ProcessesTests` (13, the new `GroupTask` row included): passed.
- After the implementation, the same filter: Total 59, 0 failed. No other failure occurred on the way.

## Verification
| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 918 passed, 0 failed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3 -class "*.UserTaskStoreTests" -class "*.TaskTests" -class "*.ProcessesTests"` | `ENGINE_TEST_POSTGRES` local PG 18, `-maxThreads 3` | Total 59, 0 failed, 0 errors |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` (full) | same | Total 797 (750 + 47), 0 failed, 0 errors, 437 s tests; process exited normally, no run databases left behind |

New tests: 47 = `UserTaskStoreTests` 10 + `TaskTests` 36 + 1 `ProcessesTests` row.

## SuppressMessage
None.

## Unsure / not done
- G1 is untested at the OpenAPI document level here (Task 7). `GET /tasks` is the first handler with two `[AsParameters]` parameters; Task 7's document test is where a problem would show.
- DRY, not touched: `JobStore.cs:154` reads a nullable `DateTimeOffset` inline, the same as the new `Pg.GetDateTimeOffsetOrNull`.
- `Paging.Start` (`DateTimeOffset.MinValue`) as a timestamptz parameter works against PostgreSQL 18 (every first page of the list tests uses it).
- The Bash tool rejected one heredoc with `'''` in it; the store and tests were written with the file tools.

## Fix round

Commit: `e5fc49c20d1bc2adedde26a98fa9c54f47ce86ea` (`fix(api): Task 6 review follow-ups`), `src/` and `tests/` only (5 files, +122/-31).

- Minor 1: `UserTaskStore.Classify(UserTaskView?, string userId)` (public static, returns `ClaimResult`) is the one rule: no task -> `NotFound`, unassigned -> `NotCandidate`, held by the user -> `Claimed` (with the task), else `ClaimedByOther`. `ClaimAsync` returns it after the guarded `UPDATE` matched nothing; `TaskAccess.CheckCompletionAsync` calls it on its read, and only a `NotCandidate` result (no one holds it) goes on to `ClaimAsync`. The Q4 comment on `ClaimAsync` now names `Classify` and the completion path as the two places a future unclaim/reassign must revisit. New test `Classify_says_how_a_task_stands_for_a_user` (4 cases).
- Minor 2: renamed to `Completing_ones_own_task_writes_no_row_of_the_task`, with a comment that it proves no UPDATE of the row (it cannot tell a skipped claim from a no-match claim; the store-level `A_claim_by_the_assignee_writes_nothing` and `Classify` cover the rest). The positive control stays.
- Minor 4: `A_due_time_is_read_back` (store: `FindAsync` and a group list) and `A_due_time_is_listed` (API `dueAt`); no engine path sets `due_at`, so `TaskRows.SetDueAsync` updates the row. `Refused_completion_keeps_the_claim` now retries as bob with `{"variables":{"s":"ok"}}` -> 200 and the task is gone.
- Minor 5: `EdgeLimits.MaxNameLength + 1` for both long filters; the page-size row is `new ApiOptions().MaxPageSize + 1`.
- Minor 6: `Infrastructure/TaskRows.cs` (`AssigneeAsync`, `SetDueAsync`, taking the data source); both test classes use it, the two private copies are gone.
- Minors 3 and 7: untouched, as decided.

RED evidence: the two due-time tests were run against a temporary mutant of `Pg.GetDateTimeOffsetOrNull` that always returns `null` (restored; `git diff` of `Pg.cs` empty): both failed (`Expected: 2027-01-02T03:04:05+00:00 / Actual: null`; the API row `... requires an element of type 'String', but the target element has type 'Null'`). `Classify_says_how_a_task_stands_for_a_user` is red before the change only as a compile error (`Classify` did not exist). The retry-to-200 step and the renamed test could not be red: they assert behavior the implementation already has.

| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 918 passed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` (full) | `ENGINE_TEST_POSTGRES` local PG 18, `-maxThreads 3` | Total 800 (797 + 3), 0 failed, 0 errors, 367 s tests; exited normally, no leftover databases |

SuppressMessage: none.
