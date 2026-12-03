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

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q7). The ones that change this task's text, in full:

**G2 — Task 2, against `3d4bf9f`: `Connection_limits_are_read` assumes the container's `max_connections` 500.**
- Evidence: `/* MaxConnections 500 (fixture), ReservedConnections ≥ 3 */` (plan:404). `Pool_larger_than_the_server_allows_is_logged` says "Engine:MaxPoolSize 600 vs max_connections 500" (plan:389).
- Since `3d4bf9f`, `PostgresFixture` uses the server that `ENGINE_TEST_POSTGRES` names (PostgresFixture.cs:23), and on this machine that is the only way to run the suite (no Docker). This server has `max_connections=100`, so the first test fails here. The second passes only because 600 > 100, and it would fail on a server allowing more than 600.
*Ruling:* "`Connection_limits_are_read` compares with the server itself: `MaxConnections == (int)SHOW max_connections` and `ReservedConnections == superuser_reserved_connections + coalesce(reserved_connections, 0)`, both read in the test. `Pool_larger_than_the_server_allows_is_logged` sets `Engine:MaxPoolSize` to the probed `Available + 1`. No API or host test assumes the container's settings."
*If wrong:* none.


**G21 — Tasks 2 and 8: CS0436 (two `Program` types). Not reproduced; a guard rule.**
- The plan's layout builds clean (probe): xunit.v3 4.0.3 generates `XunitAutoGeneratedEntryPoint`, and `Microsoft.NET.Test.Sdk` generates no `Program` in an xunit.v3 project.
- The conflict appears only if the test project itself declares a `Program` (a class, or top-level statements).
*Ruling:* "`Engine.Integration.Tests` declares no type named `Program` and uses no top-level statements. `EngineApiFactory : WebApplicationFactory<Program>` stays as specified. (`EngineHostBuilder` cannot replace `Program` as the type argument: a static class is not a valid type argument, CS0718.)"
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

- **Task 1 is done** (`0066445`, `e84468c`): `OptionChecks` and `StorableText.IsStorable` are public; `EngineOptions.MaxPoolSize` and `EngineOptions.MaxAutoPrepare` are both `int?` (G17: null keeps the connection string's value, else 64). `ProcessEngine`, `CommandProcessor`, `CommandRequest` and the worker classes are internal; tests reach them through `InternalsVisibleTo`. `SurfaceTests.Runtime_exports_only_the_client_surface` must stay green.
- **Test commands:** every `dotnet test … --filter …` step in this task runs as G8 says. Step 2's filter becomes `-namespace "Engine.Integration.Tests.Host" -class "*.LayeringTests" -class "*.DatabaseProbeTests"`.
- **ShutdownTests:** pass the test database's `ConnectionString` as one element of `args` (`"--Engine:ConnectionString=" + database.ConnectionString`); with `ENGINE_TEST_POSTGRES` it holds `Options='-c synchronous_commit=off'`, which is fine as a single array element.
- **Packages** restore through the repo's `nuget.config` (nuget.org only).
