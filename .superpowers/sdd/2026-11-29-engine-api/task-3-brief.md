### Task 3: Authentication, authorization and the problem pipeline

**Files:**
- Create: `src/Engine.Api/Auth/{AuthOptions,Tenants,EngineRoles,EnginePolicies,Caller,CallerResolver,CallerRejectedException,JwtSetup,ProblemAuthorizationResultHandler}.cs`
- Create: `src/Engine.Api/Problems/{ApiErrors,ProblemCatalog,ApiProblem,ProblemShaping,EngineExceptionHandler}.cs`
- Create: `src/Engine.Api/Http/{EdgeLimits,StorableAttribute,BodyLimit,JsonSetup}.cs`, `src/Engine.Api/Telemetry/ApiMetrics.cs`, `src/Engine.Api/Log.cs`
- Create: `src/Engine.Api/Endpoints/{EndpointConventions,MeEndpoints}.cs`, `src/Engine.Api/Contracts/Identity.cs`
- Modify: `src/Engine.Api/EngineApiExtensions.cs`, `src/Engine.Host/HostConfiguration.cs` (`Auth` row), `src/Engine.Host/EngineHostBuilder.cs` (meter constant), `Directory.Packages.props`
- Create (test): `tests/Engine.Integration.Tests/Api/Infrastructure/{TestTokens,TestCaller,ApiCalls}.cs`; Modify: `EngineApiFactory.cs`
- Test: `tests/Engine.Integration.Tests/Api/{ProblemCatalogTests,ProblemShapingTests,CallerResolverTests,StorableTests,JsonSetupTests,AuthTests}.cs`

