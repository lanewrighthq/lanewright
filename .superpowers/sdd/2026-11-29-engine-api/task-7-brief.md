### Task 7: Incident endpoints and the OpenAPI document

**Files:**
- Create: `src/Engine.Persistence/Incidents/IncidentStore.cs`
- Create: `src/Engine.Api/Endpoints/IncidentEndpoints.cs`, `src/Engine.Api/Contracts/Incidents.cs`, `src/Engine.Api/OpenApi/OpenApiSetup.cs`
- Modify: `src/Engine.Api/EngineApiExtensions.cs`, `src/Engine.Api/Engine.Api.csproj` (`Microsoft.AspNetCore.OpenApi`), `Directory.Packages.props`
- Test: `tests/Engine.Integration.Tests/Persistence/IncidentStoreTests.cs`, `tests/Engine.Integration.Tests/Api/{IncidentTests,OpenApiTests}.cs`

**Interfaces:**
- Consumes: `IProcessEngine.RetryIncidentAsync`, Tasks 3, 5.
- Produces:
  ```csharp
  namespace Engine.Persistence.Incidents;
  public sealed record IncidentView(Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message, DateTimeOffset CreatedAt);
  public sealed class IncidentStore(NpgsqlDataSource dataSource) {
      public Task<Page<IncidentView>> ListAsync(string tenantId, TimeKey? after, int limit, CancellationToken ct = default);   // incident_created index
  }
  namespace Engine.Api.OpenApi;
  internal static class OpenApiSetup {
      public static IServiceCollection AddEngineOpenApi(this IServiceCollection services);   // AddOpenApi("v1", …transformers)
      public static IEndpointConventionBuilder MapEngineOpenApi(this IEndpointRouteBuilder endpoints);   // /openapi/v1.json, AllowAnonymous
  }
  // Contracts: public sealed record IncidentResponse(Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message, DateTimeOffset CreatedAt);
  ```

**Rules:**
- `GET /incidents` (`[AsParameters] PageQuery`, policy `Admin`, unfiltered, oldest first, K79) and `POST /incidents/{id:guid}/retry` (policy `Admin`, `EngineCommand`).
- **OpenAPI (K80):** built-in generator (`AddOpenApi`/`MapOpenApi`), mapped by `MapEngineApi` outside its route group. ASP.NET Core 10 emits OpenAPI 3.1 by default on the `Microsoft.OpenApi` 2.x object model: the security scheme is an `OpenApiSecurityScheme` in `document.Components.SecuritySchemes` (an `IOpenApiSecurityScheme` dictionary, created if null), and a requirement refers to it with `new OpenApiSecuritySchemeReference("Bearer", document)`. The idempotency description stays a transformer, not an XML-doc comment on each handler (.NET 10 can read those, but the text would then be copied into five places). Document transformer: title "BPMN Engine API", version "v1", security scheme `Bearer` (`http`, `bearer`, `JWT`). Operation transformer: a security requirement on every operation not marked anonymous; on operations with `IdempotentCommand` metadata, the `Idempotency-Key` header parameter gets `IdempotencyKey.Description`; every problem response is documented as `application/problem+json`. Paths keep the spec's names, with no prefix or version segment.

- [ ] **Step 1: Failing tests**

```csharp
// IncidentStoreTests : DatabaseTest
[Fact] public async Task Incidents_page_by_creation() { /* three NoMatch starts → limit 2: 2 + 1, HasMore true then false */ }
[Fact] public async Task Other_tenant_incidents_are_hidden() { }

// IncidentTests : ApiTest (Admin)
[Fact] public async Task Admin_repairs_a_stuck_gateway() {
    /* NoMatch, start {amount: 5} → GET /incidents: 1 item, code NoMatchingCondition; PATCH variables {amount: 2000};
       POST retry → 200; GET /incidents empty; user_task holds one row with element_id "high" */
}
[Fact] public async Task Retrying_twice_is_404() { /* incident-not-found */ }
[Fact] public async Task Keyed_retry_replays() { /* same key twice → 200, 200 + Idempotent-Replayed */ }

// OpenApiTests : ApiTest
[Fact] public async Task Document_is_served_anonymously() { /* GET /openapi/v1.json without token → 200 application/json; "openapi" starts with "3.1" */ }
[Fact] public async Task Document_lists_every_route() {
    /* paths == { /deployments, /process-definitions/{key}, /process-definitions/{key}/xml, /process-definitions/{key}/start,
       /process-instances/{id}, /process-instances/{id}/history, /process-instances/{id}/cancel, /process-instances/{id}/variables,
       /tasks, /tasks/{id}/claim, /tasks/{id}/complete, /incidents, /incidents/{id}/retry, /me } */
}
[Fact] public async Task Every_operation_has_an_id_security_and_problem_responses() { /* operationId; security Bearer; 401 response */ }
[Fact] public async Task Commands_document_the_idempotency_key() {
    /* start, cancel, variables, complete, retry: header parameter Idempotency-Key whose description contains
       "never on the body"; claim and deployments have none */
}
[Fact] public async Task Bearer_scheme_is_declared() { }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~IncidentStore|FullyQualifiedName~Api.Incident|FullyQualifiedName~Api.OpenApi"` → FAIL.
- [ ] **Step 3:** Implement the store, endpoints and `OpenApiSetup`; `AddEngineApi` calls `AddEngineOpenApi`; `MapEngineApi` also calls `MapEngineOpenApi` (outside the route group, so the host needs no change); register `IncidentStore`.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → all PASS.
- [ ] **Step 5:** Commit: `feat(api): incident endpoints and the OpenAPI document`

