# Task 2 report: the host

**Status:** DONE · **Commit:** `7414a9a53835419c749b9911a8824d5b3aa961d6` `feat(host): engine host with roles, validated options, pool sizing, health and telemetry` (on `claude/bpmn-project-review-4debd3`, from `e84468c`; only `src/`, `tests/`, `docs/operations/`, `Directory.Packages.props`, `BpmnEngine.slnx`). Message checked with `git log -1 --format=%B`: exactly the requested text.

## What changed

### `src/Engine.Persistence`
- `ConnectionLimits.cs` (new): `sealed record ConnectionLimits(MaxConnections, ReservedConnections)` with `Available`.
- `DatabaseProbe.GetConnectionLimitsAsync` runs the brief's SQL (`current_setting('reserved_connections', true)` is NULL before PostgreSQL 16).

### `src/Engine.Api` (skeleton)
- `Engine.Api.csproj` (`Microsoft.NET.Sdk` + `FrameworkReference Microsoft.AspNetCore.App`, refs Core/Persistence/Runtime, IVT tests), `ApiOptions` (defaults and `Validated()` as in the brief), `EngineApiExtensions` (`AddEngineApi` = `AddValidatedOptions<ApiOptions>`; `UseEngineApi` adds nothing yet; `MapEngineApi` = `MapGroup("")`).