**Interfaces:**
- Consumes: Task 1 (`EngineErrorCode`, `StorableText`, `OptionChecks`), `ExecutionErrorCode`, `ProcessExecutor.MaxVariableDepth`, Task 2's skeleton.
- Produces:
  ```csharp
  namespace Engine.Api.Auth;
  public sealed class AuthOptions {
      public const string Section = "Auth";
      public string Authority { get; set; } = "";          // the OpenID Connect issuer; metadata from {Authority}/.well-known/…
      public string Audience { get; set; } = "";
      public bool RequireHttpsMetadata { get; set; } = true;
      public string TenantClaim { get; set; } = "tenant";
      public string UserClaim { get; set; } = "sub";
      public string GroupsClaim { get; set; } = "groups";
      public string RoleClaim { get; set; } = "roles";
      public bool RequireTenantClaim { get; set; }         // false: a token without the claim is the default tenant
      internal AuthOptions Validated();                    // Authority absolute URI (https unless RequireHttpsMetadata is off); Audience and the claim names non-blank
  }
  public static class Tenants { public const string Default = "default"; }
  public static class EngineRoles { public const string Admin = "engine-admin", Deployer = "engine-deployer", Service = "engine-service"; }
  public static class EnginePolicies {
      public const string Admin = "engine.admin";                    // Admin
      public const string Deploy = "engine.deploy";                  // Admin, Deployer
      public const string ReadDefinitions = "engine.definitions";    // Admin, Deployer, Service
      public const string Instances = "engine.instances";            // Admin, Service: start and read
      public const string Tasks = "engine.tasks";                    // any authenticated caller (a user id is guaranteed by Caller)
      internal static AuthorizationBuilder AddEnginePolicies(this AuthorizationBuilder builder);   // + fallback: authenticated
  }
  public sealed record Caller(string TenantId, string UserId, IReadOnlySet<string> Groups, IReadOnlySet<string> Roles) {
      public bool IsAdmin => Roles.Contains(EngineRoles.Admin);
      /// <summary>Minimal API binding: resolves the caller of the request.</summary>
      /// <exception cref="CallerRejectedException">The token's identity cannot be used (→ 403 invalid-identity).</exception>
      public static ValueTask<Caller?> BindAsync(HttpContext context);
  }
  internal sealed class CallerRejectedException(string reason) : Exception(reason);
  internal static class CallerResolver { public static Caller Resolve(ClaimsPrincipal principal, AuthOptions options); }   // throws CallerRejectedException

  namespace Engine.Api.Problems;
  public static class ApiErrors {   // the stable codes; `All` lists every one
      public const string InvalidRequest = "invalid-request", InvalidInput = "invalid-input", InvalidVariables = "invalid-variables",
          Unauthenticated = "unauthenticated", Forbidden = "forbidden", InvalidIdentity = "invalid-identity",
          NotFound = "not-found", DefinitionNotFound = "definition-not-found", InstanceNotFound = "instance-not-found",
          TaskNotFound = "task-not-found", IncidentNotFound = "incident-not-found", MethodNotAllowed = "method-not-allowed",
          InstanceNotActive = "instance-not-active", InstanceAlreadyStarted = "instance-already-started", TaskClaimed = "task-claimed",
          TooManyConflicts = "too-many-conflicts", RequestTooLarge = "request-too-large", UnsupportedMediaType = "unsupported-media-type",
          InvalidDefinition = "invalid-definition", UnknownStartEvent = "unknown-start-event", StateTooLarge = "state-too-large",
          IdempotencyKeyReused = "idempotency-key-reused", DatabaseUnavailable = "database-unavailable", InternalError = "internal-error";
      public static IReadOnlyList<string> All { get; }
  }
  internal sealed record ApiError(int Status, string Code, string Title, int? RetryAfterSeconds = null);
  internal static class ProblemCatalog {
      public static ApiError For(string code);                 // every ApiErrors code; ArgumentException otherwise
      public static ApiError For(EngineErrorCode code);
      public static ApiError For(ExecutionErrorCode code);
      public static string CodeForStatus(int status);           // a bare status (routing, status pages, auth) → its code
      public static ApiError ForException(Exception exception); // anything unknown → internal-error
  }
  internal sealed class ApiProblem(string code, string? detail = null, IReadOnlyDictionary<string, object?>? extensions = null) : IResult {
      public static ApiProblem Invalid(string detail);          // invalid-request
      public Task ExecuteAsync(HttpContext context);             // writes through IProblemDetailsService; also used by auth events
  }
  internal static class ProblemShaping { public static void Customize(ProblemDetailsContext context); }
  internal sealed class EngineExceptionHandler(IProblemDetailsService problems, ILogger<EngineExceptionHandler> logger) : IExceptionHandler;

  namespace Engine.Api.Telemetry;
  public sealed class ApiMetrics {   // singleton, Meter from IMeterFactory
      public const string MeterName = "Engine.Api";
      public Meter Meter { get; }
      internal void ProblemWritten(int status, string code);   // counter engine.api.problems, tags status, code
  }

  namespace Engine.Api.Http;
  public static class EdgeLimits { public const int MaxTenantLength = 64, MaxNameLength = 256, MaxBusinessKeyLength = 256, MaxReasonLength = 1000; }
  /// <summary>Validation: a string PostgreSQL can store (StorableText.IsStorable); null passes.</summary>
  [AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
  public sealed class StorableAttribute : ValidationAttribute;
  internal sealed record BodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;   // endpoint metadata; routing applies it to the server's body-size feature
  internal static class JsonSetup { public static void Configure(JsonOptions options); }

  namespace Engine.Api.Endpoints;
  internal static class EndpointConventions {
      /// <summary>WithName(name), WithTags(tag), RequireAuthorization(policy), Produces problems 400/401/403/404.</summary>
      public static RouteHandlerBuilder EngineQuery(this RouteHandlerBuilder builder, string name, string tag, string policy);
  }
  internal static class MeEndpoints { public static void Map(RouteGroupBuilder api); }   // GET /me → CallerResponse
  // Contracts/Identity.cs: public sealed record CallerResponse(string TenantId, string UserId, IReadOnlyList<string> Groups, IReadOnlyList<string> Roles);
  ```
- Produces (test):
  ```csharp
  public static class TestTokens {
      public const string Issuer = "https://issuer.test", Audience = "engine-api";
      public static SymmetricSecurityKey Key { get; }                       // 32 random bytes, per test run
      public static string Issue(TestCaller caller, DateTimeOffset? expires = null, SecurityKey? signWith = null, string? audience = null);
  }
  public sealed record TestCaller(string? Subject, string? Tenant = RuntimeHarness.Tenant,
                                  IReadOnlyList<string>? Roles = null, IReadOnlyList<string>? Groups = null) {
      public static TestCaller Admin { get; }    // "admin-1", [engine-admin]
      public static TestCaller Deployer { get; } // "deployer-1", [engine-deployer]
      public static TestCaller Service { get; }  // "svc-billing", [engine-service]
      public static TestCaller Alice { get; }    // "alice", groups [hr]
      public static TestCaller Bob { get; }      // "bob", groups [hr]
      public static TestCaller Carol { get; }    // "carol", groups [finance]
  }
  public static class ApiCalls {
      public static HttpClient ClientAs(this EngineApiFactory api, TestCaller? caller);   // null: no Authorization header
      public static Task<ProblemBody> AssertProblemAsync(this HttpResponseMessage response, int status, string code);
  }
  public sealed record ProblemBody(int Status, string Code, string? Detail, JsonElement Raw);
  // EngineApiFactory adds settings Auth:Authority = TestTokens.Issuer, Auth:Audience = TestTokens.Audience, and in
  // ConfigureTestServices: services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.Configuration =
  //   new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer } with SigningKeys { TestTokens.Key }).
  // Configure (not PostConfigure): it must run before JwtBearer's own post-configure, which then uses the static
  // configuration instead of fetching metadata.
  ```

