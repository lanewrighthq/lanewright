# Task 7 report: incident endpoints and the OpenAPI document

Commit: `e689bd25b5e60b38bb2ee148b3bd76bd601db285` (`feat(api): incident endpoints and the OpenAPI document`), on `claude/bpmn-project-review-4debd3`; `src/`, `tests/` and `Directory.Packages.props` only (12 files, +616/-3).

## Changes
- Persistence: `Incidents/IncidentStore.cs` (`IncidentView`, `IncidentStore.ListAsync`). One `ListSql` for every page (`(created_at, id) > ($2, $3)`, `Paging.Start` for the first), tenant filter, served by `incident_created`; `Paging.ReadAsync` adds the LIMIT; `Pg.GetGuidOrNull` for `job_id`.
- Api: `Contracts/Incidents.cs` (`IncidentResponse`), `Endpoints/IncidentEndpoints.cs` (`GET /incidents` with `[AsParameters] PageQuery`, `POST /incidents/{id:guid}/retry`; both policy `Admin`, the second `EngineCommand`; one `ToResponse`), `OpenApi/OpenApiSetup.cs` (`AddEngineOpenApi`, `MapEngineOpenApi`), `EngineApiExtensions` (`IncidentStore` and `AddEngineOpenApi` registered, module mapped, `MapEngineOpenApi` called outside the route group), `Engine.Api.csproj` and `Directory.Packages.props` (`Microsoft.AspNetCore.OpenApi` 10.0.15; the only new package).
- G1 follow-up: `Http/IPageQuery.cs` and `Contracts/Tasks.cs` (see below).
- Tests: `IncidentStoreTests` (2), `IncidentTests` (10 rows), `OpenApiTests` (7). 19 new in all.

