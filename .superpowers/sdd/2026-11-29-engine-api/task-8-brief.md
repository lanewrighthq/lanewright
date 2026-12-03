### Task 8: API integration and authorization-matrix tests

**Files:**
- Test: `tests/Engine.Integration.Tests/Api/{AuthorizationMatrixTests,ApiScenarioTests,InternalErrorTests}.cs`
- Modify (only if a test finds a defect): the file that owns it, with the fix in the same commit

**Interfaces:**
- Consumes: every endpoint; `TestCaller`; `EndpointDataSource` (to check coverage).

**Rules — the matrix (K61).** ✓ = the policy lets it through (any status but 401/403), ✗ = 403 `forbidden`. Anonymous is 401 `unauthenticated` on every row. Calls use random ids, so an allowed call ends in 404 or 400, never in a rule-based 403 (tasks: `?assignee=<the caller's own id>`).

| Endpoint | Admin | Deployer | Service | User |
|---|---|---|---|---|
| `POST /deployments` | ✓ | ✓ | ✗ | ✗ |
| `GET /process-definitions/{key}`, `…/xml` | ✓ | ✓ | ✓ | ✗ |
| `POST /process-definitions/{key}/start` | ✓ | ✗ | ✓ | ✗ |
| `GET /process-instances/{id}`, `…/history` | ✓ | ✗ | ✓ | ✗ |
| `POST /process-instances/{id}/cancel`, `PATCH …/variables` | ✓ | ✗ | ✗ | ✗ |
| `GET /tasks`, `POST /tasks/{id}/claim`, `POST /tasks/{id}/complete` | ✓ | ✓ | ✓ | ✓ |
| `GET /incidents`, `POST /incidents/{id}/retry` | ✓ | ✗ | ✗ | ✗ |
| `GET /me` | ✓ | ✓ | ✓ | ✓ |
| `GET /health/live`, `/health/ready`, `/health`, `/openapi/v1.json` | anonymous ✓ for all |

- [ ] **Step 1: Tests**

```csharp
// AuthorizationMatrixTests : ApiTest
public static TheoryData<string, string, string, string> Matrix { get; }   // (method, path, caller name, "allowed" | "forbidden" | "unauthenticated"): every cell above, plus Anonymous per row
[Theory] [MemberData(nameof(Matrix))]
public async Task Policy_decides_every_endpoint(string method, string path, string caller, string expected) {
    /* allowed: status not 401 and not 403; forbidden: 403 forbidden; unauthenticated: 401 unauthenticated */
}
[Fact] public void Matrix_covers_every_endpoint() {
    /* every RouteEndpoint of EndpointDataSource with an HTTP method (except health and the document) has ≥ 1 row per caller */
}

// ApiScenarioTests : ApiTest
[Fact] public async Task Leave_request_end_to_end() {
    /* Deployer deploys UserTask; Service starts {initiator: "alice"}; alice lists ?assignee=alice → 1; completes {approved: true};
       Service GET instance → Completed; dispatch; history has UserTaskCompleted with completedBy alice and ends with InstanceEnded */
}
[Fact] public async Task Tenants_are_isolated() {
    /* t1 deploys and starts; a t2 caller: start p → 404 definition-not-found, GET instance → 404, ?assignee=alice → empty, /incidents → empty */
}
[Fact] public async Task Each_refusal_is_counted_once() {
    /* invalid deployment (422), unknown instance (404), forbidden (403): engine.api.problems has exactly one measurement per code */
}

// InternalErrorTests : ApiTest — ConfigureServices replaces IProcessEngine with a stub that throws
//   new InvalidOperationException("Host=db;Password=secret") from StartAsync
[Fact] public async Task Unexpected_failure_is_a_bare_500() {
    /* POST start → 500 internal-error; body has traceId and no "secret", no "detail"; Logs has UnexpectedFailure with the exception */
}
[Fact] public async Task Transient_database_failure_is_503_with_retry_after() { /* stub throws a transient DbException → 503 database-unavailable, Retry-After 5 */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Engine.Integration.Tests.Api"` → expected PASS on the first run; any failure is a defect of an earlier task: fix it in its owning file, re-run.
- [ ] **Step 3:** `dotnet build -warnaserror && dotnet test` → 0 warnings; Core + all integration tests PASS.
- [ ] **Step 4:** Commit: `test(api): authorization matrix, end-to-end scenarios and failure shapes`

**Review focus:** the matrix is generated from one table, not 60 hand-written facts; coverage is checked against the real endpoint list; the failure tests prove the 500 shape through HTTP, not only in the unit test.

