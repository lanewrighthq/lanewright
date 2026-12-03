# Plan 3 final fix round review (Opus / medium) — 7122778..c51d337

**Verdict: fix first.** Critical: none. Important: 2. Evidence by decompiling Serilog 10.0.0, Npgsql 10.0.4, ASP.NET Core 10.0.15 and from the Windows Event Log; no tests run.

Closed correctly: I1 (the probe test bounds the total error size below 50k characters), I2 (`Unchanged` → `Applied`, `JobGone` still throws), the test follow-ups (`ApiErrors` swap only replaces literals; one `HostSettings` source), the docs (M6, M7, M8, Q10, Q11 match the code), M4 dropped, the Development endpoint cleared for every test host.

## Important
1. `src/Engine.Host/EngineHostBuilder.cs:95-98`: `AddSerilog(writeToProviders: true)` replaces `ILoggerFactory` and forwards every event to each provider through `LoggerProviderCollectionSink`, bypassing the `Logging` filter rules. On Windows the default `EventLogLoggerProvider` loses its Warning filter: Information entries, and exception text, now reach the Application Event Log (seen today 13:37, `Microsoft.Hosting.Lifetime` from `src\Engine.Host`). Breaks Q9's "protect the log like a secret store".
2. `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs:134` + `EngineHostBuilder.cs:121`: the exported `Npgsql` meter tags every pool metric with `db.client.connection.pool.name` = `DataSource.Name` = the connection string without its password (the text `SpanTagRedactor` removes from spans). `TelemetryTests` checks no metrics.

## Open points judged
1. Serilog.AspNetCore 10.0.0: agreed.
2. Log path relative to the working directory: anchor a relative path to `AppContext.BaseDirectory` in code (a fixed rule, not a fallback); today a Windows service writes to `System32` or loses every entry silently (`SelfLog` only).
3. M7: a layering-clean fix exists — the runtime's `CreateDataSource` already reads `ShouldSerialize` for Max Auto Prepare; when `Maximum Pool Size` is in the string and `MaxPoolSize` is set, fail at start with "use `Engine:MaxPoolSize`".
4. Redactor: correct for spans; `db.query.text` holds constant parameterized SQL only; gap is Important 2; Npgsql's `SetException` puts `exception.message` and stack on spans (Q9's accepted risk) — the Telemetry docs should say so.
5. `preserveStaticLogger: true` right for now; goes away with Important 1's fix.
6. M9, D1–D5, M13 leftovers not done: D1 worth scheduling; M13 and M9 trivial.

## Minor
- `DeploymentEndpoints.cs:58-63`: a client can cause `IOException` too (truncated body "Unexpected end of Stream", over-long line "Buffer limit exceeded"); the warning text points only at the temp directory.
- `DeploymentEndpoints.cs:23`: category literal → `loggers.CreateLogger(typeof(DeploymentEndpoints))`.
- `CommandProcessor.cs:34`: the doc says `Unchanged` comes only from a stale job or timer; an empty patch also gives it (a keyed empty patch stores no key: its replay is Applied, not Duplicate).
- I1: reference values (`sourceRef`, `targetRef`, `default`, `attachedToRef`) still echoed unbounded; linear in document size; the CONTRACT note should say so.
- Tests stop log files with `Serilog:WriteTo:0:Args:restrictedToMinimumLevel=Fatal` (index-dependent, Fatal still written); `A_test_host_writes_no_log_file` checks `logs` under the working directory (false failure if one exists).
- Docs (Logging): the Console provider still gets every entry with exception text; the docs list only the file.

## Controller decision (one more fix commit series, same implementer; then a narrow re-review, Sonnet / low, and a full run)
- Important 1: Serilog as one `ILoggerProvider` (`builder.Logging.AddSerilog(logger, dispose: true)` or a `SerilogLoggerProvider`), filters kept, `preserveStaticLogger` gone; a test that an Information entry below a provider's filter is not forwarded (or that providers keep their filters).
- Important 2: fixed data source name in the runtime (`NpgsqlDataSourceBuilder.Name = "engine"`, a named constant); a metric assertion in `TelemetryTests` (no connection-string text in any exported tag); the redactor stays as a safety net.
- Open point 2: anchor a relative log path to `AppContext.BaseDirectory` in code; test it.
- Open point 3: M7 as a start error from the runtime; test it; docs updated.
- Open point 4: the Telemetry docs say spans can carry exception text (Q9).
- Minors: all six.
- Open point 6: D1 (one `/process-definitions` route and `version` constant) and M13's two `src/` lines in the same round; M9's OpenAPI sentence too. D2–D5 left for later (reported).
- The Windows Event Log already holds Information entries from earlier runs: reported to the owner, not cleared by the controller.

## SigNoz smoke check (Sonnet / medium, real local SigNoz)
- All three signals arrive (service `bpmn-engine-smoke`): 1003 spans (`postgresql` ~1000 from the worker loops' polling, `Microsoft.AspNetCore.Hosting.HttpRequestIn` 31 with no attributes, `CONNECT …` 5); 4 log records (Lifetime lines); ~70 metric names (hosting, Kestrel, authn/authz, `dotnet.*`, `db.client.*`, engine's own).
- Privacy: no token, user id, `Password`, `Username=` or `Host=` in spans or logs. Metrics: 35 series carry `db.client.connection.pool.name` = the connection string without the password (confirms Important 2).
- `appsettings.Development.json`'s `http://localhost:4317` hangs on this machine: `localhost` → `::1`, the Docker port listens on IPv4 only (SYN_SENT); `127.0.0.1:4317` works.
- The Serilog file landed in `src/Engine.Host/logs/` (`dotnet run` uses the project folder as the working directory; gitignored); the controller removed that smoke file.

