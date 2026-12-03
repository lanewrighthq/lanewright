# BPMN Engine — Plan 3: Engine.Api + Engine.Host Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A JWT-protected, tenant-scoped, role-authorized REST API over the Plan 2 engine (deployments, definitions, instances, tasks, incidents), and one deployable host that runs as `api`, `worker` or both.

**Architecture:** `Engine.Api` is a class library of Minimal API endpoint modules on one route group. Every endpoint takes a `Caller` (tenant, user, groups, roles, resolved once from the token) and calls either `IProcessEngine` (commands) or a read-side store in `Engine.Persistence` (queries, task claim). Every error leaves through one problem pipeline (`ProblemCatalog` → `ApiProblem` → `IProblemDetailsService`), which also counts it. `Engine.Host` is the only executable: it binds and validates every options class, picks the roles, sizes the connection pool, wires health checks and OpenTelemetry, and times the shutdown.

**Tech Stack:** .NET 10 (`net10.0`, P20), C# 14, ASP.NET Core 10 Minimal APIs (with built-in validation), `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15, `Microsoft.AspNetCore.OpenApi` 10.0.15 (OpenAPI 3.1), OpenTelemetry 1.20.1, xUnit v3, `Microsoft.AspNetCore.Mvc.Testing` 10.0.15 (`WebApplicationFactory` on Kestrel), Testcontainers.PostgreSql 4.17.0.

**Spec:** `docs/superpowers/specs/2026-11-28-bpmn-engine-design.md` — binding; §5.1, §5.3, §5.9, §5.10, §5.11–5.12 and §6 above all.

**Also binding:** `docs/superpowers/plans/2026-11-28-roadmap.md` (Plan 3 section), `docs/superpowers/plans/2026-11-29-plan1-kararlar.md` (R1–R52), `docs/superpowers/plans/2026-11-29-plan2-kararlar.md` (P1–P19, and its "Plan 3" hand-over list), and the controller's P20 (retarget to `net10.0`), `src/Engine.Core/CONTRACT.md`. Plan 2's own decisions (K1–K42 in `2026-11-29-engine-runtime.md`) stay valid; this plan's decisions continue the series at **K43**.

**Plan series (this is 3/5):** 1. Engine.Core ✔ · 2. Persistence + Runtime ✔ · **3. Api + Host ← this plan** · 4. Modeler · 5. Load test

### Tasks, roadmap mapping, model and effort

Task 0 (the retarget to `net10.0`, decision P20) is done by the controller before this plan starts (K82). The roadmap's seven tasks are kept in their order, with two changes, each for a reason stated in K43/K44: a first task takes the Plan 2 hand-over items that change `Engine.Runtime` (they narrow the surface every later task builds on, and a reviewer can reject them independently); and the error → HTTP mapping moves from roadmap task 6 into the authentication task, because tasks 4–6 cannot test their endpoints without it and it must be written once, before its first user.

| # | Task | Roadmap # | Implementer | Reviewer |
|---|---|---|---|---|
| 0 | Retarget to `net10.0` (`build: retarget to net10.0`, P20) | — (new) | Controller (done) | Controller's verification only |
| 1 | Plan 2 hand-over: the runtime's client surface | — (new) | Sonnet / medium | Opus / medium |
| 2 | Host: roles, options, pool sizing, health, telemetry, shutdown | 1 | Sonnet / medium | Sonnet / medium |
| 3 | Authentication, authorization and the problem pipeline | 2 (+ mapping from 6) | Sonnet / high | Opus / high |
| 4 | Deployment and definition endpoints | 3 | Sonnet / medium | Sonnet / medium |
| 5 | Instance endpoints, `Idempotency-Key`, paging | 4 | Sonnet / medium | Sonnet / high |
| 6 | Task endpoints: queries, claim, complete | 5 | Sonnet / high | Opus / medium |
| 7 | Incident endpoints and the OpenAPI document | 6 | Sonnet / medium | Sonnet / low |
| 8 | API integration and authorization-matrix tests | 7 | Sonnet / medium | Sonnet / medium |
| — | **End-of-plan whole-branch review** | — | — | **Fable / high** |

## Global Constraints