**Review focus:** the idempotency text in the document is the constant, not a copy; the document needs no per-endpoint attributes beyond `EndpointConventions`; anonymous access is limited to the document itself.

---

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q8). The findings that change this task's text, in full (G14: only its read-model part is this task's):

**G1 — Tasks 5, 6 and 7: the OpenAPI document is a 500 while an `[AsParameters]` record has a validation attribute on a positional parameter.**
- Evidence: the plan declares `PageQuery(string? Page, [Range(1, int.MaxValue)] int? PageSize)` (plan:768) and `TaskListQuery([MaxLength…, Storable] string? Assignee, …, [Range(1, int.MaxValue)] int? PageSize)` (plan:906–909), both bound with `[AsParameters]`.
- Probe: with Microsoft.AspNetCore.OpenApi 10.0.15, `GET /openapi/v1.json` throws `InvalidCastException: Unable to cast 'System.Attribute[]' to 'IEnumerable<ValidationAttribute>'`. The throw is at `CustomAttributeExtensions.GetCustomAttributes[T](ParameterInfo)` ← `JsonNodeSchemaExtensions.ApplyParameterInfo`, and the request ends as a 500.
- The same `[AsParameters]` record without attributes works. So do `[Range]` on a plain query parameter and `[MaxLength]` on a JSON-body record's parameter.
- Every test in Task 7's `OpenApiTests` fails, and the production document is down.
*Ruling:* "In a record bound with `[AsParameters]` (`PageQuery`, `TaskListQuery`), every validation attribute takes the `property:` target, for example `[property: Range(1, int.MaxValue)] int? PageSize` and `[property: MaxLength(EdgeLimits.MaxNameLength), Storable] string? Assignee`. `StorableAttribute` keeps `AttributeTargets.Property | AttributeTargets.Parameter`. JSON-body records (`StartRequest`, `CancelRequest`) and plain handler parameters keep parameter targets. Task 7's `Document_is_served_anonymously` is the guard."
*Verified:* with `[property: …]`, and also with a class with `init` properties, the document is 200. Validation still refuses `pageSize=0`, a too-long assignee and `a%00` with 400, and accepts `pageSize=3`.
*If wrong:* none; the attributes keep their meaning.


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

- **Tasks 1–6 are done.** Reuse Task 5's `PageQuery`, `Paging`, `Pagination`, `TimeKey`, `Page<T>`, `CommandResults`, `EngineCommand`/`IdempotentCommand`, `IdempotencyKey.Description`, and Task 3's `ApiProblem`, `ProblemCatalog`, `EndpointConventions`, `Caller`, `EnginePolicies`. Read the current files: names may differ slightly from the plan.
- **G1's guard runs here:** `Document_is_served_anonymously` must pass with the `[AsParameters]` records Tasks 5–6 built (`PageQuery`, `TaskFilter`, attributes on the `property:` target). If the document is a 500, fix the attribute target where it is wrong; that is in scope.
- **G14 for this task:** `IncidentView` (Persistence) and `IncidentResponse` (API) stay separate; one static mapping method.
- **Q8 in the document:** every problem response is documented as `application/problem+json` (the API's own writer always writes that type). The idempotency description is the `IdempotencyKey.Description` constant (with G16's wording from Task 5), never a copy; "never on the body" is still in it.
- **Verified by the pre-flight probes** (`preflight.md`, .NET 10 behavior table): `Microsoft.AspNetCore.OpenApi` 10.0.15 emits OpenAPI 3.1.1; `OpenApiSecuritySchemeReference("Bearer", document)` works; the `Caller` parameter, the health endpoints and `/openapi` itself do not appear as operations; `WithName` becomes `operationId`.
- **Package:** `Microsoft.AspNetCore.OpenApi` 10.0.15 in `Directory.Packages.props`, restored through the repo's `nuget.config`.
- **Test commands:** as G8. Step 2's filter: `-class "*.IncidentStoreTests" -class "*.IncidentTests" -class "*.OpenApiTests"`.
- **After Tasks 4–6 (`ee3a7f6`, `bd6a304`, `e5fc49c`):** what was actually built, so you reuse it as it is:
  - `Paging.ReadAsync(command, limit, read, ct)` adds the LIMIT parameter itself (`limit + 1`); `Paging.Start` is the "before everything" `TimeKey`, so one SQL text serves every page. `PageTokens` decodes strictly; `Pagination.TryResolve` checks only the upper page-size bound, `PageQuery`'s `[Range]` the lower one.
  - `UserTaskStore` (Task 6) is the closest model for `IncidentStore`: one `Columns` constant and one row reader shared by every statement, tenant filter in each, keyset on `(created_at, id)`. `Pg.GetDateTimeOffsetOrNull` reads a nullable `timestamptz`.
  - `GET /tasks` takes two `[AsParameters]` (`TaskFilter`, `PageQuery`), the first such handler: `Document_is_served_anonymously` is G1's guard for both.
  - Test helpers: `ApiCalls.JsonAsync` (the one JSON-body reader), `Infrastructure/TaskRows.cs`. Derive limits in tests from `EdgeLimits` / `new ApiOptions()`, never literals.
  - An existence check reads no payload column (Task 5's lesson).
  - Write each new test before its code and run it red first; the report shows the RED evidence per test class.