## Controller decision, added
- Development endpoint `http://127.0.0.1:4317` (and the docs).
- Request spans: add `OpenTelemetry.Instrumentation.AspNetCore` (the owner asked for OpenTelemetry; the built-in span has no route, method or status, so SigNoz cannot show the API), version in the existing OpenTelemetry family, central. Query values redacted (its default; test that `url.query` holds no value), no request/response headers recorded, `/health/*` filtered out of traces (metrics still count them).
- DB spans: only inside a parent activity (an API request or an engine command), so the worker loops' idle polling makes no root spans (~1000 per 2 minutes idle); Npgsql's tracing filter in the runtime where the data source is built. Metrics unchanged.


## Second fix series re-review (Sonnet / medium) — c51d337..0d50b04

**Verdict: Ready to push.** Read-only review of the diff and the code; I did not run tests (the report says 951 / 951).

1. ✅ Serilog is one provider: `EngineHostBuilder.cs:102-125` (factory `AddSingleton<ILoggerProvider>`, `dispose: true`, `MinimumLevel.Verbose()`, no `writeToProviders`, no static `Log.Logger`); levels back in `appsettings.json` `Logging`; file sink only if `LogFile:Path` is set (`LogFileOptions.cs`, bound `HostConfiguration.cs:34`, validated `:60`, in the docs table); relative path anchored by `FileIn(AppContext.BaseDirectory)`; template has `{Exception}` (`:45`). Tests: `LogFileTests` (filters for file and recorder, anchoring theory, empty path, relative path).
2. ✅ `DataSourceName = "engine"` (`EngineServiceCollectionExtensions.cs:33,148`); `TelemetryTests` checks metric tags; the redactor stays.
3. ✅ M7: check `EngineServiceCollectionExtensions.cs:126-134` runs only inside `if (options.MaxPoolSize is …)`, so one key alone never fires; Max Auto Prepare branch unchanged. Tested (`HostingTests` theory, `HostTests`); docs updated.
4. ✅ `AddAspNetCoreInstrumentation` with `/health` filter (`EngineHostBuilder.cs:150-155`), bare `Microsoft.AspNetCore` source gone (`:49`); Npgsql command and batch filters (`Activity.Current is not null`, `:152-154`); tests for request span, probes, idle worker. `CONNECT` spans: acceptable (bounded by pool size and connection lifetime, not by polling). See Minor 1.
5. ✅ Minors: upload text and `typeof(DeploymentEndpoints)`, D1 (`DefinitionEndpoints.PathPrefix/VersionName/LocationOf`), M13, M9 `CodesNote`, `CommandProcessor` doc, CONTRACT note, docs on exception text in spans and the Console provider.

**Critical:** none.
**Important:** none.
**Minor:**
1. `EngineServiceCollectionExtensions.cs:152`: Npgsql 10 has `EnablePhysicalOpenTracing(false)` if the `CONNECT` root spans ever get noisy; also say in `docs/operations/engine-host.md` (Telemetry) that `CONNECT` spans remain.
2. `TelemetryTests.cs:62`: the query check passes vacuously if no `url.query` tag exists; it does not prove the value is redacted (the code relies on the library default).
3. `docs/operations/engine-host.md:191`: no blank line before `## Telemetry`.
4. `EngineHostBuilder.cs:107-122`: an unwritable log path gives no error and no file (Serilog's file sink fails into SelfLog; I did not test it). Not new in this series.
5. No test that a pool size in the connection string alone (option null) is kept; behaviour is unchanged, so low risk.

## SigNoz re-check (Sonnet / medium, service bpmn-engine-smoke2, HEAD 0d50b04)
- The Development file's `http://127.0.0.1:4317` works without an override. Traces: `GET /openapi/v1.json` (Server; `http.request.method`, `http.route`, `http.response.status_code`, `url.path`, `url.scheme`, `server.*`), `GET` for the 401 probes (no `http.route`: `/process-definitions` matches no endpoint — the probe's path, not a defect), 5 `CONNECT` (pool-bounded), 0 `/health` spans, 0 idle `postgresql` command spans.
- Logs: the startup entries. Metrics: 61 names (hosting, Kestrel, authn/authz, `dotnet.*`, `db.client.*`, engine's own).
- Privacy: no hit for the token, the user id, `Password`, `Username=`, `Host=`, `Maximum Pool Size` in spans, logs, attributes, resources, scopes or metric labels; `db.client.connection.pool.name` = `engine`; `url.query` = `?page=Redacted&assignee=Redacted`.
- Serilog file under `src/Engine.Host/bin/Debug/net10.0/logs/` (base directory), startup entries only; deleted after the check. Smoke database dropped; host stopped.

## Closing (controller)
Ready to push. Open for later (owner informed): an unwritable log path loses entries silently (Serilog `SelfLog` only); `CONNECT` spans could be turned off (`EnablePhysicalOpenTracing(false)`) and the docs do not mention them; the query-redaction test passes vacuously without a `url.query` tag; a missing blank line in `engine-host.md:191`; D2–D5; deferred 2 (candidate-group index) → Plan 5; the Windows Application Event Log holds Information entries from the earlier Serilog version (owner to clear if wanted).
