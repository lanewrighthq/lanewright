### Task 4: Deployment and definition endpoints

**Files:**
- Create: `src/Engine.Persistence/Definitions/DefinitionCatalog.cs`
- Create: `src/Engine.Api/Endpoints/{DeploymentEndpoints,DefinitionEndpoints}.cs`, `src/Engine.Api/Http/ProcessKeyRouteConstraint.cs`, `src/Engine.Api/Contracts/{Deployments,Definitions}.cs`
- Modify: `src/Engine.Api/EngineApiExtensions.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/DefinitionCatalogTests.cs`, `tests/Engine.Integration.Tests/Api/{DeploymentTests,DefinitionTests}.cs`; Modify: `Api/Infrastructure/ApiCalls.cs`

**Interfaces:**
- Consumes: `IProcessEngine.DeployAsync`, `DeploymentResult`, `ParseError`, Task 3 (`Caller`, `ApiProblem`, `EndpointConventions`, `BodyLimit`, `EnginePolicies.Deploy/ReadDefinitions`).
- Produces:
  ```csharp
  namespace Engine.Persistence.Definitions;
  public sealed record DefinitionSummary(Guid Id, string Key, int Version, string? Name, DateTimeOffset DeployedAt);
  public sealed class DefinitionCatalog(NpgsqlDataSource dataSource) {
      /// <param name="version">null: the latest.</param>
      public Task<DefinitionSummary?> FindAsync(string tenantId, string key, int? version, CancellationToken ct = default);
      public Task<string?> FindXmlAsync(string tenantId, string key, int? version, CancellationToken ct = default);
  }
  namespace Engine.Api.Http;
  internal sealed class ProcessKeyRouteConstraint : IRouteConstraint { public const string Name = "processKey"; }   // 1–255 chars, IsStorable
  // Contracts
  public sealed record DeploymentResponse(Guid Id, string Key, int Version, bool IsNewVersion, IReadOnlyList<TimerStartResponse> TimerStarts);
  public sealed record TimerStartResponse(string StartEventId, DateTimeOffset DueAt);
  public sealed record DeploymentErrorResponse(string? ElementId, string Code, string Message);   // items of the problem's `errors`
  public sealed record DefinitionResponse(Guid Id, string Key, int Version, string? Name, DateTimeOffset DeployedAt);
  // ApiCalls (test): Task<HttpResponseMessage> DeployAsync(this HttpClient c, string processBody, string processId = "p");
  //                  Task<HttpResponseMessage> DeployBytesAsync(this HttpClient c, byte[] file);
  ```

**Rules:**
- **`POST /deployments` (K70)** — policy `Deploy`, `BodyLimit(ApiOptions.MaxDeploymentBytes)` (read at map time from `IOptions<ApiOptions>`), `FormOptions.MultipartBodyLengthLimit` set to the same. Not form → `unsupported-media-type`. The form is read with `HttpRequest.ReadFormAsync` (no `IFormFile` binding, so no antiforgery requirement; the API takes bearer tokens, not cookies). Exactly one file part named `file`, else `ApiProblem.Invalid`. `InvalidDataException` from the multipart reader → `request-too-large`. The file is decoded with a `StreamReader` over `new UTF8Encoding(false, throwOnInvalidBytes: true)` and `detectEncodingFromByteOrderMarks: true` (UTF-8 and UTF-16 with a BOM decode to the same text); `DecoderFallbackException` → `invalid-request` "The file is not UTF-8 or UTF-16 text.". Then `engine.DeployAsync(caller.TenantId, xml)`: errors → 422 `invalid-definition` with extension `errors` (every `ParseError`, in order); new version → 201, `Location: /process-definitions/{key}?version={v}`; same as latest → 200. No `Idempotency-Key` (K81: the hash already makes a repeat a no-op).
- **`GET /process-definitions/{key:processKey}`** and **`…/xml`** — policy `ReadDefinitions`, optional `[Range(1, int.MaxValue)] int? version` (built-in validation → `invalid-request`). Missing → `definition-not-found`. XML is returned as `Results.Text(xml, "application/xml; charset=utf-8")`.
- **`DefinitionCatalog` SQL:** one `WHERE tenant_id = $1 AND key = $2 AND ($3::int IS NULL OR version = $3) ORDER BY version DESC LIMIT 1`, shared by both methods (only the column list differs).
- The route constraint is registered in `AddEngineApi` (`RouteOptions.SetParameterPolicy<ProcessKeyRouteConstraint>("processKey")`); a key it refuses never matches a route → 404 `not-found` (M9: no unstorable key reaches SQL).