---

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q8), in particular **Q5** (local-server test runs) and **Q8** (one problem writer). The findings that change this task's text, in full:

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


**G9 — Tasks 3, 4 and 8: Kestrel's own refusals are not problem+json and are not counted.**
- Probe: `GET /tasks%00x` → 400 with an empty body, answered by Kestrel before the app. Kestrel likewise answers other request-line and header refusals itself (414, 431).
- So the Global Constraint "every non-2xx response body is RFC 7807" (plan:52) does not hold for them, and `engine.api.problems` misses them.
- The plan's hedge in `Unusable_key_in_the_path_is_404` ("400 if Kestrel refuses the path itself", plan:708) cannot use `AssertProblemAsync` for that case.
*Ruling:* "The Global Constraint covers responses produced by the application pipeline. Requests Kestrel refuses before the pipeline keep Kestrel's bare status and are not counted. In `Unusable_key_in_the_path_is_404`, the `p%00` row asserts status 400 and no database error logged; the 256-char row asserts 404 `not-found`."
*If wrong:* none.


**G21 — Tasks 2 and 8: CS0436 (two `Program` types). Not reproduced; a guard rule.**
- The plan's layout builds clean (probe): xunit.v3 4.0.3 generates `XunitAutoGeneratedEntryPoint`, and `Microsoft.NET.Test.Sdk` generates no `Program` in an xunit.v3 project.
- The conflict appears only if the test project itself declares a `Program` (a class, or top-level statements).
*Ruling:* "`Engine.Integration.Tests` declares no type named `Program` and uses no top-level statements. `EngineApiFactory : WebApplicationFactory<Program>` stays as specified. (`EngineHostBuilder` cannot replace `Program` as the type argument: a static class is not a valid type argument, CS0718.)"
*If wrong:* none.


## Controller notes

- **Tasks 1–7 are done.** Every endpoint exists; read the current files (names may differ slightly from the plan). After G7/Q4, a non-admin completion reads the task first: with a random id the engine answers `task-not-found` (404), which the matrix counts as "allowed".
- **The 403 path over HTTP:** Task 3 could test the forbid path only on its handler (no route returned 403 then). The matrix is where it is proven over HTTP: every ✗ cell asserts 403 with `code` `forbidden` through the API's `ProblemWriter` (Q8).
- **One table:** `Matrix` is generated from one data table (endpoint × caller → expected), not hand-written facts; `Matrix_covers_every_endpoint` checks it against the real `EndpointDataSource` (excluding health and the OpenAPI document, which the table lists as anonymous).
- **Reuse, no copies:** the shared transient-`DbException` test double from Task 3's fix round, `TestTokens`/`TestCaller`/`ApiCalls`, `UnusableClaims.Rows`. Task 3 already has `An_unexpected_failure_in_the_pipeline_is_a_bare_500_logged_once` (500 through authorization); `InternalErrorTests` proves the 500/503 shapes through a real endpoint (`POST …/start` with a throwing `IProcessEngine` stub). Do not duplicate assertion helpers; extend the existing ones if needed.
- **Defects found here:** fix them in the owning file in the same commit, as the plan says, and list each in the report (file, what was wrong, which test found it).
- **Run time:** each theory row of an `ApiTest` gets its own database and its own Kestrel factory, so the matrix adds many databases; the run's cleanup after the last test grows with them (~0.7 s per database on this machine). Let every run finish.
- **Test commands:** as G8. Step 2's filter: `-namespace "Engine.Integration.Tests.Api"`.
- **After Tasks 4–7 (`ee3a7f6`, `bd6a304`, `e5fc49c`, `e2e27bf`):**
  - Left to this task by Task 4's review: the 401 row for the definition endpoints (the matrix's anonymous column covers it) and "the tenant comes from the token" at API level (`Tenants_are_isolated`: a t2 caller sees none of t1's deployments, definitions, instances, tasks or incidents).
  - Query names are constants: `PageQuery.PageName`/`PageSizeName`, `TaskFilter.AssigneeName`/`CandidateGroupName`; use them for `?assignee=`. Derive limits from `EdgeLimits` / `new ApiOptions()`, never literals.
  - Test helpers to reuse: `ApiCalls.JsonAsync` (the one JSON-body reader), `Infrastructure/TaskRows.cs`, `TestTokens`/`TestCaller`, `UnusableClaims.Rows`. No local copies.
  - Write each test before any defect fix and run it red first; the report shows the RED evidence (for a pure test task, show that the matrix fails when one cell's expectation is flipped).
  - Do not create files outside the worktree (no debug dumps).
