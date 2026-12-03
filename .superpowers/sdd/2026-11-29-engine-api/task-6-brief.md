### Task 6: Task endpoints — queries, claim, complete

**Files:**
- Create: `src/Engine.Persistence/Tasks/UserTaskStore.cs`
- Create: `src/Engine.Api/Endpoints/{TaskEndpoints,TaskAccess}.cs`, `src/Engine.Api/Contracts/Tasks.cs`
- Modify: `src/Engine.Api/EngineApiExtensions.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/UserTaskStoreTests.cs`, `tests/Engine.Integration.Tests/Api/TaskTests.cs`
- Modify: `tests/Engine.Integration.Tests/Infrastructure/Processes.cs` — add `GroupTask`: `s → <userTask id="t" ext:candidateGroups="hr" ext:formKey="review-form"/> → e` (no assignee; `UserTask`'s `${initiator}` cannot make an unassigned task: a missing variable is an `AssignmentError` incident)

**Interfaces:**
- Consumes: `IProcessEngine.CompleteUserTaskAsync`, Task 5 (`Page<T>`, `TimeKey`, `Paging`, `Pagination`, `IPageQuery`, `VariablesBinding`, `CommandResults`, `EngineCommand`), Task 3.
- Produces:
  ```csharp
  namespace Engine.Persistence.Tasks;
  public sealed record UserTaskView(Guid Id, Guid InstanceId, string ElementId, string? Assignee,
      IReadOnlyList<string> CandidateGroups, string? FormKey, DateTimeOffset? DueAt, DateTimeOffset CreatedAt);
  public enum ClaimStatus { Claimed, ClaimedByOther, NotCandidate, NotFound }
  public sealed record ClaimResult(ClaimStatus Status, UserTaskView? Task);   // Task set when Claimed
  public sealed class UserTaskStore(NpgsqlDataSource dataSource) {
      public Task<Page<UserTaskView>> ListByAssigneeAsync(string tenantId, string assignee, TimeKey? after, int limit, CancellationToken ct = default);
      public Task<Page<UserTaskView>> ListByCandidateGroupAsync(string tenantId, string group, TimeKey? after, int limit, CancellationToken ct = default);
      /// <param name="anyGroup">The caller may claim an unassigned task whatever its candidate groups (an admin).</param>
      public Task<ClaimResult> ClaimAsync(string tenantId, Guid taskId, string userId, IReadOnlyCollection<string> groups,
                                          bool anyGroup, CancellationToken ct = default);
  }
  namespace Engine.Api.Endpoints;
  internal static class TaskAccess {
      public static IResult? CheckListFilter(Caller caller, string? assignee, string? candidateGroup);   // null: allowed
      public static IResult ProblemFor(ClaimStatus status);   // ClaimedByOther → task-claimed, NotCandidate → forbidden, NotFound → task-not-found
  }
  // Contracts
  public sealed record TaskListQuery(
      [MaxLength(EdgeLimits.MaxNameLength), Storable] string? Assignee,
      [MaxLength(EdgeLimits.MaxNameLength), Storable] string? CandidateGroup,
      string? Page, [Range(1, int.MaxValue)] int? PageSize) : IPageQuery;   // [AsParameters]
  public sealed record TaskResponse(Guid Id, Guid InstanceId, string ElementId, string? Assignee, IReadOnlyList<string> CandidateGroups,
                                    string? FormKey, DateTimeOffset? DueAt, DateTimeOffset CreatedAt);
  public sealed record CompleteRequest(JsonElement? Variables);
  ```

**Rules:**
- **SQL** (all keyset on `(created_at, id)`, `after` defaulting to `Paging.Start`):
  ```sql
  -- by assignee: served by user_task_assignee (tenant_id, assignee, created_at, id)
  SELECT … FROM user_task WHERE tenant_id = $1 AND assignee = $2 AND (created_at, id) > ($3, $4) ORDER BY created_at, id LIMIT $5
  -- by candidate group: the existing GIN index on candidate_groups (K78)
  SELECT … FROM user_task WHERE tenant_id = $1 AND candidate_groups @> ARRAY[$2]::text[] AND (created_at, id) > ($3, $4) ORDER BY created_at, id LIMIT $5
  -- claim: one guarded statement, no read before it (K76)
  UPDATE user_task SET assignee = $3
  WHERE tenant_id = $1 AND id = $2 AND (assignee = $3 OR (assignee IS NULL AND ($4 OR candidate_groups && $5)))
  RETURNING …
  ```
  When the `UPDATE` returns no row, one `SELECT assignee, candidate_groups` classifies it (the guard already decided): no row → `NotFound`; `assignee = userId` (claimed by the same user meanwhile) → `Claimed` with the row; another assignee → `ClaimedByOther`; else `NotCandidate`. The column list is one constant shared by all four statements.
- **`GET /tasks` (K75)** — policy `Tasks`, `[AsParameters] TaskListQuery`. Exactly one of `assignee`, `candidateGroup`, else `invalid-request` (`TaskAccess`; lengths and storability are the attributes'). A non-admin may ask only for `assignee == caller.UserId` or a `candidateGroup` in `caller.Groups`, else `forbidden`. A group listing includes tasks already assigned (spec 5.9: a user sees the tasks of their groups).
- **`POST /tasks/{id:guid}/claim`** — policy `Tasks`; `ClaimAsync(…, caller.UserId, caller.Groups, anyGroup: caller.IsAdmin)`; `Claimed` → 200 `TaskResponse`; otherwise `TaskAccess.ProblemFor`. No `Idempotency-Key` (K81: a repeat by the holder is already a success); no history row (K76); no unclaim.
- **`POST /tasks/{id:guid}/complete` (K77)** — policy `Tasks`, `EngineCommand`, body `CompleteRequest`. Admin: `engine.CompleteUserTaskAsync(…, completedBy: caller.UserId, key)` directly. Anyone else: `ClaimAsync` first (spec 5.9: completing an unassigned task claims it); `Claimed` → complete; `NotFound` → complete anyway, so the engine answers (`Duplicate` for a keyed retry of a completed task, else `task-not-found`); `ClaimedByOther`/`NotCandidate` → `ProblemFor`. A claim stays when the completion is then refused (for example `invalid-variables`). → `CommandResults.Ok`.

- [ ] **Step 1: Failing tests**

```csharp
// UserTaskStoreTests : DatabaseTest (RuntimeHarness: UserTask process, assignee ${initiator}, candidates hr,it)
[Fact] public async Task Tasks_of_an_assignee_page_by_creation() {
    /* 5 starts with initiator alice; limit 2 → pages 2, 2, 1; HasMore true, true, false; no overlap; order (created_at, id) */
}
[Fact] public async Task Tasks_of_a_candidate_group_include_assigned_ones() { }
[Fact] public async Task Other_tenant_tasks_are_not_listed() { }
[Fact] public async Task Claim_sets_the_assignee_once() {
    /* a GroupTask (unassigned, candidates hr): alice [hr] → Claimed; bob [hr] → ClaimedByOther; alice again → Claimed;
       carol [finance] on another unassigned task → NotCandidate; carol with anyGroup → Claimed; Guid.NewGuid() → NotFound */
}
[Fact] public async Task Concurrent_claims_have_one_winner() {     // Review Focus 2
    /* one unassigned hr task; 20 parallel ClaimAsync by u1..u20 (all [hr]) → exactly one Claimed, 19 ClaimedByOther;
       the row's assignee is the winner */
}

// TaskTests : ApiTest (Deployer deploys, Service starts)
[Fact] public async Task User_lists_own_tasks_and_group_tasks() { /* alice: ?assignee=alice → her task; ?candidateGroup=hr → all hr tasks */ }
[Theory] [InlineData("")] [InlineData("?assignee=alice&candidateGroup=hr")]
public async Task Listing_needs_exactly_one_filter(string query) { /* 400 invalid-request */ }
[Theory] [InlineData("?assignee=bob")] [InlineData("?candidateGroup=finance")]
public async Task User_cannot_list_others_tasks_or_foreign_groups(string query) { /* alice → 403 forbidden; Admin → 200 */ }
[Fact] public async Task Claim_rules() {
    /* alice claims → 200 assignee alice; bob → 409 task-claimed; carol [finance] on a GroupTask → 403 forbidden; random id → 404 task-not-found */
}
[Fact] public async Task Completing_an_unassigned_task_claims_it() {
    /* bob completes a GroupTask → 200; history (dispatched) UserTaskCompleted data.completedBy == "bob" */
}
[Fact] public async Task Task_claimed_by_another_is_409_for_users_and_completable_by_an_admin() {
    /* alice claims; bob completes → 409 task-claimed; Admin completes → 200, completedBy admin-1 */
}
[Fact] public async Task Retried_keyed_completion_replays_instead_of_404() {   // Review Focus 1
    /* alice completes her task with key k → 200 id A; again with key k → 200 id A, Idempotent-Replayed: true */
}
[Fact] public async Task Completion_variables_reach_the_instance() { /* TwoTasks: Admin completes t1 {approved:true} → GET instance variables.approved true */ }
[Fact] public async Task Refused_completion_keeps_the_claim() { /* bob completes a GroupTask with {"variables":{"s":"\u0000"}} (passes the edge, refused by the runtime after the claim) → 400 invalid-variables; the task's assignee is bob */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~UserTaskStore|FullyQualifiedName~Api.Task"` → FAIL.
- [ ] **Step 3:** Implement the store, `TaskAccess`, the endpoints and the contracts; register `UserTaskStore` in `AddEngineApi`.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → all PASS.
- [ ] **Step 5:** Commit: `feat(api): task queries, guarded claim and complete`

**Review focus:** the claim has no read-then-write window (the follow-up read only names the reason); the `NotFound` branch defers to the engine; non-admins cannot widen a listing; group queries stay tenant-filtered; paging has no first-page special case.

---

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q7), and **Q4 amends G7** (read it). The findings that change this task's text, in full:

**G7 — Task 6 (K76/K77), against spec §5.12: every user completion writes the claim first, also for the user's own task.**
- The claim is `UPDATE user_task SET assignee = $3 WHERE … (assignee = $3 OR …)` (plan:923–925), and K77 runs it before every non-admin completion. Spec §5.11 puts task completions at 50 % of the load.
- So a user completing their own task costs an extra transaction and a row write (a new tuple plus WAL) before the engine's commit deletes the row. That is against §5.12 ("bir adımda en fazla 3–4 satır yazma") and adds a round trip to the p99 50 ms budget. It also makes re-claim by the holder a write.
*Ruling:*
- "The claim `UPDATE` applies only to an unassigned task: `… AND assignee IS NULL AND ($4 OR candidate_groups && $5) RETURNING …`. When it returns no row, the one classification `SELECT` decides as before. `assignee = userId` gives `Claimed` with the row, without a write.
- Before `ClaimAsync`, the completion path reads `assignee` and `candidate_groups` once. Assigned to the caller → complete at once. Unassigned → `ClaimAsync`. Other outcomes → `ProblemFor`.
- This is race-free: an assigned task can never change its assignee, because there is no unclaim and the guard requires `assignee IS NULL`. `Concurrent_claims_have_one_winner` and `Claim_rules` stay as they are."
*If wrong:* one extra read on the unassigned path. The common path (the assignee completes) saves a write and a transaction.


**G15 — Task 6: the claim's classification `SELECT` does not state its tenant filter.**
The `UPDATE` filters on `tenant_id` (plan:924); the follow-up "`SELECT assignee, candidate_groups`" (plan:927) names no `WHERE`.
*Ruling:* "The classification read is `SELECT … FROM user_task WHERE tenant_id = $1 AND id = $2`. `Other_tenant_tasks_are_not_listed` gains a claim by a t2 caller on a t1 task → `NotFound`."
*If wrong:* none.


**G14 — DRY and magic numbers the plan writes in.**
- Tenant: the pattern `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$` (K60) repeats `EdgeLimits.MaxTenantLength = 64` as a literal.
- Process key: `ProcessKeyRouteConstraint` "1–255 chars" (plan:658) is a literal outside `EdgeLimits`.
- Paging: `TaskListQuery` re-declares `Page` and `[Range] PageSize` that `PageQuery` already declares (plan:768, 906–909).
- Read models: `DefinitionSummary` ≡ `DefinitionResponse`, `UserTaskView` ≡ `TaskResponse`, `IncidentView` ≡ `IncidentResponse`.
*Ruling:*
- "The tenant pattern is built from `EdgeLimits.MaxTenantLength`.
- `EdgeLimits.MaxProcessKeyLength = 255` is used by the route constraint.
- `GET /tasks` takes two `[AsParameters]` parameters, `TaskFilter(Assignee, CandidateGroup)` and `PageQuery`, so the paging rule is declared once.
- Persistence views and API responses stay separate types (the API contract must not move with the store). Each area maps them in one static method."
*If wrong:* none.


**G1 — Tasks 5, 6 and 7: the OpenAPI document is a 500 while an `[AsParameters]` record has a validation attribute on a positional parameter.**
- Evidence: the plan declares `PageQuery(string? Page, [Range(1, int.MaxValue)] int? PageSize)` (plan:768) and `TaskListQuery([MaxLength…, Storable] string? Assignee, …, [Range(1, int.MaxValue)] int? PageSize)` (plan:906–909), both bound with `[AsParameters]`.
- Probe: with Microsoft.AspNetCore.OpenApi 10.0.15, `GET /openapi/v1.json` throws `InvalidCastException: Unable to cast 'System.Attribute[]' to 'IEnumerable<ValidationAttribute>'`. The throw is at `CustomAttributeExtensions.GetCustomAttributes[T](ParameterInfo)` ← `JsonNodeSchemaExtensions.ApplyParameterInfo`, and the request ends as a 500.
- The same `[AsParameters]` record without attributes works. So do `[Range]` on a plain query parameter and `[MaxLength]` on a JSON-body record's parameter.
- Every test in Task 7's `OpenApiTests` fails, and the production document is down.
*Ruling:* "In a record bound with `[AsParameters]` (`PageQuery`, `TaskListQuery`), every validation attribute takes the `property:` target, for example `[property: Range(1, int.MaxValue)] int? PageSize` and `[property: MaxLength(EdgeLimits.MaxNameLength), Storable] string? Assignee`. `StorableAttribute` keeps `AttributeTargets.Property | AttributeTargets.Parameter`. JSON-body records (`StartRequest`, `CancelRequest`) and plain handler parameters keep parameter targets. Task 7's `Document_is_served_anonymously` is the guard."
*Verified:* with `[property: …]`, and also with a class with `init` properties, the document is 200. Validation still refuses `pageSize=0`, a too-long assignee and `a%00` with 400, and accepts `pageSize=3`.
*If wrong:* none; the attributes keep their meaning.


**G11 — Tasks 5 and 6: a body-less `POST …/start` or `POST /tasks/{id}/complete` is a 400.**
- `StartRequest` and `CompleteRequest` are required body parameters. Spec §5.9 shows bodies whose members are all optional, and a completion without variables is common.
- Minimal APIs answer an empty body with a 400 "Required parameter".
*Ruling:* "Both bodies are optional: `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StartRequest? body` (and `CompleteRequest?`). A missing body means no variables and no business key. Add one body-less row to `Start_is_201…` and to `Completing_an_unassigned_task_claims_it`."
*If wrong:* clients must send `{}`; nothing else changes.


**G8 — All tasks, against the move to Windows (`3d4bf9f`): the plan's test commands assume Docker and an unlimited connection budget.**
- K45 and the Tests constraint (plan:55) speak of "one container". Every step runs plain `dotnet test …`.
- On this machine there is no Docker. `PostgresFixture` then needs `ENGINE_TEST_POSTGRES`, and the server allows 100 connections.
- Plan 3 adds about 20 test classes, each with a `TestDatabase` pool (up to 30, TestDatabase.cs:12) and a factory pool (`Engine:MaxPoolSize` 8). At xunit's default parallelism this can exhaust the server ("too many clients"); the hand-over runs with `-maxThreads 3`.
*Ruling:*
- "Where Docker is absent, every test step runs with `ENGINE_TEST_POSTGRES=Host=127.0.0.1;Port=5432;Username=postgres;Database=postgres;Options='-c synchronous_commit=off'`.
- Use the test executable `tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -maxThreads 3`, with `-class`/`-namespace` filters in place of `--filter`.
- `EngineApiFactory` keeps `Engine:MaxPoolSize` 8. No API test holds more than 20 connections at once.
- The task reports state which mode ran."
*If wrong:* slower test runs; no code change.


## Controller notes

- **Tasks 1–5 are done.** Reuse Task 5's `Page<T>`, `TimeKey`, `Paging`, `Pagination`, `IPageQuery`, `PageQuery`, `VariablesBinding` (its `required` flag from G6: `false` for the completion body), `CommandResults`, `EngineCommand`, and Task 3's `ApiProblem`, `EdgeLimits`, `StorableAttribute`, `Caller`. Names in the plan may differ slightly from what was built: read the current files and follow them.
- **G7 + Q4, worked out — the completion path for a non-admin:**
  1. One read of the task (tenant-filtered, G15) through the store's single "find" method — the same statement `ClaimAsync` uses for its classification. No second copy of that SQL.
  2. No row → complete anyway, so the engine answers (`Duplicate` for a keyed retry of a completed task, else `task-not-found`). This keeps Review Focus 1 (`Retried_keyed_completion_replays_instead_of_404`); G7's "other outcomes → ProblemFor" does not cover `NotFound`.
  3. Assigned to the caller → complete at once, no claim write.
  4. Unassigned → `ClaimAsync` (guarded `UPDATE … AND assignee IS NULL AND ($4 OR candidate_groups && $5)`), then the plan's outcome rules.
  5. Assigned to someone else → `task-claimed` (409).
  Admins complete directly, as the plan says.
- **`ClaimAsync` after G7:** when the guarded `UPDATE` returns no row, the classification read returns the shared column list (not only `assignee, candidate_groups`), so `assignee = userId` gives `Claimed` with the row and without a write. Put Q4's premise in a comment on `ClaimAsync`: race-free because an assigned task never changes its assignee (no unclaim, no reassign); a future unclaim/reassign must revisit this and the completion path.
- **G14 for this task:** `GET /tasks` takes `[AsParameters] TaskFilter(Assignee, CandidateGroup)` and `[AsParameters] PageQuery` (Task 5's), not a `TaskListQuery` that re-declares paging. `TaskFilter`'s attributes use the `property:` target (G1): `[property: MaxLength(EdgeLimits.MaxNameLength), Storable]`. `UserTaskView` (Persistence) and `TaskResponse` (API) stay separate; one static mapping method.
- **G11 for this task:** `CompleteRequest` is an optional body (`[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CompleteRequest? body`); add a body-less row to `Completing_an_unassigned_task_claims_it`.
- **Tests to keep or add:** `Concurrent_claims_have_one_winner` and `Claim_rules` stay as written; G15's t2-on-t1 claim → `NotFound` goes into `Other_tenant_tasks_are_not_listed`; add one test that a user completing their own assigned task makes no claim write (e.g. the row's `xmin` or an `UPDATE` count does not change before the engine's commit — pick a check that reads the database, not a log line).
- **Test commands:** as G8. Step 2's filter: `-class "*.UserTaskStoreTests" -class "*.TaskTests"`.
- **Ruling Q8 (after Task 3's review):** every problem goes through the API's own `ProblemWriter` (always problem+json, counted once); a `BadHttpRequestException` (binding, body size, media type) gets a fixed `detail` per status from `ProblemCatalog.DetailFor`, never the framework's message, so assert codes and fixed details, not framework wording. Endpoint-built details through `ApiProblem` are fine. `ApiProblem` refuses extension names that collide with the problem's own members. The role policies also require an authenticated user.
- **After Tasks 4–5 (`ee3a7f6`, `150791e` + fix `bd6a304`):** what was actually built, so you reuse it as it is:
  - `Paging.ReadAsync(command, limit, read, ct)` adds the LIMIT parameter itself (`limit + 1`; `limit` must be 1 … `int.MaxValue - 1`); do not add a LIMIT parameter in the caller. `Paging.Start` is the "before everything" `TimeKey`, so one SQL text serves every page.
  - `PageTokens` decodes strictly (every key member required, unknown members refused); a bad token → 400 with the fixed text. `Pagination.TryResolve` checks only the upper page-size bound; `PageQuery`'s `[property: Range(1, int.MaxValue)]` does the lower one.
  - Also there: `JsonText`, `IdempotentCommand`, `CommandResults` (replay header), `Pg.Integer(int?)`, `ApiCalls.JsonAsync` (the one JSON-body helper in tests), `BpmnParser.MaxProcessKeyLength` (behind `EdgeLimits.MaxProcessKeyLength`).
  - Lesson from Task 5's review: an existence check must not read the state or other large columns; when an endpoint needs "does it exist for this tenant?", use a query that selects no payload.
  - Write each new test before its code and run it red first; the report shows the RED evidence per test class.