- [ ] **Step 1: Failing tests**

```csharp
// DefinitionCatalogTests : DatabaseTest (deploys through a DefinitionStore)
[Fact] public async Task Latest_or_given_version_is_found() { /* deploy A, B: FindAsync(null) → version 2; FindAsync(1) → version 1, Name "A" */ }
[Fact] public async Task Unknown_key_or_version_is_null() { }
[Fact] public async Task Xml_is_returned_as_deployed() { /* FindXmlAsync == the exact string */ }
[Fact] public async Task Other_tenant_sees_nothing() { }

// DeploymentTests : ApiTest (caller Deployer unless noted)
[Fact] public async Task Deploy_creates_versions_and_a_repeat_is_200() {
    /* StraightThrough → 201, version 1, isNewVersion true, Location /process-definitions/p?version=1;
       same file → 200, version 1, isNewVersion false; other name → 201 version 2 */
}
[Fact] public async Task Invalid_definition_is_422_with_every_error() {
    /* <scriptTask> and a dangling flow → 422 invalid-definition; errors contains (x, UnsupportedElement) and (f9, DanglingFlow) */
}
[Fact] public async Task Timer_start_is_reported() { /* TimerStart(timeCycle R/PT1H) → timerStarts [ { startEventId "ts", dueAt } ] */ }
[Fact] public async Task Xml_with_byte_order_mark_deploys() {          // Review Focus 5
    /* plain UTF-8 first (201); UTF-8 with BOM → 200 isNewVersion false; UTF-16 LE with BOM → 200 isNewVersion false */
}
[Fact] public async Task Xml_that_is_not_utf8_is_400() { /* bytes 0x3C 0xC3 0x28 → 400 invalid-request */ }
[Fact] public async Task Deployment_over_the_limit_is_413() { /* Settings Api:MaxDeploymentBytes 2048; 4 KB file, over Kestrel → 413 request-too-large; no row */ }
[Fact] public async Task Deployment_above_the_json_limit_is_accepted() { /* Settings Api:MaxRequestBodyBytes 2048; a 3 KB valid file → 201 (the endpoint's own limit applies) */ }
[Fact] public async Task Deployment_without_a_file_part_is_400() { }
[Fact] public async Task Deployment_that_is_not_a_form_is_415() { /* application/xml body → 415 unsupported-media-type */ }

// DefinitionTests : ApiTest (caller Service)
[Fact] public async Task Definition_is_read_by_key_and_version() { /* latest, ?version=1; deployedAt set */ }
[Fact] public async Task Xml_is_served_as_deployed() { /* content type application/xml; body equals the deployed text */ }
[Theory] [InlineData("/process-definitions/nope")] [InlineData("/process-definitions/p?version=9")] [InlineData("/process-definitions/p/xml?version=9")]
public async Task Unknown_definition_or_version_is_404(string path) { /* 404 definition-not-found */ }
[Fact] public async Task Version_below_one_is_400() { }
[Theory] [InlineData("p%00")] [InlineData(/* 256 × 'p' */ "")]
public async Task Unusable_key_in_the_path_is_404(string key) { /* 404 not-found (400 if Kestrel refuses the path itself); never 500; no database error logged */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~DefinitionCatalog|FullyQualifiedName~Api.Deployment|FullyQualifiedName~Api.Definition"` → FAIL.
- [ ] **Step 3:** Implement the store, the route constraint, both endpoint modules and the contracts; map them in `MapEngineApi`; register `DefinitionCatalog` with `TryAddSingleton` in `AddEngineApi`.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → all PASS.
- [ ] **Step 5:** Commit: `feat(api): deployment and definition endpoints`

**Review focus:** decoding is strict but BOM-tolerant; the size limit holds before the form is buffered; every parse error reaches the client; no endpoint reads `ApiOptions` per request when it can read it once.

---

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q7). The ones that change this task's text, in full (G14: its process-key-length and read-model parts are this task's; the tenant pattern was Task 3's):

