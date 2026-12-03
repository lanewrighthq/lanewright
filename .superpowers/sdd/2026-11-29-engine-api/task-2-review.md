# Task 2 review (Sonnet / medium) — e84468c..7414a9a

**Task quality: Approved.** Critical: none. Important: none.

## Spec compliance: ✅
- Every file on the brief's checklist is in the diff; nothing contradicts G2, G8 or the review focus.
- Roles decide what runs (`EngineHostBuilder.cs:381-390`); `Api_only_host_runs_no_worker_loops` checks hosted-service types for both roles.
- `Build` order as in the brief. All 9 binding-table rows in `HostConfiguration.BindAll`; every options class validated on start (runtime's own, `ApiOptions` in `AddEngineApi` for the api role, `EngineHostOptions`/`TelemetryOptions` via `AddHostChecks`); the host's two extra rules present. The theory covers 11 keys (brief: 10).
- Pool default matches the formula (`PoolSizing.cs:739-741`; 32 / 24 / 56); formula verbatim in `docs/operations/engine-host.md:138-148` and the `PoolSizing` XML doc.
- No Npgsql/Dapper in Api or Host; `LayeringTests` checks sources and csproj through one helper.
- G2 applied (`SHOW`/`pg_settings`; `Available + 1`); G21 holds (no `Program` in the test project); no secret in `appsettings.json`; health JSON has status and description only.
- ⚠️ Build and suites not re-run (as instructed).

## Implementer's open points
1. Shutdown deviation **accepted**: `JobStore.cs:59` `ReleaseSql` only moves `locked_until`; `locked_by = NULL` is only on the failure/retry path (`:63`). The test proves the give-back from the job row (lease live before stop, `locked_until <= clock_timestamp()` after, retries 3, attempts 0).
2. Fully qualified `Host.CreateApplicationBuilder()`: fine (namespace shadowing).
3. Two CA1515 suppressions: narrow and justified (`Program.cs`, `EngineHostBuilder.cs`).
4. Compile-level RED: acceptable (the projects did not exist).
5. `"engine-database"` literal: acceptable (tags would change the runtime's registration), but see Minor 1.

## Minor
1. `HealthEndpoints.cs:510,512`: if the runtime renames `engine-database`, `/health/ready` silently stops checking the database and stays 200; no test pins it.
2. `EngineHostOptions.cs:465`: `Roles = null` in code gives `NullReferenceException` instead of the `ArgumentException` naming `Host:Roles`.
3. Fully qualified `Stopwatch`, `JsonObject`, `CultureInfo`, `IOptions` in tests; style.
4. `ShutdownTests.cs:1337`: where retries 3 comes from is implicit.

## Controller decision
Minor 1 is a silent fallback (owner rule: no silent fallbacks) → fixed with a test that fails `/health/ready` through the database check; Minor 2 is a one-line fix. Both go to the implementer as one fix commit; Minors 3–4 left (style). The fix is small, so the controller checks its diff itself (as P19).
