# Task 3 report: authentication, authorization and the problem pipeline

**Status:** DONE · **Commit:** `66b24e0de2def716bda1f94d30762dd6cba9fef1` `feat(api): jwt authentication, tenant and caller, policies, problem pipeline and edge limits` (on `claude/bpmn-project-review-4debd3`, from `8b248c2`; only `src/`, `tests/`, `Directory.Packages.props`). Message checked with `git log -1 --format=%B`: the requested text, trailer `Co-Authored-By: Claude Opus 5.5` as the brief says.

## What changed

### `Directory.Packages.props`, `src/Engine.Api/Engine.Api.csproj` (G12)
`Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15 (restored from nuget.org through `nuget.config`; no NU1510/NU1608).

### `src/Engine.Api/Auth`
- `AuthOptions` (+ `Validated()`: Authority absolute `https`, or `http` when `RequireHttpsMetadata` is off; Audience and the four claim names non-blank), `Tenants`, `EngineRoles`, `EnginePolicies` (five policies + authenticated fallback), `Caller` (+ `BindAsync`), `CallerResolver`, `CallerRejectedException`.
- `JwtSetup.AddEngineJwt`: `JwtBearerOptions` configured from `IOptions<AuthOptions>` (Authority, Audience, `RequireHttpsMetadata`, `MapInboundClaims = false`, Name/Role claim types); `OnChallenge` = `HandleResponse`, `WWW-Authenticate: Bearer`, problem `unauthenticated` with a fixed detail. No test-only branch.
- `ProblemAuthorizationResultHandler`: `forbidden` for a forbidden result, otherwise the default handler.

### `src/Engine.Api/Problems`
- `ApiErrors` (24 codes + `All`), `ProblemCatalog` (one frozen table of `ApiError`; `For(string)`, `For(EngineErrorCode)`, `For(ExecutionErrorCode)`, `CodeForStatus`, `ForException`), `ApiProblem`, `ProblemShaping.Customize`, `EngineExceptionHandler`.

### `src/Engine.Api` other
- `Http/{EdgeLimits,StorableAttribute,BodyLimit,JsonSetup}`, `Telemetry/ApiMetrics` (counter `engine.api.problems`, tags `status`, `code`), `Log.cs` (`UnexpectedFailure`, id 3001), `Endpoints/{EndpointConventions,MeEndpoints}`, `Contracts/Identity.cs` (`CallerResponse`).
- `EngineApiExtensions`: `AddEngineApi` registers both options, JWT, policies, result handler, metrics, problem details, exception handler, JSON setup, `AddValidation()`, `RouteHandlerOptions.ThrowOnBadRequest = true`, the Kestrel body limit; `UseEngineApi` = `UseExceptionHandler`, `UseStatusCodePages`, `UseRouting`, `UseAuthentication`, `UseAuthorization`; `MapEngineApi` maps `/me`.

### `src/Engine.Host`
`HostConfiguration`: `Auth` row; `EngineHostBuilder`: `ApiMetrics.MeterName` replaces the literal.

### Tests (`tests/Engine.Integration.Tests`)
- Infrastructure: `TestTokens`, `TestCaller`, `ApiCalls` (+ `ProblemBody`; `AssertProblemAsync` checks status, `application/problem+json`, `code`, `type`, `traceId`, `title`), `EngineApiFactory` (Auth settings, static `JwtBearerOptions.Configuration` via `services.Configure`).
- New classes: `ProblemCatalogTests` (43 cases), `ProblemShapingTests` (13), `CallerResolverTests` (27), `StorableTests` (9), `JsonSetupTests` (5), `AuthOptionsTests` (13), `AuthTests` (26), `EdgeSetupTests` (4); 140 cases, plus the two `HostTests` rows = 142. `HostTests`: two rows (`Auth:Audience`, `Auth:Authority`) in `Every_options_class_is_validated_on_start`.

## Rulings and notes
- **G5.** `ProblemShaping` rewrites `HttpValidationProblemDetails.Errors` keys with `JsonNamingPolicy.CamelCase`, per segment (`Items[0].Name` -> `items[0].name`); test `Validation_errors_name_the_json_members_the_client_sent`.
- **G9.** Nothing written for Kestrel's own refusals; the Global Constraint is read as the brief states. (No endpoint here to exercise it; Tasks 4/8 pin it.)
- **G10.** The expired token ends 10 minutes ago, `NotBefore`/`IssuedAt` 10 minutes before that; production keeps the default skew.
- **G12.** `Engine.Api.csproj` modified; the catalog refers to `Microsoft.AspNetCore.Http.BadHttpRequestException` fully qualified (the file does not import Kestrel's namespace, but `EngineApiExtensions` does and does not use it).
- **G14 (tenant).** The tenant rule uses `EdgeLimits.MaxTenantLength`. I wrote it as a char check, not a `Regex`: `$` in the K60 pattern accepts a trailing `\n` (`t1\n`), `\z` is what is meant. Test row `t1\n`.
- **G20.** One `DbException { IsTransient: true }` row: 503, `Retry-After: 5`, title "The database is busy or unavailable."
- **G8/Q5.** Mode `ENGINE_TEST_POSTGRES`, `-maxThreads 3`; `EngineApiFactory` keeps `Engine:MaxPoolSize` 8.
- **Controller notes.** Lone surrogates built from an `int` char code inside the test (`StorableTests`, `CallerResolverTests`); health tests stay green (anonymous via `AllowAnonymous`, plus `AuthTests.Health_stays_anonymous`); the host's `"Engine.Api"` literal is gone. The brief's JsonSetup comment about a five-line body-limit middleware is not needed here (Tasks 4/5 pin the metadata over Kestrel).

## Design points worth a look
- **`ApiProblem` has two constructors:** `(string code, ...)` as the brief, and `(ApiError error, ...)`, which the exception handler uses so a `BadHttpRequestException` keeps its own status (a Kestrel 408 stays 408 with code `invalid-request`; the catalog's status for that code would be 400). It also has `WriteAsync(HttpContext, IProblemDetailsService)`, which `EngineExceptionHandler` calls with its injected service; `ExecuteAsync` resolves the service from the request and delegates. So the brief's `EngineExceptionHandler(IProblemDetailsService, ILogger)` uses both parameters.
- **`TryWriteAsync`, not `WriteAsync`.** In .NET 10 `IProblemDetailsService.WriteAsync` throws when no writer accepts the request. `ApiProblem` uses `TryWriteAsync`: a client whose `Accept` allows no JSON at all (e.g. only `text/xml`) gets the status with no body, and that problem is not counted (the metric runs inside the writer's customization). `*/*`, `application/json`, `application/problem+json` and `text/html, */*;q=0.8` are tested and get the problem.
- **A claim with two different values is refused** (`tenant` and user claim; `has more than one value`) rather than silently taking the first. Groups and roles are sets. Not in the brief; one rejection reason, tested.
- **`/me` uses `EnginePolicies.Tasks`** ("any authenticated caller"), since the matrix needs `GET /me` open to every caller and there is no separate policy constant.
- **Sorted output.** `/me` lists groups and roles in ordinal order (a set has none).
- **5xx shaping** also clears `Instance` and a validation problem's `errors`, so nothing but `code`/`traceId` (plus the fixed `type`, `title`, `status`) is left.
- **`EdgeLimits.MaxBusinessKeyLength` and `MaxReasonLength`** are declared (the brief's interface) but unused until Tasks 5-6. `MaxProcessKeyLength` is Task 4's (G14) and not added here.
- **Docs.** `docs/operations/engine-host.md` (Task 2) has no `Auth` rows; I left it, as the brief restricts the commit to `src/`, `tests/` and the props file.

## RED evidence (Step 2)
1. Compile RED, before any source: `dotnet build tests/Engine.Integration.Tests -warnaserror` -> 15 errors, e.g. `AuthOptionsTests.cs(1,18): CS0234 'Auth' does not exist in the namespace 'Engine.Api'`, `ProblemCatalogTests.cs(139,20): CS0246 'ApiError'`, `StorableTests.cs(42,10): CS0246 'StorableAttribute'`, `ProblemShapingTests.cs(258,13): CS0246 'EngineExceptionHandler'`.
2. Behavioural RED: I then added every type with its real signature and a deliberately empty body (catalog returns internal-error for everything, `Customize` and `JsonSetup.Configure` do nothing, `CallerResolver` returns the default tenant, `StorableAttribute` accepts everything, the handler returns false, `AddEngineApi` unchanged) and ran them:
   - the six DB-free classes (`ProblemCatalogTests`, `ProblemShapingTests`, `CallerResolverTests`, `StorableTests`, `JsonSetupTests`, `AuthOptionsTests`): **Total 110, Failed 90**. Examples: `Transient_database_failure_is_503_and_others_are_500` (expected `(503, "database-unavailable", 5)`, actual `(500, "internal-error", null)`); `Tenants_of_the_pattern_are_usable(tenant: "t")` (expected `"t"`, got the default); `Enums_are_written_and_read_as_names` (serialized as a number).
   - `AuthTests` and `EdgeSetupTests` over the real factory: **Total 29, Failed 25**. Examples: `Unusable_identity_claims_are_403` -> "Expected 403, got 404" (no `/me`, no pipeline); `Problems_are_counted_by_code` -> "No service for type ApiMetrics"; `The_global_body_limit_is_the_api_option` -> expected 2048, actual 30000000; `The_http_json_options_are_the_strict_ones` -> expected `Disallow`, actual `Skip`.
   - `An_unexpected_failure_in_the_pipeline_is_a_bare_500_logged_once` was written after the implementation and ran green at first; it was not run against broken code.
3. Green after implementing: the same eight classes, **Total 139, Failed 0**.

## Verification
| Step | Command | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | 916 passed, 0 failed |
| Integration (full) | `ENGINE_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Username=postgres;Database=postgres;Options='-c synchronous_commit=off'" tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` | Total 593, Errors 0, Failed 0, Skipped 0 (315 s of tests; the process exited) |