### `src/Engine.Host`
- `Engine.Host.csproj` (`Sdk.Web`, the two OpenTelemetry packages, refs Api and Runtime, IVT tests), `appsettings.json`, `Program.cs`.
- `HostRoles`, `EngineHostOptions` (`ParseRoles`, `Validated`, `CoversShutdownOf`), `TelemetryOptions`, `PoolSizing` (formula verbatim in the XML doc), `PoolBudgetCheck`, `StartedHealthCheck`, `HealthEndpoints`, `Log` (ids 2001 `PoolExceedsServer`, 2002 `PoolBudgetUnchecked`).
- `HostConfiguration`: `BindAll` (the one table), `Read<T>` (options before the container exists), `AddHostChecks` (the host's rules).
- `EngineHostBuilder.Build`: order exactly as the brief.

### `docs/operations/engine-host.md`
Roles, Configuration (binding table with defaults), Connection pool (formula verbatim), Shutdown, Health endpoints, Telemetry.

### Tests
- New: `Host/HostTests.cs` (34 cases), `Host/ShutdownTests.cs` (1), `Persistence/DatabaseProbeTests.cs` (1), `Api/Infrastructure/{EngineApiFactory,ApiTest}.cs`.
- `Runtime/LayeringTests.cs`: one helper `AssertNoDirectDatabaseAccess(project, allowed)` (`using Npgsql`, `using Dapper`, `PostgresException`, `_pkey`) used for Runtime (allowed: host wiring file), Api and Host (none); `Api_and_host_reference_no_database_package` (Theory, two cases) reads the csproj `PackageReference`s.
- `Runtime/HostingTests.cs`, one line: `Host.CreateApplicationBuilder()` became `Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder()`. The new namespace `Engine.Integration.Tests.Host` (the brief's folder, and the `-namespace` filter of the controller note) shadows the `Host` class for every test class under `Engine.Integration.Tests.*`.

## Rulings and notes
- **G2.** `Connection_limits_are_read` reads `SHOW max_connections`, `SHOW superuser_reserved_connections` and `pg_settings.reserved_connections` (not the probe's own `current_setting` query) and compares. `Pool_larger_than_the_server_allows_is_logged` uses the probed `Available + 1`. No test assumes the container's settings.
- **G21.** The test project declares no `Program` and no top-level statements. `EngineApiFactory : WebApplicationFactory<Program>`. The build had no CS0436.
- **G8.** Mode: `ENGINE_TEST_POSTGRES` (local server, PostgreSQL 18), `-maxThreads 3`. `EngineApiFactory` keeps `Engine:MaxPoolSize` 8. The test filters are `-namespace "Engine.Integration.Tests.Host"` and `-class "*.X"`, each in its own run: the executable ANDs several filters (a combined `-namespace` plus `-class` run found 0 tests).
- **Q0–Q7.** Q6 untouched (no SQL outside Persistence; the new SQL is in `DatabaseProbe`). Q7: both suites green below.
- **Controller note, shutdown args.** `"--Engine:ConnectionString=" + Database.ConnectionString` as one element.
- **K54–K58.** As written. `Telemetry` registers only when `OtlpEndpoint` is set and absolute; a relative one is refused at start by `TelemetryOptions.Validated` (test row `/relative`).

## Deviation to confirm
`ShutdownTests` does **not** assert `locked_by` NULL, as the brief says. The executor's release (`JobStore.ReleaseAsync`, M4) keeps `locked_by` and sets `locked_until` to now; the existing `JobExecutorTests.Shutdown_gives_the_lease_back` asserts exactly that (`LockedBy == WorkerId`, `LockedUntil == T0`). My first run, with the brief's assertion, failed on it (Expected 0, Actual 1). The test now reads the job row: before stop `locked_until > clock_timestamp()` (leased); after `StopAsync` (inside `ShutdownTimeout`) `locked_until <= clock_timestamp()`, `retries` 3 and `attempts` 0 (given back, free to be taken, no attempt counted). It reads the row, not a log. The runtime is unchanged.

## RED evidence (Step 2)
The tests were written first. `dotnet build tests/Engine.Integration.Tests -warnaserror` before any source existed:
```
EngineApiFactory.cs(13,40): error CS0246: The type or namespace name 'WebApplicationFactory<>' could not be found
EngineApiFactory.cs(13,62): error CS0246: ... 'Program' could not be found
EngineApiFactory.cs(2,28):  error CS0234: ... 'Hosting' does not exist in the namespace 'Microsoft.AspNetCore'
HostTests.cs(4,14):         error CS0234: ... 'Host' does not exist in the namespace 'Engine'
HostTests.cs(16,7):         error CS0246: ... 'OpenTelemetry' could not be found
ShutdownTests.cs(2,14):     error CS0234: ... 'Host' does not exist in the namespace 'Engine'
```
Compile-level RED only, as the brief expects ("projects do not exist"). Behavioural RED: the one failure of the first green-phase run (the `locked_by` assertion above) was a wrong expectation, not a missing feature. I did not run the other new behavioural tests against deliberately broken code.

## Verification
| Step | Command | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | 916 passed, 0 failed |
| Integration (full) | `ENGINE_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Username=postgres;Database=postgres;Options='-c synchronous_commit=off'" tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` | Total 449, Errors 0, Failed 0, Skipped 0 (244 s; process exited) |

Mode: `ENGINE_TEST_POSTGRES`, `-maxThreads 3`. Baseline was 409 after Task 1, so 40 new cases (the brief's "410 + new" counts 410 from its own baseline; mine was 409).

## `[SuppressMessage]`
Two, both CA1515, narrow, with justification:
- `Program` (`src/Engine.Host/Program.cs`): `WebApplicationFactory<TEntryPoint>` needs the entry point's type public.
- `EngineHostBuilder` (`src/Engine.Host/EngineHostBuilder.cs`): the brief's signature is `public static class`; the entry point and the test project call it. (It could be `internal` with the IVT, but the brief's interface says public.)

## Notes and doubts
- **Health check names.** `HealthEndpoints` holds the literal `"engine-database"` (the runtime names it in `AddEngineChecks`, with no public constant). `engine-started` is a constant on `StartedHealthCheck`. A public constant in the runtime would change the surface that `SurfaceTests` guards, so I left it.
- **Host option validation** is two registrations on `EngineHostOptions`: `AddValidatedOptions` (roles, positive timeout) and an `OptionsBuilder.Validate<IOptions<JobExecutorOptions>>` for the grace rule (message has no values, only the rule). The connection-string rule is an `OptionsBuilder.Validate` on `EngineOptions`.
- **Host:Roles at build.** An unknown role throws `ArgumentException` while the host is built (test `Unknown_roles_stop_the_host_before_it_is_built`); it is not an `OptionsValidationException`, so it is outside the "every options class" theory.
- **Extra tests of mine** (not in the brief): `Pool_size_follows_the_job_concurrency`, `Without_a_configured_pool_size_the_roles_decide`, `A_pool_that_fits_the_server_is_not_logged`, `Unknown_roles_stop_the_host_before_it_is_built`, extra theory rows (`Host:Roles` not included; `Telemetry:OtlpEndpoint` `/relative`).
- **Engine:ConnectionString rule vs the runtime's.** `CreateDataSource` still throws `InvalidOperationException` for a blank string when a host registers no data source; the host's rule fires first (`ValidateOnStart`), as the `Engine:ConnectionString` row of the theory shows.
- `Task.Delay(Timeout.Infinite, ct)` in `ShutdownTests` is the handler's behaviour from the brief, not a wait.
- Two long bash heredocs failed to parse in this environment (nothing was written); I used the file tools for those files.

## Fix round

**Commit:** see `git log -1` (fix(host): Task 2 review follow-ups); src/ and tests/ only.
- `HealthEndpoints.Map` throws InvalidOperationException at build if `engine-database` or `engine-started` is not registered. New test `Ready_fails_when_the_database_check_fails_but_live_stays_healthy` (unreachable DatabaseProbe via the factory services hook through the real `engine-database` check): ready 503, live 200.
- `EngineHostOptions.Roles` is `string?`; null gives the ArgumentException naming Host:Roles; `null` row added to `Unknown_roles_are_refused`.
- Verification: build -warnaserror 0 warnings; Core 916; integration full run (ENGINE_TEST_POSTGRES, -maxThreads 3): Total 451, Failed 0, Errors 0.