**Rules:**
- **JWT (K59):** `AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer()`, configured from `AuthOptions` (`JwtSetup`): `Authority`, `Audience`, `RequireHttpsMetadata`, `MapInboundClaims = false`, `TokenValidationParameters.NameClaimType = UserClaim`, `RoleClaimType = RoleClaim`. `Events.OnChallenge`: `HandleResponse()`, `WWW-Authenticate: Bearer`, problem `unauthenticated` (detail "The token is missing, expired or not valid." — never the validator's message). `ProblemAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler` writes `forbidden` for a forbidden result and delegates everything else to `AuthorizationMiddlewareResultHandler`.
- **Caller (K60):** tenant = the `TenantClaim` value; absent → `Tenants.Default`, or rejected when `RequireTenantClaim`; must match `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`. User = `UserClaim`, required, non-blank, ≤ `MaxNameLength`, `IsStorable`. Groups = every `GroupsClaim` value, each ≤ `MaxNameLength` and `IsStorable`. Roles = every `RoleClaim` value. A rejection message names the claim, never echoes its value. Every endpoint takes `Caller` as its **first** parameter.
- **Policies (K61, K62):** fallback policy = authenticated user; only health and the OpenAPI document are anonymous.
- **The mapping table (K64, K65)** — `ProblemCatalog`, pinned by `Problem_codes_are_stable`:

  | Source | Status | `code` |
  |---|---|---|
  | `DefinitionNotFound` / `InstanceNotFound` | 404 | `definition-not-found` / `instance-not-found` |
  | `TaskNotFound` / `IncidentNotFound` | 404 | `task-not-found` / `incident-not-found` |
  | `InvalidInput` | 400 | `invalid-input` |
  | `InvalidVariables` | 400 | `invalid-variables` |
  | `IdempotencyKeyReused` | 422 | `idempotency-key-reused` |
  | `StateTooLarge` | 422 | `state-too-large` |
  | `UnknownStartEvent` | 422 | `unknown-start-event` |
  | parse errors of a deployment | 422 | `invalid-definition` (+ `errors`) |
  | `InstanceNotActive` / `InstanceAlreadyStarted` | 409 | `instance-not-active` / `instance-already-started` |
  | `TooManyConflicts` | 409, `Retry-After: 1` | `too-many-conflicts` |
  | task claimed by someone else | 409 | `task-claimed` |
  | `CallerRejectedException` | 403 | `invalid-identity` |
  | `BadHttpRequestException` | its `StatusCode` | `CodeForStatus` (400 `invalid-request`, 413 `request-too-large`, 415 `unsupported-media-type`) |
  | `DbException { IsTransient: true }` (pool exhausted, connection lost) | 503, `Retry-After: 5` | `database-unavailable` |
  | anything else (including `JsonException` from a newer state schema) | 500 | `internal-error` |
  | bare status: 401 / 403 / 404 / 405 | — | `unauthenticated` / `forbidden` / `not-found` / `method-not-allowed` |

  `ApiErrors` codes are API contract: renaming one is a breaking change.
- **`ProblemShaping.Customize` (K66)** — registered with `AddProblemDetails(o => o.CustomizeProblemDetails = ProblemShaping.Customize)`, so it runs for **every** problem: `code` = the extension if set, else `CodeForStatus(status)`; `type = "urn:bpmn-engine:error:" + code`; `title` from the catalog; `traceId` = `Activity.Current?.Id ?? TraceIdentifier`; `Retry-After` header from the catalog entry; for status ≥ 500 `detail = null` and no other extension but `code`/`traceId`; then `ApiMetrics.ProblemWritten(status, code)`. This is the M8 second half: the API counts its own refusals, and only here.
- **`EngineExceptionHandler`:** `OperationCanceledException` while `RequestAborted` is cancelled → handled, nothing written, nothing logged above debug. Otherwise `ForException`; status ≥ 500 → `Log.UnexpectedFailure` (error, with the exception); 4xx → no log; writes `ApiProblem` with `detail = exception.Message` for 4xx (engine messages carry only the caller's own values). `RouteHandlerOptions.ThrowOnBadRequest = true`, so binding failures reach this handler. Since ASP.NET Core 10 the exception-handler middleware no longer logs or emits diagnostics for an exception an `IExceptionHandler` handled, so `UnexpectedFailure` is the one log line of a 500 (no `SuppressDiagnosticsCallback` needed).
- **Pipeline (`UseEngineApi`):** `UseExceptionHandler()`, `UseStatusCodePages()`, `UseRouting()`, `UseAuthentication()`, `UseAuthorization()`. No middleware of the API's own.
- **Body limits (K67):** Kestrel's global `Limits.MaxRequestBodySize = ApiOptions.MaxRequestBodyBytes` (`AddOptions<KestrelServerOptions>().Configure<IOptions<ApiOptions>>`); an endpoint that needs another limit carries `BodyLimit` metadata, which endpoint routing applies to `IHttpMaxRequestBodySizeFeature` before the body is read (ASP.NET Core 8+). An oversized body surfaces as `BadHttpRequestException` 413 → `request-too-large`. Tasks 4 and 5 pin both limits over Kestrel; if those tests show routing does not apply the metadata, add a five-line middleware that sets the feature from it and report it.
- **Validation (K83):** `AddValidation()`; failures are 400 `HttpValidationProblemDetails` written through `IProblemDetailsService`, so `ProblemShaping` gives them `code` `invalid-request` and keeps their `errors`. Every contract record and handler parameter in Tasks 4–7 declares its rules as attributes; no endpoint checks a length or range by hand.
- **JSON (K68):** `JsonSetup.Configure` via `ConfigureHttpJsonOptions`: web defaults (camelCase), `JsonStringEnumConverter`, `UnmappedMemberHandling = Disallow`, `AllowDuplicateProperties = false` (new in .NET 10; a duplicate member anywhere in a body, variables included, is a 400 at the edge), `MaxDepth = ProcessExecutor.MaxVariableDepth + 2`.

- [ ] **Step 1: Failing tests**

```csharp
// ProblemCatalogTests (no database)
[Fact] public void Every_engine_error_code_has_a_problem() { /* foreach Enum.GetValues<EngineErrorCode>(): For(code).Code ∈ ApiErrors.All, Status in 400..599 */ }
[Fact] public void Every_execution_error_code_has_a_problem() { /* same for ExecutionErrorCode */ }
[Theory] /* one InlineData per row of the mapping table, e.g. */ [InlineData("TooManyConflicts", 409, "too-many-conflicts", 1)]
public void Problem_codes_are_stable(string source, int status, string code, int? retryAfter) { }
[Fact] public void Transient_database_failure_is_503_and_others_are_500() { /* a DbException subclass with IsTransient true/false */ }
[Fact] public void Every_code_has_a_catalog_entry() { /* foreach ApiErrors.All: For(code) does not throw, Code == code */ }

// ProblemShapingTests (DefaultHttpContext; services: AddProblemDetails with the customizer, ApiMetrics, logging)
[Fact] public async Task Server_errors_carry_no_detail_and_a_trace_id() {
    /* handler.TryHandleAsync(ctx, new InvalidOperationException("Host=db;Password=secret")) → 500;
       body: code internal-error, type urn:bpmn-engine:error:internal-error, traceId present, no "secret", no "detail" */
}
[Fact] public async Task Retryable_problems_carry_retry_after() { /* EngineException TooManyConflicts → 409, Retry-After "1" */ }
[Fact] public async Task Engine_refusal_detail_is_the_engine_message() { /* EngineException InstanceNotFound "…id x" → 404, detail equals message */ }
[Fact] public async Task Aborted_request_writes_nothing() { /* RequestAborted cancelled + OperationCanceledException → handled, no body, no log */ }

// CallerResolverTests (ClaimsPrincipal built in the test)
[Fact] public void Caller_comes_from_the_token_claims() { }
[Fact] public void Missing_tenant_claim_is_the_default_tenant() { /* TenantId == Tenants.Default */ }
[Fact] public void Missing_tenant_claim_is_refused_when_required() { }
[Theory] [InlineData("tenant", "a/b")] [InlineData("tenant", "t\u0000")] [InlineData("tenant", /* 65 × 'a' */ "")]
[InlineData("sub", null)] [InlineData("sub", /* 257 chars */ "")] [InlineData("groups", "hr\u0000")]
public void Unusable_identity_claims_are_refused(string claim, string? value) { /* CallerRejectedException; message names the claim */ }

// StorableTests
[Theory] [InlineData("hr", true)] [InlineData(null, true)] [InlineData("hr\u0000", false)] [InlineData("\ud800", false)]
public void Storable_attribute_follows_the_runtime_rule(string? value, bool valid) { /* new StorableAttribute().IsValid(value) == valid */ }

// JsonSetupTests
[Fact] public void Unknown_members_are_refused() { /* deserialize {"known":1,"instanceId":"x"} into record(int Known) → JsonException */ }
[Fact] public void Nesting_beyond_the_limit_is_refused() { /* 35 nested objects → JsonException; 34 → fine */ }
[Fact] public void Duplicate_members_are_refused_also_inside_a_JsonElement() { /* {"v":{"a":1,"a":2}} into record(JsonElement V) → JsonException */ }

// AuthTests : ApiTest
[Fact] public async Task Anonymous_request_is_401_with_a_challenge() { /* GET /me, no token → 401 unauthenticated, WWW-Authenticate Bearer */ }
[Theory] [InlineData("expired")] [InlineData("other-key")] [InlineData("other-audience")]
public async Task Unusable_token_is_401(string kind) { }
[Fact] public async Task Me_returns_the_resolved_caller() { /* Alice → { tenantId t1, userId alice, groups [hr], roles [] } */ }
[Fact] public async Task Token_without_tenant_is_the_default_tenant() { /* Tenant: null → tenantId "default" */ }
[Theory] /* same six rows as the resolver test, as tokens */
public async Task Unusable_identity_claims_are_403(string claim, string? value) { /* 403 invalid-identity, never 500 */ }   // Review Focus 3
[Fact] public async Task Problems_are_counted_by_code() {
    /* MetricRecorder(Api.Services.GetRequiredService<ApiMetrics>().Meter); anonymous GET /me →
       Sum("engine.api.problems", ("code", "unauthenticated"), ("status", 401)) == 1 */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Engine.Integration.Tests.Api"` → FAIL (types missing).
- [ ] **Step 3:** Implement the **Rules**. `AddEngineApi` now also: `AddValidatedOptions<AuthOptions>`, authentication, `AddAuthorizationBuilder().AddEnginePolicies()`, the result handler, `AddProblemDetails`, `AddExceptionHandler<EngineExceptionHandler>`, `ConfigureHttpJsonOptions(JsonSetup.Configure)`, `AddValidation()`, the Kestrel body limit, `Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true)`, `ApiMetrics`. `MapEngineApi` maps `MeEndpoints`. Add the `Auth` row to `HostConfiguration`, the `Auth:Audience` row to `Every_options_class_is_validated_on_start`, and replace the `"Engine.Api"` literal in the host with `ApiMetrics.MeterName`.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 warnings, all PASS.
- [ ] **Step 5:** Commit: `feat(api): jwt authentication, tenant and caller, policies, problem pipeline and edge limits`

**Review focus:** one mapping table, one writer, one counter, nothing else writes a problem; a 500 body has no exception text in any path (handler, status pages); identity text that reaches SQL later is checked here; the problem shape of a validation failure is the same as every other 400; the default tenant is used only when the claim is absent, never when it is invalid; `JwtBearerOptions` gets no test-only branch in production code.

---

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q7). The ones that change this task's text, in full (G14: only its tenant-pattern part is this task's):