Mode: `ENGINE_TEST_POSTGRES` (local PostgreSQL 18), `-maxThreads 3`. Baseline 451, so 142 new cases (140 in the new classes + the two `HostTests` rows). Task 2's host and health tests are green.

## `[SuppressMessage]`
None.

## Not done / unsure
- Validation (`AddValidation()`), `ThrowOnBadRequest`, the 413/415 mapping and the per-endpoint `BodyLimit` have no endpoint with a body yet. They are configured and asserted as options (`EdgeSetupTests`), the mapping is in `ProblemCatalogTests`, and the validation shape is tested through `IProblemDetailsService` directly; end-to-end tests belong to Tasks 4/5 as the brief says.
- `UseStatusCodePages` has no test for a bare 5xx status (no code path produces one in this task).
- `ProblemShaping` throws `ArgumentException` if a problem carries a `code` extension that is not in the catalog (a programming error; every writer in this task passes catalog codes).
- Two long bash heredocs failed to parse again in this environment; those files were written with the file tools.

## Fix round

**Commit:** `c84115d12679820a830e9da5987a6c13c4f056a7` `fix(api): Task 3 review follow-ups` (only `src/`, `tests/`, `docs/operations/`). Message checked with `git log -1 --format=%B`.

1. **Important 1 + Q8, writer.** New `Problems/ProblemWriter.cs`: an `IProblemDetailsWriter` with `CanWrite` always true; it runs `ProblemShaping.Customize` (the one count) and writes `application/problem+json` with the HTTP JSON options. `ProblemWriter.AddEngineProblems` registers it with `TryAddEnumerable` before `AddProblemDetails()`, so it is first in the service's list; it also registers `AddMetrics` and `ApiMetrics` (moved out of `AddEngineApi`). The `CustomizeProblemDetails` callback is gone (the writer calls `Customize`, so no double count). `ApiProblem` calls `WriteAsync`, no silent `TryWriteAsync`. Tests (`AuthTests`): anonymous `/me` with `Accept` `*/*`, `application/json`, `application/problem+json`, `text/html, */*;q=0.8`, `text/xml`, `text/html`, `image/png` -> 401 problem+json, `WWW-Authenticate: Bearer`, counted exactly once; `GET /no-such-path` (404) and `POST /me` (405) with `Accept: text/xml` -> problem+json, counted once. `ProblemShapingTests.Any_accept_header_gets_a_problem_that_is_counted_once` does it on the writer directly.
2. **Q8, safe details.** `ProblemCatalog.DetailFor(exception, error)`: a `BadHttpRequestException` gets a fixed text per status (413 "The request body is too large.", 415 "The content type is not supported.", every other status "The request is not valid."); anything else keeps its message (engine refusals, the claim a token lacks). The handler uses it. No endpoint reads a body yet, so the pin is `EdgeSetupTests.A_refused_request_answers_with_a_fixed_detail` over real Kestrel: a test authorization handler throws `BadHttpRequestException` 400/413/415 with a framework-style message (`Failed to read parameter "StartRequest request" ... {"password":"hunter2"}`); the body has the fixed detail and neither `StartRequest` nor `hunter2`, and nothing is logged as `UnexpectedFailure`. Also `ProblemShapingTests` (handler, 400/408/413/415) and `ProblemCatalogTests` (`DetailFor`). A real binding failure (malformed JSON, bad route value) has to be added by Tasks 4/5 when an endpoint with parameters exists.
3. **Important 2, docs.** `docs/operations/engine-host.md`: `Auth` row (required `Authority`/`Audience`, https rule, `RequireHttpsMetadata` true, claim names, `RequireTenantClaim` false) and a paragraph: validated by the API role only; absent tenant claim is `default` unless `RequireTenantClaim`; an invalid or multi-valued claim is a `403 invalid-identity`, never the default.
4. **Minor 1.** `ApiProblem` refuses (ArgumentException, at construction) extensions named `code`, `traceId`, `type`, `title`, `status`, `detail`, `instance` (case-insensitive), and sets `code` after the extension loop. Test `An_extension_cannot_take_the_place_of_a_member_of_the_problem` (8 names).
5. **Minor 2.** `PolicyTests` (25 cases): the five policies against admin/deployer/service/no-role principals, anonymous passes none, the fallback needs an authenticated caller. That test found a real gap: the role policies passed an unauthenticated principal that carried a role claim, so `EnginePolicies` now adds `RequireAuthenticatedUser()` to the four role policies. Forbid path: no route can show it yet (every policy of `/me` is "authenticated"), so `AuthorizationResultHandlerTests` drives `ProblemAuthorizationResultHandler` directly (forbid -> 403 `forbidden`, counted once, `next` not called; success -> `next` called). The detail is now `ProblemAuthorizationResultHandler.ForbiddenDetail`.
6. **Minor 3.** `Log.UnexpectedFailure` message now says the response is a problem with the code `internal-error` and the trace id, and no detail.
7. **Minor 4.** `Infrastructure/FakeDbException` (one double for both uses), `Infrastructure/UnusableClaims.Rows` (12 rows, used by `AuthTests` and `CallerResolverTests` via `MemberData(MemberType=...)`; the token test now runs all 12), `TestTokens` takes the claim names from `new AuthOptions()`.
8. **Wrapped DbException.** Looked: no runtime or persistence code on the request path wraps a `DbException` (`EngineException` is never built with an inner exception; `catch` blocks are in background loops, health, migration). Decision: `ForException` stays top-level only. Pinned by `ProblemCatalogTests.A_database_failure_inside_another_exception_is_an_internal_error`, whose comment says it changes if a layer ever wraps.

### Verification
| Step | Command | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | 916 passed |
| Integration (full) | `ENGINE_TEST_POSTGRES=... Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` | Total 653, Errors 0, Failed 0 (264 s; process exited) |

Mode `ENGINE_TEST_POSTGRES`, `-maxThreads 3`. 653 = 593 + 60 new cases. `[SuppressMessage]`: none.

## Controller acceptance
Re-review (Sonnet/low): all 8 findings and the extra `RequireAuthenticatedUser()` change ADDRESSED; one cosmetic trailing space (`ProblemShaping.cs:446`). Controller verification: build 0 warnings, Core 916, `Engine.Integration.Tests.Api` 200/200, `…Host` 39/39; implementer's full run 653/653.