**G4 — Task 4 (K70): the multipart error mapping is wrong both ways.**
- Evidence: "`InvalidDataException` from the multipart reader → `request-too-large`" (plan:669).
- Probe: `multipart/form-data` without a boundary throws `InvalidDataException("Missing content-type boundary.")`, which is malformed, not large. A truncated body throws `IOException("Unexpected end of Stream…")`, which goes to `internal-error` 500 with an error log. An oversized part is refused first by Kestrel's per-endpoint limit (`BadHttpRequestException` 413) whenever `MultipartBodyLengthLimit` ≥ the body limit.
*Ruling:* "`DeploymentEndpoints` reads the form inside `try`. It lets `BadHttpRequestException` (413 from Kestrel) propagate. It turns `InvalidDataException`, and any other `IOException` while `RequestAborted` is not cancelled, into `ApiProblem.Invalid("The body is not a valid multipart form.")` (400). Catch `BadHttpRequestException` first: it derives from `IOException`. `FormOptions.MultipartBodyLengthLimit` is not lowered below the endpoint's body limit, so size is always Kestrel's 413. Add `Deployment_with_a_malformed_form_is_400` (no boundary; truncated body)."
*If wrong:* a multipart limit hit is reported as 400 instead of 413, which cannot happen while Kestrel's limit is the lower one.


**G9 — Tasks 3, 4 and 8: Kestrel's own refusals are not problem+json and are not counted.**
- Probe: `GET /tasks%00x` → 400 with an empty body, answered by Kestrel before the app. Kestrel likewise answers other request-line and header refusals itself (414, 431).
- So the Global Constraint "every non-2xx response body is RFC 7807" (plan:52) does not hold for them, and `engine.api.problems` misses them.
- The plan's hedge in `Unusable_key_in_the_path_is_404` ("400 if Kestrel refuses the path itself", plan:708) cannot use `AssertProblemAsync` for that case.
*Ruling:* "The Global Constraint covers responses produced by the application pipeline. Requests Kestrel refuses before the pipeline keep Kestrel's bare status and are not counted. In `Unusable_key_in_the_path_is_404`, the `p%00` row asserts status 400 and no database error logged; the 256-char row asserts 404 `not-found`."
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

- **Tasks 1–3 are done.** Task 3 built the problem pipeline (`ApiProblem`, `ProblemCatalog`, `ProblemShaping`, `EngineExceptionHandler`), auth (`Caller` as every endpoint's first parameter, `EnginePolicies`), `EdgeLimits`, `BodyLimit`, `JsonSetup`, `EndpointConventions` and the test helpers (`TestTokens`, `TestCaller`, `ApiCalls`). Read the current files and reuse them; do not write a second problem writer, a second limit or a second mapping. `ProcessEngine.DeployAsync` already refuses an unstorable tenant (Task 1 fix round).
- **G14 for this task:** add `EdgeLimits.MaxProcessKeyLength = 255` and use it in `ProcessKeyRouteConstraint` (no literal 255). `DefinitionSummary` (Persistence) and `DefinitionResponse` (API) stay separate types; the API maps one to the other in one static method.
- **G9 for this task:** in `Unusable_key_in_the_path_is_404` the `p%00` row asserts status 400 and no database error logged (Kestrel answers it before the pipeline, with no problem body); the 256-character row asserts 404 `not-found`. That row's value cannot be a constant: put the rows in a `MemberData` (Global Constraints, Tests).
- **DRY with the existing store:** `DefinitionCatalog` is the API's reader; reuse the `Pg` helpers and the parameter style of `DefinitionStore`, and keep its one shared SQL text for both methods, as the Rules say.
- **Test commands:** as G8. Step 2's filter: `-class "*.DefinitionCatalogTests" -class "*.DeploymentTests" -class "*.DefinitionTests"` (several `-class` OR).
- **After Task 3's fix round (`c84115d`), ruling Q8 binds:** every problem goes through the API's own `ProblemWriter` (always problem+json, counted once); a `BadHttpRequestException` gets a fixed `detail` per status from `ProblemCatalog.DetailFor`, never the framework's message. Endpoint-built details such as G4's `ApiProblem.Invalid("The body is not a valid multipart form.")` are fine. `ApiProblem` refuses extension names that collide with the problem's own members. The role policies also require an authenticated user.