**G5 — Tasks 3 and 5: validation `errors` keys are C# member names, not JSON names.**
- Evidence: `Cancel_needs_a_reason_within_the_cap` expects "errors.reason" (plan:851).
- Probe: `{"errors":{"Reason":["The Reason field is required."]}}` and `{"errors":{"BusinessKey":[…]}}`, with camelCase web JSON options configured. A query parameter keeps its own name (`version`).
- The body fields the client sends are camelCase, so the keys do not match what the client wrote.
*Ruling:* "`ProblemShaping.Customize` rewrites the keys of `HttpValidationProblemDetails.Errors` with `JsonNamingPolicy.CamelCase`. This is the one place, so the keys name the JSON members the client sent (`reason`, `businessKey`, `pageSize`). Tests assert the camelCase key."
*If wrong:* a second key spelling can appear only for a member whose JSON name differs from its camelCased C# name, and the contracts have none.


**G9 — Tasks 3, 4 and 8: Kestrel's own refusals are not problem+json and are not counted.**
- Probe: `GET /tasks%00x` → 400 with an empty body, answered by Kestrel before the app. Kestrel likewise answers other request-line and header refusals itself (414, 431).
- So the Global Constraint "every non-2xx response body is RFC 7807" (plan:52) does not hold for them, and `engine.api.problems` misses them.
- The plan's hedge in `Unusable_key_in_the_path_is_404` ("400 if Kestrel refuses the path itself", plan:708) cannot use `AssertProblemAsync` for that case.
*Ruling:* "The Global Constraint covers responses produced by the application pipeline. Requests Kestrel refuses before the pipeline keep Kestrel's bare status and are not counted. In `Unusable_key_in_the_path_is_404`, the `p%00` row asserts status 400 and no database error logged; the 256-char row asserts 404 `not-found`."
*If wrong:* none.


