# Task 8 report: API integration and authorization-matrix tests

Commit: `c0174cb91a1fe45bb660ca7487f1e47a802403cf` (`test(api): authorization matrix, end-to-end scenarios and failure shapes`), on `claude/bpmn-project-review-4debd3`.

## Changes
Tests (97 new; integration total 821 -> 918):
- `tests/Engine.Integration.Tests/Api/AuthorizationMatrixTests.cs`: 91 tests. `Policy_decides_every_endpoint` (90 theory rows) and `Matrix_covers_every_endpoint` (1).
- `tests/Engine.Integration.Tests/Api/ApiScenarioTests.cs`: 3 tests. `Leave_request_end_to_end`, `Tenants_are_isolated`, `Each_refusal_is_counted_once`.
- `tests/Engine.Integration.Tests/Api/InternalErrorTests.cs`: 3 tests. `Unexpected_failure_is_a_bare_500`, `Transient_database_failure_is_503_with_retry_after`, `Permanent_database_failure_is_a_bare_500` (one more than the plan).

Production (one defect, see below): `src/Engine.Api/Log.cs`, `src/Engine.Api/Problems/EngineExceptionHandler.cs`.

Matrix table size: 18 rows (14 API endpoints + `/health/live`, `/health/ready`, `/health`, `/openapi/v1.json`) x 5 callers (Admin, Deployer, Service, User = `TestCaller.Alice`, Anonymous) = 90 cells, from the one `Table` (`Row(Method, Path, Callers allowed)`, `[Flags] Callers`). `Matrix` expands it; expected is `allowed` / `forbidden` / `unauthenticated` (Anonymous is 401 on every row that does not list it).