- **Framework:** `net10.0`, SDK pinned by `global.json` to 10.0.404, runtime 10.0.15 (P20, Task 0). C# 14 and .NET 10 APIs may be used. Where ASP.NET Core 10 has a built-in feature for something this plan needs, the built-in one is used (K83, K84): minimal API validation, `WebApplicationFactory.UseKestrel`, OpenAPI 3.1, `JsonSerializerOptions.AllowDuplicateProperties`.
- **Projects and dependency direction:** `Engine.Api → Engine.Core, Engine.Persistence, Engine.Runtime`; `Engine.Host → Engine.Api, Engine.Runtime`. Only tests reference `Engine.Host`. `Engine.Api` and `Engine.Host` have **no** `Npgsql` or `Dapper` package reference and no `using Npgsql`/`using Dapper`; all SQL lives in `Engine.Persistence` (a `LayeringTests` test enforces both, Task 2).
- **Packages** (checked on nuget.org on 2026-11-29 for their `net10.0` dependency group; 10.0.15 is the current 10.0 patch of the ASP.NET Core packages; OpenTelemetry 1.21.0's `OpenTelemetry.Api` depends on `System.Diagnostics.DiagnosticSource` 11.0.0 under `net10.0`, so 1.20.1 is the newest line that stays on 10.x dependencies):

  | Package | Version | Used by |
  |---|---|---|
  | `Microsoft.AspNetCore.Authentication.JwtBearer` | `10.0.15` | Engine.Api |
  | `Microsoft.AspNetCore.OpenApi` | `10.0.15` (brings `Microsoft.OpenApi` 2.x) | Engine.Api |
  | `OpenTelemetry.Extensions.Hosting` | `1.20.1` | Engine.Host |
  | `OpenTelemetry.Exporter.OpenTelemetryProtocol` | `1.20.1` | Engine.Host |
  | `Microsoft.AspNetCore.Mvc.Testing` | `10.0.15` | Engine.Integration.Tests |

  Nothing else is added: no Swashbuckle (the built-in generator suffices), no `Npgsql.OpenTelemetry` (Npgsql 10 has its own `ActivitySource` named `Npgsql`), no OpenTelemetry ASP.NET Core instrumentation (ASP.NET Core 10 emits its own meters and activities). All versions go in `Directory.Packages.props`. Plan 3 adds no reference to a package that is part of the `Microsoft.AspNetCore.App` shared framework (Microsoft.Extensions.*, HealthChecks): under `net10.0` the SDK prunes those and reports a direct reference as NU1510, an error with `-warnaserror`.
- **Build rules:** `Nullable` on, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`; build with `dotnet build -warnaserror`. No rule is turned off under `src/`; a rule that conflicts with a signature in this plan is suppressed only by a narrow `[SuppressMessage]` with a justification, reported in the task report (R4). Logs use `[LoggerMessage]` source-generated methods.
- **Tenant:** comes only from the token (`Caller.TenantId`); never from a route, query or body. Single-tenant installs use `Tenants.Default = "default"`.
- **Instance ids:** always generated by the server (`ProcessEngine.StartAsync` → `IIdGenerator`). No request contract carries an instance id; unknown JSON members are refused (K68).
- **Errors:** every non-2xx response body is RFC 7807 `application/problem+json` written through `IProblemDetailsService`, with the extension `code` from `ApiErrors`. No endpoint builds `ProblemDetails` itself; it returns `ApiProblem`. A 5xx never carries `detail` or exception text.
- **Edge checks:** request text is checked by ASP.NET Core 10's built-in minimal API validation (`AddValidation()`; `[Required]`, `[MaxLength]`, `[Range]` and the API's one custom `[Storable]` attribute on contracts and parameters, K83). Caller text that reaches SQL directly (not through the runtime) always carries `[Storable]` and a length cap from `EdgeLimits` (M9); claims are checked the same way in `CallerResolver`.
- **Time:** the API reads no clock. Paging keys and timestamps come from the database.
- **Tests:** API and host tests live in `tests/Engine.Integration.Tests` under `Api/` and `Host/` (K45). Each test class gets its own database (`DatabaseTest`) and its own `EngineApiFactory`, with role `api` unless the test is about roles. The factory serves on real Kestrel (`UseKestrel`, new in .NET 10, K84), so body limits and path rules are the production ones. Factory settings go through `builder.UseSetting` (the factory passes them to `Program` as arguments, so they are seen before `Build`; `ConfigureAppConfiguration` would be too late). Tokens come from `TestTokens`. `Ct` on every call that takes a token. Test rows written as `/* … */` hold values a constant cannot spell (long or computed strings); put those rows in a `MemberData`. A public test method takes no internal type as a parameter (CS0051): pass names and parse them inside. No `Task.Delay`/`Thread.Sleep` waits; `Eventually` for loops.
- **Git:** branch `feat/engine-api` (ready). Local commits only; no push.
- **Downloads:** the first build restores the five packages above.

## Review Focus

Five inputs the spec implies but that no endpoint test would meet on its own, most likely first. Each is pinned by a test in the task that owns the code.

1. **A keyed completion retried after it succeeded** (the reply was lost, the client retries with the same `Idempotency-Key`): the task row is gone, so a naive claim check answers 404. Expected: the replay of the first response, `200` with `Idempotent-Replayed: true`. → Task 6, `Retried_keyed_completion_replays_instead_of_404`.
2. **Two users claim the same unassigned task at the same moment:** expected exactly one winner, everyone else `409 task-claimed`, the row holds the winner. → Task 6, `Concurrent_claims_have_one_winner`.
3. **A token whose identity text is unusable** (a tenant with `/` or U+0000, a 300-character subject, no subject, a group with U+0000): expected `403 invalid-identity`, never a 500 from PostgreSQL and never a silent fall-back to the default tenant. → Task 3, `Unusable_identity_claims_are_403`.
4. **Variables the engine cannot keep** (a duplicate key, nesting 40 deep, a `\u0000` string, an array instead of an object): expected `400` (`invalid-request` when the edge refuses it, `invalid-variables` when the core does), nothing stored, never a 500. → Task 5, `Unusable_variables_are_400_and_store_nothing`.
5. **A BPMN file saved with a byte-order mark or as UTF-16** (common from Windows editors), and one that is not text at all: expected the same deployment as the plain UTF-8 file (`200`, not a new version), and `400` for invalid bytes. → Task 4, `Xml_with_byte_order_mark_deploys`, `Xml_that_is_not_utf8_is_400`.

## Shared pieces (DRY map)

Every piece below is written once, by the task named, and only used afterwards. The right column is the duplication it prevents; a reviewer rejects a task that re-implements one of them.

| Piece | Task | Used by | Prevents |
|---|---|---|---|
| `OptionChecks.AddValidatedOptions` / `Require` (made public) | 1 | 2, 3 | a second options-validation style in API and host |
| `StorableText.IsStorable` (made public) | 1 | 3, 4, 6 | a second "can PostgreSQL store this" check |
| `HostConfiguration.Sections` (one table of section → options type) | 2 | 2, 3 | per-options `Bind` calls spread over the host |
| `EngineApiFactory`, `ApiTest`, `TestTokens`, `TestCaller`, `ApiCalls` | 2, 3 | 3–8 | per-test-class host and token setup |
| `ProblemCatalog` + `ApiErrors` (the one mapping table) | 3 | 3–8 | status codes chosen inside endpoints |
| `ApiProblem` (the one problem writer) + `ProblemShaping.Customize` (the one place that adds `code`, `type`, `traceId`, `Retry-After`, strips 5xx detail and counts) | 3 | 3–8 | a problem body or a metric written anywhere else |
| `Caller` + `CallerResolver` | 3 | 3–8 | claims read inside endpoints |
| `EnginePolicies` | 3 | 3–8 | role lists repeated per endpoint |
| `EndpointConventions.EngineQuery` / `EngineCommand` | 3 / 5 | 3–7 | per-endpoint name, policy, tags, problem responses, idempotency metadata |
| `StorableAttribute` + `EdgeLimits` (with built-in validation) | 3 | 3–6 | ad-hoc length and storability checks in endpoints |
| `ProcessKeyRouteConstraint` (`{key:processKey}`) | 4 | 4, 5 | a key check in each definition endpoint |
| `Page<T>`, `TimeKey`, `HistoryKey`, `Paging.ReadAsync` (persistence) | 5 | 5, 6, 7 | a LIMIT+1 loop per store |
| `PageResponse<T>`, `IPageQuery`, `PageTokens`, `Pagination` (API) | 5 | 5, 6, 7 | per-endpoint cursor encoding and page-size checks |
| `VariablesBinding.TryRead` | 5 | 5, 6 | variables parsed differently per command (CONTRACT 9) |
| `CommandResults` (+ `Idempotent-Replayed`) | 5 | 5, 6, 7 | per-endpoint handling of `CommandStatus` |
| `InstanceSql.Find` (one SQL text) | 5 | `PostgresInstanceStore.FindAsync`, `InstanceQueries.GetAsync` | the instance lookup written twice |

---

## File Structure

```
Directory.Packages.props                         five new package versions (Tasks 2, 3, 7)
BpmnEngine.slnx                                  two new projects (Task 2)
src/Engine.Runtime/                              Task 1 only: surface narrowing (see Task 1 Files)
src/Engine.Persistence/
  DatabaseProbe.cs                               + GetConnectionLimitsAsync (Task 2)
  Paging/Page.cs  Paging/Paging.cs               Page<T>, TimeKey, HistoryKey; LIMIT+1 reader (Task 5)
  Definitions/DefinitionCatalog.cs               definition by key/version, its XML (Task 4)
  Instances/InstanceSql.cs  Instances/InstanceQueries.cs   shared find SQL; view + variables (Task 5)
  History/HistoryStore.cs                        + ReadPageAsync (Task 5)
  Tasks/UserTaskStore.cs                         list by assignee / group, guarded claim (Task 6)
  Incidents/IncidentStore.cs                     paged list (Task 7)
src/Engine.Api/
  Engine.Api.csproj
  EngineApiExtensions.cs                         AddEngineApi, UseEngineApi, MapEngineApi
  ApiOptions.cs
  Auth/        AuthOptions, Tenants, EngineRoles, EnginePolicies, Caller, CallerResolver, CallerRejectedException,
               JwtSetup, ProblemAuthorizationResultHandler
  Problems/    ApiErrors, ProblemCatalog, ApiProblem, ProblemShaping, EngineExceptionHandler
  Http/        EdgeLimits, StorableAttribute, BodyLimit, JsonSetup, ProcessKeyRouteConstraint,
               VariablesBinding, IdempotencyKey, CommandResults, Pagination, PageTokens, IPageQuery
  Endpoints/   EndpointConventions, MeEndpoints, DeploymentEndpoints, DefinitionEndpoints, InstanceEndpoints,
               TaskEndpoints, TaskAccess, IncidentEndpoints
  Contracts/   one file per area: Identity, Deployments, Definitions, Instances, Tasks, Incidents, Paging
  OpenApi/OpenApiSetup.cs                        document + operation transformers (Task 7)
  Telemetry/ApiMetrics.cs
  Log.cs
src/Engine.Host/
  Engine.Host.csproj  Program.cs  appsettings.json
  EngineHostBuilder.cs  HostRoles.cs  EngineHostOptions.cs  TelemetryOptions.cs  HostConfiguration.cs
  PoolSizing.cs  PoolBudgetCheck.cs  StartedHealthCheck.cs  HealthEndpoints.cs  Log.cs
docs/operations/engine-host.md                   roles, configuration, pool formula, shutdown, health, idempotency
tests/Engine.Integration.Tests/
  Api/Infrastructure/  EngineApiFactory, ApiTest, TestTokens, TestCaller, ApiCalls
  Api/                 Auth, ProblemCatalog, ProblemShaping, Storable, JsonSetup, Deployment, Definition,
                       Instance, Task, Incident, OpenApi, AuthorizationMatrix, ApiScenario, InternalError tests
  Host/                HostTests, ShutdownTests
  Persistence/         DatabaseProbe, DefinitionCatalog, InstanceQueries, HistoryPaging, UserTaskStore, IncidentStore tests
  Runtime/             SurfaceTests (new); IdempotencyTests, CommandProcessorTests, HostingTests, LayeringTests (modified)
```

---

### Task 1: Plan 2 hand-over — the runtime's client surface

**Files:**
- Modify: `src/Engine.Runtime/IProcessEngine.cs`, `ProcessEngine.cs`, `EngineException.cs`, `OptionChecks.cs`
- Modify: `src/Engine.Runtime/Commands/{CommandProcessor,CommandRequest,StorableText}.cs`; Create: `src/Engine.Runtime/Commands/CommandOutcome.cs`
- Modify (make `internal`): `Jobs/{JobExecutor,JobExecutorService,TimerStartRunner}.cs`, `History/{OutboxDispatcher,OutboxDispatcherService}.cs`, `Maintenance/{EngineMaintenance,MaintenanceService}.cs`, `Hosting/DatabasePreparationService.cs`, `Health/{Database,JobLag,Outbox,Partition}HealthCheck.cs`, `Telemetry/{EngineMetrics,CommandTelemetry}.cs`
- Modify: `src/Engine.Runtime/Hosting/{EngineOptions,EngineServiceCollectionExtensions}.cs`
- Test: `tests/Engine.Integration.Tests/Runtime/SurfaceTests.cs` (new), `IdempotencyTests.cs`, `CommandProcessorTests.cs`, `HostingTests.cs`, and every test that names `CommandStatus.Unchanged` / `JobGone` (12 places)

**Interfaces:**
- Consumes: Plan 2 as built.
- Produces:
  ```csharp
  namespace Engine.Runtime;
  public enum CommandStatus { Applied, Duplicate }                       // the only two a client ever gets (M13)
  public sealed record CommandResult(Guid InstanceId, CommandStatus Status);   // unchanged shape
  public enum EngineErrorCode { DefinitionNotFound, InstanceNotFound, StateTooLarge, TooManyConflicts, InvalidInput,
                                IdempotencyKeyReused }                  // new last member (K50)
  public static class OptionChecks {                                    // was internal (K52)
      public static bool IsDelay(TimeSpan value);
      public static IServiceCollection AddValidatedOptions<T>(this IServiceCollection services, Action<T> validate) where T : class;
      public static void Require(bool valid, string owner, string problem);
  }
  namespace Engine.Runtime.Commands;
  public static class StorableText { public static bool IsStorable(string text); /* Sanitize, EnsureVariables stay internal */ }
  internal enum CommandOutcome { Applied, Unchanged, Duplicate, JobGone }
  internal sealed record ProcessedCommand(Guid InstanceId, CommandOutcome Outcome) {
      /// <exception cref="InvalidOperationException">Unchanged or JobGone: a client command never gets them.</exception>
      public CommandResult ToClientResult();
  }
  // CommandProcessor (now internal): ExecuteAsync and StartAsync return Task<ProcessedCommand>.
  // CommandTelemetry.Succeeded(CommandOutcome); EngineMetrics.TrackAsync<T>(…, Func<T, CommandOutcome> outcomeOf).
  namespace Engine.Runtime.Hosting;
  public sealed class EngineOptions {
      public string ConnectionString { get; set; } = "";
      public bool MigrateOnStartup { get; set; } = true;
      /// <summary>Npgsql's Maximum Pool Size for the engine's data source; null keeps the connection string's value.</summary>
      public int? MaxPoolSize { get; set; }
      /// <summary>Npgsql's Max Auto Prepare; every engine SQL text is constant, so preparing them saves a parse per statement.</summary>
      public int MaxAutoPrepare { get; set; } = 64;
      internal EngineOptions Validated();   // MaxPoolSize null or ≥ 1; MaxAutoPrepare ≥ 0
  }
  ```

**Rules:**
- **M13, internal orchestration:** every class in the Files list above becomes `internal` (tests keep access through the existing `InternalsVisibleTo`). The exported types of `Engine.Runtime` are exactly the list in `Runtime_exports_only_the_client_surface`.
- **Status split (K48):** the processor, `JobExecutor` and `TimerStartRunner` use `CommandOutcome`; `ProcessEngine` is the one place that calls `ToClientResult()`. Telemetry outcome strings (`applied`, `duplicate`, `unchanged`) do not change.
- **`IdempotencyKeyReused` (K50):** `AppliedKeyAsync` throws it instead of `InvalidInput` when the stored fingerprint differs; message unchanged.
- **M9 in the runtime (K51):** `EnsureInput` refuses a tenant that `IsStorable` rejects with `InvalidInput` ("The tenant holds a character that cannot be stored …", via the existing `Unstorable`). `ProcessEngine.StartAsync` answers an unstorable `definitionKey` with `DefinitionNotFound` before any SQL (no such process can have been deployed: process ids are `xsd:ID`).
- **Data source:** `CreateDataSource` builds the connection string with `NpgsqlConnectionStringBuilder`, sets `MaxPoolSize` when the option has one and `MaxAutoPrepare` always. `AddEngineRuntime` registers `AddValidatedOptions<EngineOptions>(o => o.Validated())`. A connection string stays optional here (a host or test may register its own data source); the host requires it (Task 2).

- [ ] **Step 1: Failing tests**

```csharp
// SurfaceTests (new, no database)
[Fact] public void Runtime_exports_only_the_client_surface() {
    var exported = typeof(IProcessEngine).Assembly.GetExportedTypes().Select(t => t.FullName!).Order(StringComparer.Ordinal);
    Assert.Equal([
        "Engine.Runtime.CommandResult", "Engine.Runtime.CommandStatus", "Engine.Runtime.Commands.CommandProcessorOptions",
        "Engine.Runtime.Commands.StorableText", "Engine.Runtime.EngineErrorCode", "Engine.Runtime.EngineException",
        "Engine.Runtime.Health.EngineHealthChecksBuilderExtensions", "Engine.Runtime.Health.HealthOptions",
        "Engine.Runtime.History.OutboxOptions", "Engine.Runtime.Hosting.EngineOptions",
        "Engine.Runtime.Hosting.EngineServiceCollectionExtensions", "Engine.Runtime.IProcessEngine",
        "Engine.Runtime.Jobs.IServiceTaskHandler", "Engine.Runtime.Jobs.JobExecutorOptions",
        "Engine.Runtime.Jobs.ServiceTaskContext", "Engine.Runtime.Maintenance.MaintenanceOptions",
        "Engine.Runtime.OptionChecks", "Engine.Runtime.Telemetry.EngineTelemetry"], exported);
}
[Fact] public void A_client_gets_only_applied_or_duplicate() =>
    Assert.Equal([CommandStatus.Applied, CommandStatus.Duplicate], Enum.GetValues<CommandStatus>());
[Fact] public void Unchanged_and_JobGone_never_become_client_results() {
    /* new ProcessedCommand(id, Unchanged).ToClientResult() and (…, JobGone) → InvalidOperationException;
       Applied/Duplicate map to the same InstanceId and status */
}

// IdempotencyTests: rename A_key_reused_for_another_request_is_InvalidInput → A_key_reused_for_another_request_is_IdempotencyKeyReused;
// its Assert.All now expects EngineErrorCode.IdempotencyKeyReused.

// CommandProcessorTests
[Theory] [InlineData("t\u0000")] [InlineData("t\ud800")]
public async Task Unstorable_tenant_is_InvalidInput(string tenant) {
    /* Engine.StartAsync(tenant, "p") and Engine.CancelAsync(tenant, Guid.NewGuid(), "x") → EngineException InvalidInput;
       no PostgresException */
}
[Fact] public async Task Unstorable_definition_key_is_DefinitionNotFound() { /* StartAsync(Tenant, "p\u0000") → DefinitionNotFound */ }

// HostingTests
[Fact] public async Task Pool_size_and_auto_prepare_come_from_the_options() {
    /* AddEngineRuntime(o => { ConnectionString = db; MaxPoolSize = 7; MaxAutoPrepare = 16 }); resolve NpgsqlDataSource;
       new NpgsqlConnectionStringBuilder(ds.ConnectionString): MaxPoolSize == 7, MaxAutoPrepare == 16 */
}
[Fact] public async Task Engine_options_out_of_range_stop_the_host() { /* MaxPoolSize = 0 → host.StartAsync throws OptionsValidationException naming MaxPoolSize */ }
```

- [ ] **Step 2:** `dotnet build -warnaserror` → FAIL (`CommandOutcome`, `ProcessedCommand`, `IdempotencyKeyReused`, `EngineOptions.MaxPoolSize` do not exist).
- [ ] **Step 3:** Make the changes in **Rules**; update the 12 test usages of `CommandStatus.Unchanged`/`JobGone` to `CommandOutcome` (processor-level asserts read `.Outcome`; engine-level asserts keep `CommandStatus`).
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 warnings; Core 915 + all integration tests PASS (393 + the new ones).
- [ ] **Step 5:** Commit: `refactor(runtime): narrow the client surface (Plan 2 hand-over M9, M13)`

**Review focus:** no behavior change besides the three named (key reuse code, tenant check, key check); `ToClientResult` is the only mapping; nothing public that only the worker needs; telemetry outcome strings unchanged.

---

### Task 2: Host — roles, options, pool sizing, health, telemetry, shutdown

**Files:**
- Create: `src/Engine.Host/{Engine.Host.csproj,Program.cs,appsettings.json,EngineHostBuilder.cs,HostRoles.cs,EngineHostOptions.cs,TelemetryOptions.cs,HostConfiguration.cs,PoolSizing.cs,PoolBudgetCheck.cs,StartedHealthCheck.cs,HealthEndpoints.cs,Log.cs}`
- Create: `src/Engine.Api/{Engine.Api.csproj,EngineApiExtensions.cs,ApiOptions.cs}` (skeleton; Task 3 fills it)
- Modify: `src/Engine.Persistence/DatabaseProbe.cs`
- Create: `docs/operations/engine-host.md`
- Modify: `Directory.Packages.props`, `BpmnEngine.slnx`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj` (`ProjectReference` Engine.Host; `PackageReference` Microsoft.AspNetCore.Mvc.Testing)
- Create: `tests/Engine.Integration.Tests/Api/Infrastructure/{EngineApiFactory,ApiTest}.cs`
- Test: `tests/Engine.Integration.Tests/Host/{HostTests,ShutdownTests}.cs`, `Persistence/DatabaseProbeTests.cs`, `Runtime/LayeringTests.cs`

**Interfaces:**
- Consumes: Task 1 (`OptionChecks`, `EngineOptions.MaxPoolSize`), `AddEngineRuntime`, `AddEngineWorkers`, `AddEngineChecks`, `EngineTelemetry.MeterName/ActivitySourceName`, `JobExecutorOptions`.
- Produces:
  ```csharp
  namespace Engine.Persistence;
  public sealed record ConnectionLimits(int MaxConnections, int ReservedConnections) { public int Available => MaxConnections - ReservedConnections; }
  // DatabaseProbe:
  public Task<ConnectionLimits> GetConnectionLimitsAsync(CancellationToken ct = default);
  //   SELECT current_setting('max_connections')::int,
  //          current_setting('superuser_reserved_connections')::int + coalesce(current_setting('reserved_connections', true)::int, 0)

  namespace Engine.Api;
  public sealed class ApiOptions {
      public const string Section = "Api";
      public long MaxRequestBodyBytes { get; set; } = 1_048_576;   // JSON bodies
      public long MaxDeploymentBytes { get; set; } = 4_194_304;    // the BPMN upload
      public int DefaultPageSize { get; set; } = 50;
      public int MaxPageSize { get; set; } = 200;
      internal ApiOptions Validated();   // both byte limits ≥ 1024; 1 ≤ DefaultPageSize ≤ MaxPageSize ≤ 1000
  }
  public static class EngineApiExtensions {
      public static IServiceCollection AddEngineApi(this IServiceCollection services);  // needs AddEngineRuntime; options bound by the host
      public static IApplicationBuilder UseEngineApi(this IApplicationBuilder app);
      public static RouteGroupBuilder MapEngineApi(this IEndpointRouteBuilder endpoints);   // the one group every endpoint module maps on
  }

  namespace Engine.Host;
  [Flags] internal enum HostRoles { None = 0, Api = 1, Worker = 2 }
  internal sealed class EngineHostOptions {
      public const string Section = "Host";
      public string Roles { get; set; } = "api,worker";
      public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);
      /// <exception cref="ArgumentException">Empty, or a name other than api / worker; the message names Host:Roles.</exception>
      public HostRoles ParseRoles();   // comma-separated, trimmed, case-insensitive, duplicates allowed
      // validated on start: Roles parses; ShutdownTimeout ≥ JobExecutorOptions.ShutdownGrace + 5 s (message names ShutdownTimeout)
  }
  internal sealed class TelemetryOptions {
      public const string Section = "Telemetry";
      public Uri? OtlpEndpoint { get; set; }        // null: no OpenTelemetry at all
      public string ServiceName { get; set; } = "bpmn-engine";
      internal TelemetryOptions Validated();   // ServiceName non-blank; OtlpEndpoint absolute when set
  }
  internal static class HostConfiguration {
      /// <summary>Section → options type, the one table. Each row: AddOptions<T>().BindConfiguration(section).</summary>
      public static void BindAll(IServiceCollection services);
  }
  internal static class PoolSizing {
      public const int ApiConnections = 32;
      public const int WorkerOverhead = 4;   // job acquisition, outbox dispatcher, maintenance, health checks
      public static int For(HostRoles roles, JobExecutorOptions jobs);   // (Api ? 32 : 0) + (Worker ? MaxConcurrency + TimerConcurrency + 4 : 0)
  }
  public static class EngineHostBuilder {
      /// <param name="configure">Runs before the engine's registrations, so its services win over the engine's
      /// TryAdd defaults; a deployment adds its service-task handlers here (K46).</param>
      public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null);
  }
  // Program.cs: EngineHostBuilder.Build(args).Run();  public partial class Program;
  ```
- Produces (test):
  ```csharp
  namespace Engine.Integration.Tests.Api.Infrastructure;
  public sealed class EngineApiFactory(
      TestDatabase database, string roles = "api", IReadOnlyDictionary<string, string?>? settings = null,
      Action<IServiceCollection>? services = null) : WebApplicationFactory<Program> {
      public RecordingLoggerProvider Logs { get; }
      // constructor: UseKestrel(0) — a free loopback port; clients from CreateClient() go over real HTTP (K84)
      // ConfigureWebHost: UseSetting Engine:ConnectionString, Engine:MaxPoolSize = "8", Host:Roles = roles, then `settings`;
      // ConfigureLogging adds Logs; ConfigureTestServices runs `services`.
  }
  public abstract class ApiTest(PostgresFixture fixture) : DatabaseTest(fixture) {
      protected EngineApiFactory Api { get; }                       // built in InitializeAsync, disposed in DisposeAsync
      protected virtual string Roles => "api";
      protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>();
      protected virtual void ConfigureServices(IServiceCollection services) { }
  }
  ```

**Rules:**
- **Projects:** `Engine.Api.csproj` is `Microsoft.NET.Sdk` with `<FrameworkReference Include="Microsoft.AspNetCore.App" />`, project references Core, Persistence, Runtime, `InternalsVisibleTo` `Engine.Integration.Tests`. `Engine.Host.csproj` is `Microsoft.NET.Sdk.Web`, references Api and Runtime and the two OpenTelemetry packages, `InternalsVisibleTo` `Engine.Integration.Tests`. `Program` must be public for `WebApplicationFactory`; if CA1515 fires on it or on `EngineHostBuilder`, suppress narrowly (R4).
- **`Build` order:** `WebApplication.CreateBuilder(args)` → `configure` → parse roles from `builder.Configuration.GetSection(Host)` (invalid → `ArgumentException` at build) → `HostConfiguration.BindAll` → `AddEngineRuntime()` → worker: `AddEngineWorkers()` → api: `AddEngineApi()` → health checks → host options → pool sizing → `PoolBudgetCheck` → telemetry → `Build()` → api: `UseEngineApi()` and `MapEngineApi()` → `HealthEndpoints.Map(app)`.
- **Binding table** (`HostConfiguration`): `Engine` → `EngineOptions`; `Engine:Commands` → `CommandProcessorOptions`; `Engine:Jobs` → `JobExecutorOptions`; `Engine:Outbox` → `OutboxOptions`; `Engine:Maintenance` → `MaintenanceOptions`; `Engine:Health` → `HealthOptions`; `Host` → `EngineHostOptions`; `Telemetry` → `TelemetryOptions`; `Api` → `ApiOptions`. Task 3 adds `Auth` → `AuthOptions`. Every options class is validated on start: the runtime's through Task 1, `ApiOptions` in `AddEngineApi` (`AddValidatedOptions`), the host's own here. The host adds two rules: `Engine:ConnectionString` must not be blank, and `Host:ShutdownTimeout ≥ Engine:Jobs:ShutdownGrace + 5 s` (validator over `IOptions<JobExecutorOptions>`).
- **Roles (K54):** `api` adds the API; `worker` adds the loops. Every role prepares the database and serves health. Every section is bound in every role, but an options class is validated only by the registration of the role that uses it (`Api:*` and `Auth:*` on a worker-only node are ignored).
- **Pool (K55):** `PostConfigure<EngineOptions>`: `MaxPoolSize ??= PoolSizing.For(roles, jobs)`. `PoolBudgetCheck : IHostedService` (registered after `AddEngineRuntime`, so after the database is prepared) reads `GetConnectionLimitsAsync` once and logs `PoolExceedsServer` (warning, values in the message) when `MaxPoolSize > Available`; a failure to read is logged, never fatal. The formula goes in `docs/operations/engine-host.md` and in the XML doc of `PoolSizing`, verbatim:
  ```
  Per node:  pool = A + W            (Engine:MaxPoolSize, when set, replaces the sum)
             A = 32                                         if the node has the api role, else 0
             W = Jobs:MaxConcurrency + Jobs:TimerConcurrency + 4   if it has the worker role, else 0
                 (4 = job acquisition, outbox dispatcher, maintenance, health checks)
  Cluster:   Σ pool over every node that can run at once (include the rolling-deploy surge)
               ≤ max_connections − superuser_reserved_connections − reserved_connections − 10
                 (10 = migrations, psql sessions, monitoring, replication)
  Example:   max_connections 200, 4 api+worker nodes + 1 surge node at the defaults:
             5 × (32 + 16 + 4 + 4) = 280 > 200 − 3 − 0 − 10 = 187  →  set Engine:MaxPoolSize = 37 (5 × 37 = 185)
  Sizing:    an api node holds a connection ~2 round trips per command; at 4000 commands/s and ~4 ms held,
             the cluster needs about 16 busy connections (Little's law), so 32 per api node is headroom, not need.
  ```
- **Shutdown (K56):** `Configure<HostOptions>(o => o.ShutdownTimeout = EngineHostOptions.ShutdownTimeout)`. The job executor gives its running handlers `ShutdownGrace` and keeps the lease of one that does not end (P19); the timeout leaves room for that, for Kestrel to drain in-flight requests, and for the last commits.
- **Health (K57):** `AddHealthChecks().AddEngineChecks().AddCheck<StartedHealthCheck>("engine-started")` (healthy once `IHostApplicationLifetime.ApplicationStarted` fired). `HealthEndpoints.Map`: `/health/live` (no checks), `/health/ready` (`engine-database`, `engine-started`), `/health` (all, JSON `{ status, entries: { name: { status, description } } }`, no exception text); all `AllowAnonymous()`.
- **Telemetry (K58):** only when `Telemetry:OtlpEndpoint` is set: `AddOpenTelemetry().ConfigureResource(AddService(ServiceName)).WithMetrics(AddMeter(EngineTelemetry.MeterName, "Engine.Api", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Authentication", "Microsoft.AspNetCore.Authorization", "Npgsql")).WithTracing(AddSource(EngineTelemetry.ActivitySourceName, "Microsoft.AspNetCore", "Npgsql")).UseOtlpExporter(OtlpExportProtocol.Grpc, endpoint)`. (`"Engine.Api"` is `ApiMetrics.MeterName` from Task 3; write the literal now and replace it with the constant in Task 3. The two authentication/authorization meters are new in ASP.NET Core 10.)
- **`appsettings.json`:** `Host:Roles` `"api,worker"`, logging levels; no connection string, no secrets (an unconfigured host fails at start).
- **LayeringTests:** generalize the existing scan into one helper `AssertNoDirectDatabaseAccess(string project, string[] allowed)` (`using Npgsql`, `using Dapper`, `PostgresException`, `_pkey`) used for Runtime (allowed: the host wiring file), Api and Host (allowed: none); add a csproj check that Api and Host have no `Npgsql`/`Dapper` `PackageReference`.

- [ ] **Step 1: Failing tests**

```csharp
// HostTests(PostgresFixture fixture) — via EngineApiFactory unless noted
[Theory] [InlineData("api", "Api")] [InlineData("worker", "Worker")]
[InlineData("api,worker", "Api, Worker")] [InlineData(" Worker , api ", "Api, Worker")]
public void Roles_parse_from_configuration(string value, string expected) { /* ParseRoles() == Enum.Parse<HostRoles>(expected) */ }
[Theory] [InlineData("")] [InlineData("web")] [InlineData("api,,worker")]
public void Unknown_roles_are_refused(string value) { /* ArgumentException, message contains "Host:Roles" */ }
[Theory] [InlineData("Api", 32)] [InlineData("Worker", 24)] [InlineData("Api, Worker", 56)]
public void Default_pool_size_follows_the_roles(string roles, int expected) { /* default JobExecutorOptions; also MaxConcurrency 8 + TimerConcurrency 2, Worker → 14 */ }
[Fact] public async Task Configured_pool_size_wins() { /* settings Engine:MaxPoolSize = 9 → data source MaxPoolSize 9 */ }
[Fact] public async Task Api_only_host_runs_no_worker_loops() {
    /* roles "api": IEnumerable<IHostedService> holds DatabasePreparationService and none of JobExecutorService,
       OutboxDispatcherService, MaintenanceService; roles "worker": all three */
}
[Fact] public async Task Api_options_are_validated_only_for_the_api_role() {
    /* Api:MaxPageSize = 0: roles "worker" starts; roles "api" fails with OptionsValidationException naming MaxPageSize */
}
[Theory]
[InlineData("Engine:ConnectionString", "")]           [InlineData("Engine:MaxPoolSize", "0")]
[InlineData("Engine:Commands:MaxConflictRetries", "-1")] [InlineData("Engine:Jobs:BatchSize", "0")]
[InlineData("Engine:Outbox:BatchSize", "0")]          [InlineData("Engine:Maintenance:MonthsAhead", "0")]
[InlineData("Engine:Health:JobLagDegraded", "00:00:00")] [InlineData("Host:ShutdownTimeout", "00:00:06")]
[InlineData("Telemetry:ServiceName", "")]             [InlineData("Api:MaxPageSize", "0")]
public async Task Every_options_class_is_validated_on_start(string key, string value) {
    /* roles "api,worker"; starting the factory fails; the innermost exception is OptionsValidationException
       whose message names the last segment of the key (ShutdownTimeout: 6 s < 2 s grace + 5 s) */
}
[Fact] public async Task Shutdown_timeout_comes_from_the_host_options() { /* Host:ShutdownTimeout 00:00:45 → IOptions<HostOptions>.Value.ShutdownTimeout == 45 s */ }
[Theory] [InlineData("api")] [InlineData("worker")] [InlineData("api,worker")]
public async Task Health_endpoints_answer_for_every_role(string roles) {
    /* GET /health/live → 200 "Healthy"; /health/ready → 200; /health → 200 JSON whose entries are exactly
       engine-database, engine-jobs, engine-outbox, engine-partitions, engine-started; no "exception" member */
}
[Fact] public async Task Pool_larger_than_the_server_allows_is_logged() { /* Engine:MaxPoolSize 600 vs max_connections 500 → Logs has PoolExceedsServer */ }
[Fact] public async Task Telemetry_is_registered_only_with_an_endpoint() {
    /* no endpoint: Services.GetService<MeterProvider>() and GetService<TracerProvider>() null;
       Telemetry:OtlpEndpoint = http://127.0.0.1:4317 → both non-null (nothing listens; export failures are not test failures) */
}

// ShutdownTests — real Kestrel via EngineHostBuilder.Build(["--urls=http://127.0.0.1:0", "--Engine:ConnectionString=…",
//   "--Engine:MaxPoolSize=8", "--Host:Roles=worker"], b => b.Services.AddKeyedSingleton<IServiceTaskHandler>("send-email", handler))
//   where handler is a RecordingHandler instance the test holds
[Fact] public async Task Stopping_a_worker_gives_back_the_job_of_a_handler_that_ends_in_the_grace() {
    /* handler Behavior = await Task.Delay(Infinite, ct) (ends on cancellation); deploy ServiceThenTask, start;
       Eventually handler called; StopAsync returns in < ShutdownTimeout; the job row has locked_by NULL */
}

// DatabaseProbeTests : DatabaseTest
[Fact] public async Task Connection_limits_are_read() { /* MaxConnections 500 (fixture), ReservedConnections ≥ 3 */ }

// LayeringTests
[Fact] public void Api_and_host_use_no_database_client_directly() { }
[Fact] public void Api_and_host_reference_no_database_package() { }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Host|FullyQualifiedName~Layering|FullyQualifiedName~DatabaseProbe"` → FAIL (projects do not exist).
- [ ] **Step 3:** Add the package versions, create both projects and add them to `BpmnEngine.slnx`; implement the **Rules**; write `docs/operations/engine-host.md` (sections: Roles, Configuration (the binding table with each key's default), Connection pool (the formula verbatim), Shutdown, Health endpoints, Telemetry).
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 warnings, all PASS.
- [ ] **Step 5:** Commit: `feat(host): engine host with roles, validated options, pool sizing, health and telemetry`

**Review focus:** the roles really decide what runs (no worker loop in an api-only node); no options class escapes `ValidateOnStart`; the pool default per role matches the formula in the doc; nothing in Api/Host touches Npgsql; the shutdown test reads the job row, not a log line.

---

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

### Task 5: Instance endpoints, `Idempotency-Key`, paging

**Files:**
- Create: `src/Engine.Persistence/Paging/{Page,Paging}.cs`, `src/Engine.Persistence/Instances/{InstanceSql,InstanceQueries}.cs`
- Modify: `src/Engine.Persistence/Instances/PostgresInstanceStore.cs` (`FindAsync` uses `InstanceSql.Find`), `src/Engine.Persistence/History/HistoryStore.cs`
- Create: `src/Engine.Api/Http/{IdempotencyKey,CommandResults,VariablesBinding,Pagination,PageTokens,IPageQuery}.cs`, `src/Engine.Api/Endpoints/InstanceEndpoints.cs`, `src/Engine.Api/Contracts/{Instances,Paging}.cs`
- Modify: `src/Engine.Api/Endpoints/EndpointConventions.cs` (`EngineCommand`), `src/Engine.Api/EngineApiExtensions.cs`, `docs/operations/engine-host.md` (section "Idempotency-Key")
- Test: `tests/Engine.Integration.Tests/Persistence/{InstanceQueriesTests,HistoryPagingTests}.cs`, `tests/Engine.Integration.Tests/Api/InstanceTests.cs`

**Interfaces:**
- Consumes: `IProcessEngine.StartAsync/SetVariablesAsync/CancelAsync`, `CommandResult`, `InstanceView`, `HistoryEntry`, `DefinitionStore.GetAsync` (cached; for the definition key and version), Tasks 3–4.
- Produces:
  ```csharp
  namespace Engine.Persistence.Paging;
  public readonly record struct TimeKey(DateTimeOffset At, Guid Id);                 // tasks, incidents
  public readonly record struct HistoryKey(long InstanceVersion, int Ordinal);       // history
  public sealed record Page<T>(IReadOnlyList<T> Items, bool HasMore);
  internal static class Paging {
      /// <summary>Runs a command whose last parameter is the LIMIT, set here to limit + 1; trims the extra row into HasMore.</summary>
      public static Task<Page<T>> ReadAsync<T>(NpgsqlCommand command, int limit, Func<NpgsqlDataReader, T> read, CancellationToken ct);
      public static TimeKey Start => new(DateTimeOffset.MinValue, Guid.Empty);      // "before everything", so one SQL text serves every page
  }
  namespace Engine.Persistence.Instances;
  public sealed record InstanceDetails(InstanceView View, string? VariablesJson);    // VariablesJson: null once the instance has ended
  public sealed class InstanceQueries(NpgsqlDataSource dataSource) {
      public Task<InstanceDetails?> GetAsync(string tenantId, Guid instanceId, CancellationToken ct = default);
  }
  internal static class InstanceSql { public const string Find = /* FindAsync's UNION, plus state -> 'variables' (NULL in the summary branch) */ ""; }
  // HistoryStore:
  public Task<Page<HistoryEntry>> ReadPageAsync(string tenantId, Guid instanceId, HistoryKey? after, int limit, CancellationToken ct = default);
  //   ReadAsync keeps its signature and shares the SQL text (WHERE (instance_version, ordinal) > ($3, $4) … LIMIT $5; ReadAsync passes (0, -1) and LIMIT NULL)

  namespace Engine.Api.Http;
  public static class IdempotencyKey {
      public const string Header = "Idempotency-Key";
      public const string ReplayedHeader = "Idempotent-Replayed";
      internal const string Description = /* the text in Rules, verbatim */ "";
  }
  internal static class CommandResults {
      public static IResult Ok(HttpContext http, CommandResult result);                        // 200 CommandResponse
      public static IResult Created(HttpContext http, CommandResult result, string location);  // 201 + Location
      // Duplicate → the same status and body, plus Idempotent-Replayed: true
  }
  internal static class VariablesBinding {
      /// <summary>null stays null; an object becomes JsonNode.Parse(raw text) (CONTRACT 9); anything else is invalid-request.</summary>
      public static bool TryRead(JsonElement? element, string field, out JsonObject? variables, [NotNullWhen(false)] out IResult? problem);
  }
  public interface IPageQuery { string? Page { get; } int? PageSize { get; } }
  public sealed record PageQuery(string? Page, [Range(1, int.MaxValue)] int? PageSize) : IPageQuery;   // [AsParameters]; the upper bound is ApiOptions.MaxPageSize, checked in Pagination (configuration, not an attribute)
  internal static class PageTokens { public static string Encode<TKey>(TKey key); public static bool TryDecode<TKey>(string token, out TKey key); }  // base64url(JSON)
  internal static class Pagination {
      public static bool TryResolve<TKey>(IPageQuery query, ApiOptions options, out TKey? after, out int limit,
                                          [NotNullWhen(false)] out IResult? problem) where TKey : struct;
      public static PageResponse<TOut> ToResponse<TIn, TOut, TKey>(Page<TIn> page, Func<TIn, TKey> keyOf, Func<TIn, TOut> map);
  }
  namespace Engine.Api.Endpoints;
  // EndpointConventions:
  /// <summary>EngineQuery + metadata IdempotentCommand, an optional Idempotency-Key header, and problems 409/422.</summary>
  public static RouteHandlerBuilder EngineCommand(this RouteHandlerBuilder builder, string name, string tag, string policy);
  internal sealed class IdempotentCommand;   // endpoint metadata; Task 7's OpenAPI transformer reads it
  // Contracts
  public sealed record PageResponse<T>(IReadOnlyList<T> Items, string? NextPage);
  public sealed record StartRequest([MaxLength(EdgeLimits.MaxBusinessKeyLength)] string? BusinessKey, JsonElement? Variables);
  public sealed record CancelRequest([Required, MaxLength(EdgeLimits.MaxReasonLength)] string? Reason);
  public sealed record CommandResponse(Guid InstanceId);
  public sealed record InstanceResponse(Guid Id, string DefinitionKey, int DefinitionVersion, string? BusinessKey,
      InstanceStatus Status, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, JsonElement? Variables);
  public sealed record HistoryEntryResponse(long InstanceVersion, int Ordinal, string Kind, string? ElementId, Guid? TokenId,
      DateTimeOffset At, JsonElement? Data);
  ```

**Rules:**
- **Endpoints** (each `EngineCommand` takes `[FromHeader(Name = IdempotencyKey.Header)] string? idempotencyKey` and passes it through unchanged; the runtime checks it):

  | Route | Policy | Success |
  |---|---|---|
  | `POST /process-definitions/{key:processKey}/start` body `StartRequest` | `Instances` | 201, `Location: /process-instances/{id}`, `CommandResponse` |
  | `GET /process-instances/{id:guid}` | `Instances` | 200 `InstanceResponse` |
  | `GET /process-instances/{id:guid}/history` `[AsParameters] PageQuery` | `Instances` | 200 `PageResponse<HistoryEntryResponse>` |
  | `POST /process-instances/{id:guid}/cancel` body `CancelRequest` | `Admin` | 200 `CommandResponse` |
  | `PATCH /process-instances/{id:guid}/variables` body: a JSON object (`JsonElement`) | `Admin` | 200 `CommandResponse` |

- **Server ids only (hard requirement 1):** `StartRequest` has no id; with `UnmappedMemberHandling.Disallow` a body with `instanceId` is a 400 before the engine is called.
- **Edge checks:** the attributes on `StartRequest` and `CancelRequest` (built-in validation); variables through `VariablesBinding.TryRead` only (the PATCH body too, field name `body`). Storability of these is the runtime's (`InvalidInput`/`InvalidVariables`); the edge adds only lengths and shape.
- **GET instance:** `InstanceQueries.GetAsync`, then `DefinitionStore.GetAsync(tenant, view.DefinitionId)` for key and version (cached, K25); null → `instance-not-found`.
- **Paging (K74):** `pageSize` default `ApiOptions.DefaultPageSize`, 1..`MaxPageSize`, else `invalid-request`; `page` is the opaque token of the last row of the previous page (`PageTokens`), undecodable → `invalid-request` "The page token is not valid."; `NextPage` is null on the last page. History order is `(instance_version, ordinal)`.
- **`IdempotencyKey.Description`** (copy fixed; also the "Idempotency-Key" section of `docs/operations/engine-host.md`):
  > Optional, 1 to 128 characters. A key names one command on one target, for the whole tenant, for 24 hours. A request whose key was applied before is not run again: it gets the first request's status and body, with the header `Idempotent-Replayed: true`. A key is matched on the command and its target — the process key for a start; the instance, task or incident id otherwise — and never on the body: the same key on the same target with other variables, another business key or another reason is a replay of the first request, and its body is ignored. The same key on another command or target is refused with 422 `idempotency-key-reused`. After 24 hours the key may be used again.

- [ ] **Step 1: Failing tests**

```csharp
// InstanceQueriesTests : DatabaseTest (RuntimeHarness for setup)
[Fact] public async Task Active_instance_has_its_variables() { /* start {a:1} → View.Status Active, VariablesJson parses to {"a":1} */ }
[Fact] public async Task Ended_instance_has_none() { /* StraightThrough → Status Completed, VariablesJson null, EndedAt set */ }
[Fact] public async Task FindAsync_and_GetAsync_agree() { /* same InstanceView for an active and an ended instance */ }
[Fact] public async Task Unknown_or_foreign_instance_is_null() { }

// HistoryPagingTests : DatabaseTest
[Fact] public async Task History_pages_follow_version_and_ordinal() {
    /* UserTask process, complete, dispatch: ReadPageAsync(limit 2) → 2 items, HasMore; next from the last key → …;
       concatenation of all pages == ReadAsync */
}

// InstanceTests : ApiTest (deploys as Deployer; starts and reads as Service)
[Fact] public async Task Start_is_201_with_a_location_and_a_server_id() {
    /* POST start { businessKey "b-1", variables { amount: 5 } } → 201, Location /process-instances/{id};
       GET → definitionKey p, definitionVersion 1, status Active, businessKey b-1, variables {amount:5} */
}
[Fact] public async Task Start_body_with_an_instance_id_is_400() {   // hard requirement 1
    /* { "instanceId": "0193…", "variables": {} } → 400 invalid-request; process_instance has 0 rows */
}
[Fact] public async Task Keyed_start_replays_with_the_first_body() {
    /* key k: first {amount: 1} → 201 id A; second {amount: 2, businessKey "x"} → 201 id A, Idempotent-Replayed: true;
       one process_instance row; its variables are {amount: 1} */
}
[Fact] public async Task Key_reused_on_another_target_is_422() { /* key k on start p, then cancel of A with key k (as Admin) → 422 idempotency-key-reused */ }
[Theory] [InlineData("")] [InlineData(/* 129 × 'k' */ "")]
public async Task Unusable_key_is_400(string key) { /* 400 invalid-input */ }
[Theory]
[InlineData("""{"variables":{"a":1,"a":2}}""", "invalid-request")]   // AllowDuplicateProperties = false
[InlineData("""{"variables":{"s":"\u0000"}}""", "invalid-variables")]
[InlineData("""{"variables":[1]}""", "invalid-request")]
[InlineData(/* variables nested 40 deep */ "", "invalid-request")]
public async Task Unusable_variables_are_400_and_store_nothing(string body, string code) { /* 400 code; process_instance 0 rows */ }   // Review Focus 4
[Fact] public async Task Start_of_an_unknown_process_is_404() { /* definition-not-found */ }
[Fact] public async Task Start_of_a_timer_only_process_is_422() { /* TimerStart(...) → unknown-start-event */ }
[Fact] public async Task Cancel_ends_the_instance_and_a_second_cancel_is_409() {
    /* Admin: cancel {reason "customer withdrew"} → 200; GET → Cancelled, endedAt; again → 409 instance-not-active */
}
[Theory] [InlineData("""{}""")] [InlineData(/* reason of 1001 chars */ "")]
public async Task Cancel_needs_a_reason_within_the_cap(string body) { /* 400 invalid-request with errors.reason (built-in validation) */ }
[Fact] public async Task Json_body_over_the_limit_is_413() { /* Settings Api:MaxRequestBodyBytes 4096; start with an 8 KB body over Kestrel → 413 request-too-large; nothing stored */ }
[Fact] public async Task Patch_merges_top_level_variables() { /* start {a:1,b:1}; PATCH {b:2} → 200; GET variables {a:1,b:2} */ }
[Fact] public async Task Patch_that_outgrows_the_state_cap_is_422() { /* PATCH {big: 300 000 chars} → 422 state-too-large */ }
[Theory] [InlineData("GET", "")] [InlineData("POST", "/cancel")] [InlineData("PATCH", "/variables")]
public async Task Unknown_instance_is_404(string method, string suffix) { /* instance-not-found (Admin) */ }
[Fact] public async Task History_is_paged() {
    /* UserTask process, complete as engine, dispatch through Api.Services.GetRequiredService<OutboxDispatcher>();
       GET history?pageSize=2 → 2 items + nextPage; follow to the end; concatenated kinds == HistoryStore.ReadAsync kinds */
}
[Theory] [InlineData("?page=not-a-token")] [InlineData("?pageSize=0")] [InlineData("?pageSize=201")]
public async Task Bad_paging_is_400(string query) { }
[Fact] public async Task Other_tenant_cannot_see_or_change_the_instance() { /* a tenant t2 Admin token: GET → 404, cancel → 404; the t1 instance is unchanged */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~InstanceQueries|FullyQualifiedName~HistoryPaging|FullyQualifiedName~Api.Instance"` → FAIL.
- [ ] **Step 3:** Implement the persistence pieces (move `FindAsync`'s SQL into `InstanceSql.Find` without changing its result), the API helpers, the endpoints and the doc section; register `InstanceQueries` in `AddEngineApi`.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → all PASS (including Plan 2's `InstanceStoreTests` and `HistoryTests` unchanged).
- [ ] **Step 5:** Commit: `feat(api): instance endpoints with idempotency keys and keyset paging`

**Review focus:** the key is passed through, never interpreted, by the API; a replay is byte-for-byte the first response plus the header; `JsonNode.Parse` is the only way variables enter the engine; one SQL text per query (no first-page variant); `Unchanged`/`JobGone` cannot appear (types).

---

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

## Plan author's decisions

Decisions where the spec, the roadmap and the earlier rulings are silent. Each can be revisited in a later plan; its cost is beside it. K1–K42 are Plan 2's.

**Scope and task order**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K43 | 8 tasks: a new first task for the runtime hand-over, then the roadmap's 7 | The hand-over changes `Engine.Runtime`, not the API; reviewed on its own, and every later task builds on the narrowed surface | None |
| K44 | Error → HTTP mapping moves from roadmap task 6 to Task 3; Task 7 is incidents + OpenAPI | Tasks 4–6 need the mapping to test their errors; one table before its first user | None |
| K45 | API and host tests live in `Engine.Integration.Tests` (`Api/`, `Host/`), not a new project | One `PostgresFixture`, one container, one Docker API negotiation, `LayeringTests` already there; spec 5.1 names this project for real-PostgreSQL tests. A second project would duplicate the fixture or link it | The test project grows; a split later is mechanical |
| K46 | `Engine.Api` is a library, `Engine.Host` the only executable; `EngineHostBuilder.Build(args, configure)` is the hook for a deployment's service-task handlers | The host ships no handlers (spec: they are the deployment's); the API stays testable without a host of its own | A deployment writes a 3-line `Program` |
| K47 | Packages: the three ASP.NET Core 10.0.15 packages and OpenTelemetry 1.20.1; nothing else | Current 10.0 patch; OpenTelemetry 1.21.0 would pull `System.Diagnostics.DiagnosticSource` 11.0.0; built-in OpenAPI and native ASP.NET Core / Npgsql telemetry make more packages unnecessary | An OpenTelemetry bump once 11.x dependencies are acceptable |

**Runtime surface (Plan 2 hand-over)**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K48 | Public `CommandStatus` is `{Applied, Duplicate}`; `Unchanged`/`JobGone` move to internal `CommandOutcome` | M13: no client call can get them; the API's switch is then exhaustive | 12 test lines |
| K49 | Orchestration classes become internal; a test pins the exact exported-type list | M13, "before a second consumer appears" — the API is that consumer | A host needing one of them asks for it explicitly |
| K50 | New `EngineErrorCode.IdempotencyKeyReused` (→ 422) instead of `InvalidInput` | A distinct client mistake deserves a stable code; the IETF Idempotency-Key draft answers key reuse with 422 | One enum member |
| K51 | M9 in the runtime: unstorable tenant → `InvalidInput`, unstorable definition key → `DefinitionNotFound` | Defense in depth behind the edge checks; no caller text ever becomes a `PostgresException` | None |
| K52 | `OptionChecks` and `StorableText.IsStorable` become public | One validation style and one storability rule for runtime, API and host | Two more public types |
| K53 | `EngineOptions.MaxPoolSize` (null = connection string's) and `MaxAutoPrepare` (64), validated on start | Recommendation 6 of the Plan 2 review: pool per role, auto-prepare for constant SQL | Prepared statements cost server memory per connection |

**Host**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K54 | `Host:Roles` = comma list of `api`, `worker`; default both; every role migrates and serves health | One setting, readable in any orchestrator; a worker-only node still needs probes | None |
| K55 | Pool default: 32 per api role + `MaxConcurrency + TimerConcurrency + 4` per worker role; documented cluster formula; a start-up warning when one node alone exceeds the server | The cluster sum cannot be checked from one node, the single-node bound can | A wrong guess is a log line, not an outage |
| K56 | `Host:ShutdownTimeout` default 30 s, validated ≥ `ShutdownGrace` + 5 s | Handlers get `ShutdownGrace` (P19); the rest is for Kestrel to drain and for the last commits | A longer stop on a busy node |
| K57 | `/health/live` (no checks), `/health/ready` (database + started), `/health` (all, JSON); all anonymous | Job and outbox lag are cluster-wide: in readiness, a slow worker fleet would take every API node out of the load balancer | Lag is visible only on `/health` and metrics |
| K58 | OpenTelemetry only when `Telemetry:OtlpEndpoint` is set; OTLP/gRPC | No exporter failing in the background on nodes without a collector | One setting to turn it on |

**Authentication and authorization**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K59 | Claims `sub`, `tenant`, `roles`, `groups`, names configurable; `MapInboundClaims = false` | Raw OIDC claim names, as issued; identity providers differ (Keycloak needs a mapper for flat `roles`) | Configuration per provider |
| K60 | No tenant claim → `"default"` unless `RequireTenantClaim`; tenant `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`; user and groups storable, ≤ 256 | Spec 5.4's single-tenant default; a malformed claim is a token problem (403), never a silent default | A tenant naming scheme outside the pattern is refused |
| K61 | Matrix: start and read instances = admin + service; definitions = admin + deployer + service; cancel, variables, incidents = admin; tasks = any caller | Spec 5.9 literally: normal users are not given starts; service clients "start and read" | A user-initiated start needs a policy change |
| K62 | Service clients are recognized by the role `engine-service` | Client-credentials tokens carry app roles in every common provider; no guessing from missing claims | One role to assign per client |
| K63 | `GET /me` returns the resolved caller | Lets clients and the modeler (Plan 4) check a token's mapping; gives Task 3 a real endpoint to test | One small endpoint |

**Errors and edge**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K64 | Problem `type` = `urn:bpmn-engine:error:{code}`, extensions `code` and `traceId`; 5xx without `detail`; 4xx `detail` = the engine's message | Stable machine-readable codes; engine messages hold only the caller's own values; nothing internal leaves on a 500 | None |
| K65 | `TooManyConflicts` 409 + `Retry-After: 1`; transient database failure 503 + `Retry-After: 5`; `StateTooLarge`, `UnknownStartEvent`, key reuse 422; `InvalidVariables` 400 | 409 is what happened (contention; nothing stored, safe to resend); 503 only for the database itself | Client retry rules |
| K66 | One counter `engine.api.problems` (tags `status`, `code`), written only in `ProblemShaping.Customize` | Every problem passes `IProblemDetailsService`, so one place counts all of them (M8 second half) | None |
| K67 | Body limits are Kestrel's: a global 1 MiB, and 4 MiB for the deployment through `BodyLimit` endpoint metadata; no middleware of the API's own | Tests run on Kestrel (K84), so the server's own enforcement is what is tested, chunked bodies included | A fallback middleware if routing ignores the metadata |
| K68 | JSON: unknown and duplicate members refused (`AllowDuplicateProperties = false`, .NET 10), `MaxDepth = MaxVariableDepth + 2`; variables bound as `JsonElement` and re-parsed with `JsonNode.Parse` | A client `instanceId` is a 400, not silently dropped; a duplicate key has no meaning to guess at; CONTRACT 9 | One extra parse of small JSON; a duplicate key is `invalid-request`, not the core's `invalid-variables` |
| K69 | Caps: business key 256, reason 1000, names 256, declared as validation attributes | `text` has no limit, history and logs carry these values | A longer business key is refused |

**Endpoints**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K70 | Deployment: multipart part `file`, read by hand, strict UTF-8/UTF-16 with BOM; 201 new / 200 same; errors 422 with the full list | Spec 5.9 "multipart XML"; no `IFormFile` binding means no antiforgery for a bearer API | None |
| K71 | Commands answer 200 `{instanceId}` (start 201 + `Location`); a replay is the same answer + `Idempotent-Replayed: true` | Plan 2 review recommendation 5: a duplicate returns the first result's body | None |
| K72 | `GET /process-instances/{id}` carries variables (active only) and the definition key and version; one `InstanceSql.Find` text for both readers | Variables are what a service client reads; the lookup is not written twice | Up to 256 KB of variables per read |
| K73 | `GET /process-instances/{id}/history` is included (spec 5.4), paged | Spec 5.4 names it; `ReadAsync` returned everything | None |
| K74 | Keyset paging; the spec's `page` parameter carries an opaque token; `pageSize` 50 default, 200 max | Offsets degrade with depth and skip rows under churn; keeping the spec's parameter name | Clients cannot jump to page N |
| K75 | `GET /tasks`: exactly one of `assignee` / `candidateGroup`; non-admins only their own id and groups; group listings include assigned tasks | Each maps to one index; spec 5.9's visibility rule | A combined inbox is two calls |
| K76 | Claim: one guarded `UPDATE`; a follow-up read only classifies a refusal; re-claim by the holder succeeds; no history row, no unclaim | No race; a claim has no instance version to order a history row by, and the completion records `completedBy` (K26) | Who claimed when is not in history |
| K77 | A user's completion = guarded claim, then complete; `NotFound` defers to the engine; a claim survives a refused completion | Spec 5.9 "completing an unassigned task claims it"; a keyed retry after success must replay (Review Focus 1) | The leftover claim must be released by an admin completing or by the same user |
| K78 | No new index for candidate-group queries in this plan | The GIN index exists; its missing `tenant_id` column and the sort cost are load-test questions (Plan 5) | A migration in Plan 5 |
| K79 | `GET /incidents` is unfiltered, oldest first | The `incident_created` index serves exactly that; no filter in the spec | A filter later is additive |
| K80 | Built-in OpenAPI at `/openapi/v1.json`, anonymous; no route prefix or version segment | The spec's paths as written; the document reveals nothing a token does not | A future `/v2` needs a prefix decision |
| K81 | No `Idempotency-Key` on deployments and claims | Both are idempotent by themselves (hash dedup; re-claim by the holder succeeds) | None |

**.NET 10**

| # | Decision | Reason | Cost if wrong |
|---|---|---|---|
| K82 | Task 0, `build: retarget to net10.0` (P20), is the controller's, done before Task 1 and checked only by the controller's own build and test run | A mechanical retarget; every later task assumes it | None |
| K83 | Request checks use ASP.NET Core 10's built-in minimal API validation (`AddValidation()`, DataAnnotations, one `[Storable]` attribute) instead of a hand-written `EdgeChecks` helper | Removes per-endpoint check code; failures already come through `IProblemDetailsService` in the shared problem shape | If the validation generator misses an endpoint in the library project, its test fails and that rule is checked by hand |
| K84 | API tests run the host on real Kestrel through `WebApplicationFactory.UseKestrel` (new in .NET 10) | Body limits and path rules are the server's, not TestServer's; the API needs no limit middleware of its own (K67) | Tests open loopback ports |

## Spec conflicts and gaps found

- **§5.1 dependency direction** says `Api/Runtime → Core`. The API must also reference `Engine.Runtime` (`IProcessEngine`) and `Engine.Persistence` (the read-side stores the hand-over puts there). Same kind of deviation as Plan 2's K4; the layering test keeps SQL out of the API.
- **§5.9 `page=`** suggests numbered pages; keyset paging (required) keeps the parameter name with an opaque token (K74).
- **§5.9 roles** give normal users no way to start a process; taken literally (K61), noted for the user.
- **§5.4 vs §5.9:** `GET /process-instances/{id}/history` appears only in §5.4; included (K73).
- **§5.10** lists job lag and outbox backlog as health checks; they stay on `/health`, not in readiness (K57).
- **§3 .NET 10:** resolved by P20 — the solution is retargeted to `net10.0` (Task 0, K82) before this plan starts.