## Rulings and notes
- **G1**: `Document_is_served_anonymously` passes with `PageQuery` and `TaskFilter` as Tasks 5-6 built them (`[property: Range]`, `[property: MaxLength, Storable]`): no document 500, so no attribute target had to change. What the document showed was different: query parameters named `Assignee`, `CandidateGroup`, `Page`, `PageSize` (the C# positional names; binding is case-insensitive, so requests worked, but the document misdescribed the API). Fix, the reason for the edits to `Contracts/Tasks.cs` and `IPageQuery.cs`: each member also has `[FromQuery(Name = "assignee")]` etc. as a separate attribute list on the parameter, next to the `[property: ...]` validation attribute. Document now: `/tasks` has `assignee, candidateGroup, page, pageSize` (pageSize: integer, min 1, max 2147483647, with `maxLength` 256 on the two strings); `/incidents` has `page, pageSize`; history has `id, page, pageSize`. The `[FromQuery]` on the parameter did not trigger the G1 cast bug (document 200; TaskTests, InstanceTests re-run green).
- **G14**: `IncidentView` and `IncidentResponse` are separate; `IncidentEndpoints.ToResponse` is the one mapping.
- **Q8**: the generator already documents every `ProducesProblem` response as `application/problem+json` (schema `ProblemDetails`). I first wrote an operation transformer that re-keyed error content to that type, found it changed nothing, and removed it (no dead code). `Every_operation_has_an_id_security_and_problem_responses` asserts that every response with status >= 400 has exactly that one media type and that each operation has 401.
- **Idempotency text**: the operation transformer sets `parameter.Description = IdempotencyKey.Description` on the `Idempotency-Key` header of operations with `IdempotentCommand` metadata (start, cancel, variables, complete, retry); the test compares with the constant and for "never on the body". Claim and deployments have no such header.
- **Security**: document transformer adds the `Bearer` scheme (`http`, `bearer`, `JWT`), title "BPMN Engine API", version "v1"; the operation transformer adds `new OpenApiSecuritySchemeReference("Bearer", context.Document)` to every operation without `IAllowAnonymous` metadata (all 14 have it). Anonymous access is the document route only: `/openapi/v2.json` and `/me` without a token answer 401 (`Only_the_document_is_anonymous`).
- **Route**: `MapOpenApi("/openapi/v1.json").AllowAnonymous()`; paths in the document are the spec's, 14 of them.
- **G8/Q5**: tests ran on local PostgreSQL 18 (`ENGINE_TEST_POSTGRES`), `-maxThreads 3`.

## RED evidence (Step 2)
Stub `IncidentStore` (always empty page), no endpoints, no OpenAPI. `-class "*.IncidentStoreTests" -class "*.IncidentTests" -class "*.OpenApiTests"`: Total 19, Failed 17.
- `IncidentStoreTests`: both failed at behavior level: `Incidents_page_by_creation` (empty page against three incidents), `Other_tenant_incidents_are_hidden` (`Assert.Single() ... The collection was empty`, the own-tenant guard).
- `IncidentTests`: 8 of 10 rows failed: routes unmapped (`Expected 403, got 404`, `Expected 400, got 404`, retry `Expected: OK / Actual: NotFound`, `Expected: Tuple (OK, OK) / Actual: (NotFound, NotFound)`). `Incident_routes_need_a_token_and_a_guid` passed (fallback policy 401, unmapped 404 before any endpoint); `Other_tenants_do_not_see_or_retry_an_incident` failed (the first assertion of the guard). 
- `OpenApiTests`: 6 of 7 failed: `Expected: OK / Actual: Unauthorized` (no document route). `Only_the_document_is_anonymous` passed (fallback policy answers 401 on everything unmapped; it is a guard that only matters once the route exists).
- Not recorded: the parameter-name finding showed red as `List_operations_document_their_filters_and_paging_once`: `Expected "assignee" / Actual "Assignee"`, then green after `[FromQuery(Name)]`.
- Green after the implementation: the same filter, then with `TaskTests` and `InstanceTests`: Total 108, 0 failed.

## Verification
| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 918 passed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` (full, final tree) | `ENGINE_TEST_POSTGRES` local PG 18, `-maxThreads 3` | Total 819 (800 + 19), 0 failed, 0 errors, 358 s tests; exited normally |

## SuppressMessage
None.

## Unsure / not done
- A first full run (started before a debug line in `OpenApiTests` was removed) was interrupted when the session ended; it left 571 `engine_test_496d261f_*` databases, which the controller dropped. The final run above is a fresh one on the committed tree.
- While debugging I wrote the document to `D:\doc-dump.json` from a temporary test line (removed before the commit). The sandbox refused my `rm` of it; the file may still be at the root of D:, please delete it.
- The `[FromQuery(Name = ...)]` names are string literals in two contracts (the wire names of the query parameters); no constants were introduced.

## Fix round

Commit: `e2e27bf170f02881082089931fd10dc1e1d6ce44` (`fix(api): Task 7 review follow-ups`), `src/` and `tests/` only (11 files).

- Minor 1: `PageQuery.PageName`/`PageSizeName` and `TaskFilter.AssigneeName`/`CandidateGroupName` are `const string` members, used by the `[FromQuery(Name = ...)]` attributes. The tests that write those names as query parameters or document parameter names (`TaskTests`, `InstanceTests`, `IncidentTests`, `OpenApiTests`) use the constants (interpolated strings). Left as literals on purpose: the JSON response members `"assignee"` (a response property, not a query name) and BPMN `ext:assignee` attributes.
- Minor 2: new `TaskTests.Overlong_filter_names_the_member_the_client_wrote` (2 rows, `EdgeLimits.MaxNameLength + 1`): 400 `invalid-request` and the `errors` object has the camelCase name. RED not shown: with `Name` removed from the `assignee` attribute the test still passed (the problem's error key is camelCased from the member name by the problem shaping, so the test cannot tell the two apart); it guards the key a client sees, not the `Name` attribute (the document test guards that).
- Minor 3: `OpenApiSetup.DocumentVersion` separate from `DocumentName`.
- Minor 4: no action.

| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 918 passed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3 -class "*.TaskTests" -class "*.InstanceTests" -class "*.OpenApiTests" -class "*.IncidentTests"` | `ENGINE_TEST_POSTGRES` local PG 18, `-maxThreads 3` | Total 108, 0 failed, 0 errors |

No dump files were written; `D:\doc-dump.json` was not touched. No full run (not requested).