## Rulings and notes
- K61 matrix / one table: `Matrix` is computed from `Table`; no hand-written facts. Ids in paths are placeholders (`{key}`, `{id}`, `{self}`) resolved per run, so theory row names are stable.
- Coverage: `Matrix_covers_every_endpoint` reads `EndpointDataSource` from the host, takes every `RouteEndpoint` x HTTP method (excluding `/health*` and `/openapi*`), normalises route constraints and queries, and asserts both directions (nothing mapped is unlisted, nothing listed is unmapped). It also checks 5 cells per row, no duplicate rows, and that the open rows list Anonymous.
- Every forbidden cell: `AssertProblemAsync(403, "forbidden")` (Q8 writer: also checks problem+json, type, traceId, title). Every anonymous cell: 401 `unauthenticated`. Allowed cells: not 401/403, and < 500 for API rows (open rows only not 401/403, since `/health/ready` may be 503).
- 403 path over HTTP: proven by the 40+ forbidden cells (first time over a route).
- Tasks use `?assignee={self}` (the caller's own subject); `PageQuery`/`TaskFilter` name constants and `new ApiOptions().MaxPageSize` are used; no literals for limits.
- Reuse: `TestCaller`, `ApiCalls` (`ClientAs`, `DeployAsync`, `DeployBytesAsync`, `SendJsonAsync`, `JsonAsync`, `AssertProblemAsync`), `FakeDbException` (the shared transient double), `MetricRecorder`, `Processes`. No local helper copies; `UnusableClaims.Rows` and `TaskRows` were not needed (claims and task rows are covered by Tasks 3/6).
- G9: no Kestrel-refusal case in this task; none asserted.
- G21: no `Program` type or top-level statements added.
- G8/Q5: local server, `-maxThreads 3`. No Docker.
- `Tenants_are_isolated`: t1 deploys `p` (UserTask) and `stuck` (NoMatch, one incident), starts both, alice has a task. t2 service/admin/alice/deployer: start -> 404 `definition-not-found`; GET definition and xml -> 404 `definition-not-found`; GET instance and history -> 404; cancel and PATCH variables -> 404; `?assignee=alice` and `?candidateGroup=hr` -> empty; claim and complete t1's task -> 404 `task-not-found`; `/incidents` empty and retry -> 404 `incident-not-found`. Then t1 is unchanged and t2's deploy of `p` is version 1.
- `Leave_request_end_to_end`: as in the plan; history read after `OutboxDispatcher.DispatchOnceAsync` with `pageSize = ApiOptions.MaxPageSize` and `nextPage` null; asserts one `UserTaskCompleted` with `data.completedBy` = alice and the last entry `InstanceEnded`.
- `InternalErrorTests`: `ConfigureServices` replaces `IProcessEngine` with a stub whose `StartAsync` faults with the exception the test sets; 500 asserts exact member set (`code,status,title,traceId,type`), no detail, no `secret`/`Host=db`, one `UnexpectedFailure` log holding the same exception; 503 asserts `database-unavailable` and `Retry-After: 5`.

## RED evidence
- Defect (below): first run of `InternalErrorTests` after adding the log-message asserts: 2 failed (`Not found: "503 database-unavailable"`, `Not found: "500 internal-error"`); after the fix 3/3 passed. Before that, the first draft of the 503 test (asserting no `UnexpectedFailure` log) failed with the log entry "...the response is a problem with the code internal-error..." for a 503.
- Matrix flip: with `GET /incidents` set to `Admin | Service` and the `/me` row deleted, the class ran: `Policy_decides_every_endpoint(GET, /incidents, Service, allowed) [FAIL]` and `Matrix_covers_every_endpoint [FAIL]` (`Collection: [Tuple ("GET", "/me")]`); 86 total, 2 failed. File restored; class then 91/91 green (137 s).

## Defect found and fixed
- `src/Engine.Api/Log.cs` + `src/Engine.Api/Problems/EngineExceptionHandler.cs`: `UnexpectedFailure` (logged for every status >= 500) always said "the response is a problem with the code internal-error", also for a transient database failure that answers 503 `database-unavailable`; a log reader would be misled. Now the message carries `{Status} {Code}` (new parameters `status`, `code` from the `ApiError`). Found by `Transient_database_failure_is_503_with_retry_after` (and pinned by `Unexpected_failure_is_a_bare_500`). The 503 is still logged once as an error, as the handler's contract says ("a server error ... is logged here, once").

## Verification
| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 918 passed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3 -class AuthorizationMatrixTests` | `ENGINE_TEST_POSTGRES` local PG 18, `-maxThreads 3` | 91 passed |
| `Engine.Integration.Tests.exe ... -class InternalErrorTests -class ApiScenarioTests` | same | 6 passed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` (full, final tree, 2nd run) | same | Total 918 (821 + 97), 0 failed, 0 errors, 469 s; exit 0 |

The first full run on the final tree had 1 failure: `HostTests.Every_options_class_is_validated_on_start(key: "Engine:Outbox:BatchSize", value: "0")` -> `ObjectDisposedException` instead of `OptionsValidationException` (HostTests.cs:146). It is not in a file this task touched; `HostTests` alone passed twice (38/38), and the full run was repeated clean. Looks like a race on a host-start failure under load (flaky, pre-existing); not investigated further.

## SuppressMessage
None.

## Unsure / not done
- The HostTests flake above (unrelated, pre-existing): worth a look by the controller if it recurs.
- Allowed cells for `/health/ready` accept any status but 401/403 (it can be 503 in a test host); only the policy is asserted.
- Git warns that LF becomes CRLF for two of the new files (autocrlf); no content effect.

## Fix round
Commit: `7122778543a10bf38b15fe081d815d5b747f7cbe`.
- Minor 1-3: `InternalErrorTests` assert the title with `ProblemCatalog.For(code).Title` (500, 503, permanent 500) and `Retry-After` from `ProblemCatalog.For("database-unavailable").RetryAfterSeconds` (`RetryDatabaseSeconds` is a private const; the catalog entry is its public source). The recorder has no structured state, so the text match stays, built from the catalog's status and code.
- Minor 4: the tautological row-count assertion is dropped.
- Flaky HostTests: failing-start cases (`Every_options_class_is_validated_on_start`, `Api_options_are_validated_only_for_the_api_role`, `Unknown_roles_stop_the_host_before_it_is_built`) use `EngineHostBuilder.Build(--Key=value args)` on the test thread, disposed with `await using`. Deviation: several options (Jobs, Host shutdown, Api) are validated during `Build` itself, not in `StartAsync`, so the helper asserts the refusal over build plus start (as Program does); a first version asserting only on `StartAsync` failed 4 cases for that reason. The assertion still checks `OptionsValidationException` and the key.
- Verification: build 0 warnings; Core 918; `-class *.HostTests -class *.InternalErrorTests -class *.AuthorizationMatrixTests` 132 passed (local PG, `-maxThreads 3`); `-class *.HostTests` twice more, 38/38 each.