**G10 — Task 3: `Unusable_token_is_401("expired")` depends on `ClockSkew`.**
JwtBearer accepts a token up to 5 minutes past `exp` by default. A test token "expired" a few seconds ago is accepted, and the test fails.
*Ruling:* "The expired token has `expires = UtcNow − 10 min` (with `NotBefore`/`IssuedAt` before it). Production keeps the default skew."
*If wrong:* none.


**G12 — Task 3: Files list.**
- Task 3 adds the JwtBearer `PackageReference` but does not list `src/Engine.Api/Engine.Api.csproj` (plan:427).
- In a file that also imports `Microsoft.AspNetCore.Server.Kestrel.Core` (the Kestrel body-limit configuration), `BadHttpRequestException` is ambiguous (CS0104; probe).
*Ruling:* "Task 3 modifies `Engine.Api.csproj`. Code refers to `Microsoft.AspNetCore.Http.BadHttpRequestException` (the base type of Kestrel's), fully qualified or by alias, wherever Kestrel's namespace is imported."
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


**G20 — Task 3 (K65): every transient `DbException` is "database-unavailable".**
`NpgsqlException.IsTransient` is also true for serialization failures and deadlocks (40001, 40P01), which are contention, not an unavailable database.
*Ruling:* "Accepted as is: all transient database failures are 503 with `Retry-After: 5`, and the title says 'The database is busy or unavailable.'"
*If wrong:* a client sees 503 for a rare deadlock; retrying is right either way.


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

- **Tasks 1 and 2 are done.** Task 1: `EngineErrorCode.IdempotencyKeyReused` exists (map it as the table says, 422); `StorableText.IsStorable` and `OptionChecks` are public; the runtime refuses unstorable tenants itself (defense in depth; the API's tenant pattern is the first line). Task 2: `Engine.Api` skeleton (`EngineApiExtensions`, `ApiOptions`), `Engine.Host` (`HostConfiguration` binding table, `EngineHostBuilder`, `HealthEndpoints`), `EngineApiFactory`/`ApiTest` under `tests/…/Api/Infrastructure/`. Read the current files before you change them; Task 2 had a fix round, so `HostTests` may hold more than the plan shows.
- **Health stays anonymous.** The fallback policy (authenticated) must not reach `/health/live`, `/health/ready`, `/health`; Task 2's health tests must stay green.
- **The host's meter literal:** replace the `"Engine.Api"` literal in `EngineHostBuilder` with `ApiMetrics.MeterName` (Step 3).
- **Lone surrogates in test data:** xunit turns a lone surrogate in `[InlineData]` text into U+FFFD (found in Task 1). `StorableTests`' `"\ud800"` row and any other lone-surrogate row must build the string from a char code inside the test (see `Unstorable_tenant_is_InvalidInput` in `tests/Engine.Integration.Tests/Runtime/CommandProcessorTests.cs`). U+0000 survives `[InlineData]`.
- **Test commands:** as G8. The test executable ORs filters of one kind and ANDs different kinds, so Step 2's filter is `-namespace "Engine.Integration.Tests.Api"` alone; for single classes use several `-class "*.Name"`.
- **Packages:** `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15 (and `Microsoft.AspNetCore.OpenApi` only when Task 7 needs it) restore through the repo's `nuget.config`.
