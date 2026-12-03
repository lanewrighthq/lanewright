# Plan 3 final fix round: report

**Status:** DONE_WITH_CONCERNS (concerns: items 1 to 4 under "Unsure / judged / left")

**Commits** (on top of `7122778`; none pushed, none amended):

| # | SHA | Subject | Closes |
|---|---|---|---|
| 1 | `63e4155a926a6d5191fb6eca857bab459ec180ad` | fix(core): bound id length and parse error count | I1, M1, deferred 9 |
| 2 | `2278c2d95c819b0f33ebb084a2a7ad8754f20c2a` | fix(runtime): an empty variables patch is applied, not a 500 | I2 |
| 3 | `cb0671fe6f66f181deb23b35e6167a54520ad6be` | test: final review follow-ups | T1-T9, D6, deferred 3, 4, 5, 7, 10 (names) |
| 4 | `af8fbec0a35050725d7e6bfea1098f29c2f3b958` | fix(api): log an upload disk fault | M3 |
| 5 | `09dfb1deb8449f2bd835b65614a70512e0459c37` | feat(host): log to a rolling file through Serilog | I3 by Q9 |
| 6 | `a20875b6c25161ad4b72aadfe2aae3e5f8531be2` | docs: final review follow-ups | M5 (Q11), M6, M7, M8, M10, I4 (Q10), M3 text |
| 7 | `c51d337457d39926f5737749153aa46e15fb4a51` | feat(host): export logs and framework telemetry over OTLP (SigNoz locally) | scope addition |

Commit messages are in `scratchpad/final-fix-N-msg.txt`, each ends with the `Co-Authored-By: Claude Opus 5.5` line.

## Final verification (after commit 7, HEAD `c51d337`)

| What | Command | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | 934 / 934 (918 before, +16) |
| Integration, full | `ENGINE_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Username=postgres;Database=postgres;Options='-c synchronous_commit=off'" tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` | 938 / 938, 0 failed, 471.9 s; the process exited by itself (its databases dropped) |

Mode: `ENGINE_TEST_POSTGRES` (local server, not the container), `-maxThreads 3`. No test wrote a log file (`logs/` does not exist under the test output). I could not count leftover `engine_test_%` databases (no `psql` here); the run ended normally, so its cleanup ran.

Focused runs per commit (same mode and `-maxThreads`): commit 2: SurfaceTests, ManagementTests, InstanceTests, IdempotencyTests, CommandProcessorTests 111 / 111. Commit 3: every class under `Api/`, `Host/`, and HistoryPagingTests, UserTaskStoreTests, JobStoreTests 508 / 508. Commit 4: UploadFaultTests + DeploymentTests 24 / 24. Commit 5: every class under `Api/`, `Host/` and LayeringTests 494 / 494 (after the two fixes under commit 5). Commit 7: TelemetryTests + HostTests 54 / 54.

## Commit 1: id length and error count (`63e4155`)

- **I1.**
  - `BpmnParser.MaxProcessKeyLength` is now `BpmnParser.MaxIdLength` (255), one limit for every element id; `EdgeLimits.MaxProcessKeyLength` still points to it.
  - An id over it is reported once as `InvalidAttribute`, with the element's name and no value; `ElementId` is the container's. The element is not read (`ReadScopeElement` checks first, so a sub-process is not descended into). An over-long process id stops the read with that one error.
  - `BpmnParser.MaxReportedErrors` = 100. `ParseErrorList` (new, internal, a `Collection<ParseError>`) drops what does not fit; `ToResult()` adds one last `TooManyErrors` entry (new `ParseErrorCodes.TooManyErrors`).
  - `ReportMissingId` names the container only through `ElementId`; the message is `"{element} without id"`.
  - Both limits are in the `CONTRACT.md` table.
- **M1.** The process id must be an XML name (`XmlReader.IsName` and no colon; no exception is caught). `a/b`, `.`, `..`, `1a`, `a:b`, `a?b` and `a%2Fb` are `InvalidAttribute` at deploy (422 through the API). `Process_1`, `order-process.v2` and a non-ASCII `süreç_onay` are accepted.
- Tests (Core `BpmnParserErrorTests`, 16 new rows): the review's probe (100,000-character container id, 3,000 children; two shapes) bounds the total size of the errors under 50,000 characters; the over-long process id and element id; the 255-character id; the error cap and its boundary (exactly 100 errors, no closing entry); a start event with an over-long id is not named by a later error; the NCName rows. API (`DeploymentTests`): `Errors_of_one_small_document_stay_small` (the 422 body under 16 KiB, at most 101 errors, last is `TooManyErrors`, the long id absent), `A_process_id_that_a_path_cannot_carry_is_refused_and_not_deployed`, and the existing over-limit test now asserts `elementId` is null and the value absent.
- **RED (Core):** 16 failed of 934 before the reader changed (the new rows, and three existing missing-id rows I changed to the new message). **RED (API):** `DeploymentTests` against the old `ProcessReader` (HEAD's file, with only the constant renamed): 5 failed of 22: the three path-character rows, `Errors_of_one_small_document_stay_small`, and the over-limit test. I still had this output when the session resumed after the network error, so it is shown here from the run itself, not reconstructed.
- Files: `src/Engine.Core/Parsing/{BpmnParser,ParseResult,ProcessReader}.cs`, new `src/Engine.Core/Parsing/ParseErrorList.cs`, `src/Engine.Core/CONTRACT.md`, `src/Engine.Api/Http/EdgeLimits.cs`, tests `BpmnParserErrorTests.cs`, `DeploymentTests.cs`.

## Commit 2: empty variables patch (`2278c2d`)

- `ProcessedCommand.ToClientResult()` maps `Unchanged` to `CommandStatus.Applied`; `JobGone` still throws. `CommandOutcome` summaries updated (the enum, `Unchanged`, the exception doc).
- Tests: `SurfaceTests.Unchanged_is_applied_for_a_client` and `JobGone_never_becomes_a_client_result` (replace the old theory row), `ManagementTests.Setting_no_variables_is_applied_and_stores_nothing` (status Applied, version unchanged), `InstanceTests.Patch_with_an_empty_object_is_200_and_stores_nothing`.
- **RED:** 3 failed of 70 (`Unchanged_is_applied_for_a_client`, `Setting_no_variables_is_applied_and_stores_nothing`, `Patch_with_an_empty_object_is_200_and_stores_nothing`) against the old `CommandOutcome.cs`; green after: 111 / 111.
- I4 (the handler message) is not touched here.
- Files: `src/Engine.Runtime/Commands/CommandOutcome.cs`, tests `SurfaceTests.cs`, `ManagementTests.cs`, `InstanceTests.cs`.

## Commit 3: test follow-ups (`cb0671f`)

- One helper for each repeat: `ApiCalls.StartInstanceAsync` (T1), `ApiTest.DeployAsync` / `DeployDocumentAsync` (T2, also `DefinitionTests`), `EngineApiFactory.DispatchHistoryAsync` (T3), `TestCaller.AliceInOtherTenant` and `TestCaller.OtherTenant` (T4), `JsonSamples.Nested` (T5), `PageWalk.AllPagesAsync` (T6), `EngineApiFactory.HostSettings` and `ToArguments` used by the factory, `HostTests.BuildHost` and `ShutdownTests` (T7, deferred 5; `HostTests` now also gets `MaxPoolSize` 8, which it lacked), `TestTokens.Issuer` / `Audience` in `AuthOptionsTests` and `CallerResolverTests` (T8).
- T9 / deferred 4: every `AssertProblemAsync(status, "code")` call, the theory rows and the metric tags that carry a code in the non-pinned files, `InternalErrorTests`, and the two private consts of `AuthorizationMatrixTests` now use `ApiErrors.*`. Files that pin the wire values keep literals: `ProblemCatalogTests`, `ProblemShapingTests`, `AuthorizationResultHandlerTests`, the rows of `EdgeSetupTests` (its one `AssertProblemAsync` call was converted).
- Deferred 7 and 10: the fully qualified names in `InstanceTests` and `ShutdownTests`; the test name at `TaskTests` is now `Overlong_filter_is_400_under_its_camelCase_key`. Deferred 3 / D6: `JobStore.GetOldestDueAsync` uses `Pg.GetDateTimeOffsetOrNull` (the one `src/` line, in this commit).
- Not done, as decided: deferred 2 (Plan 5), 6 (accept), 8 (accept, by Q11); the retries count of deferred 10. D1 to D5 are source rows and not in this commit's scope; M13's two `src/` leftovers (`ProblemShaping.cs:17` trailing space, `:54` qualified name) were not touched either (see "left").

## Commit 4: upload disk fault (`af8fbec`), M3 only

- `DeploymentEndpoints`: an `IOException` out of `ReadFormAsync` (the ones `IsMalformedForm` lets through, so not a Kestrel refusal, not an aborted request) logs the new `Log.UploadUnreadable` (3002, Warning, with the exception) and then answers the same 400. A malformed form (`InvalidDataException`) is not logged. The logger is made from `ILoggerFactory` with the category constant, because the endpoint class is static.
- M4 is dropped by the owner: full logs; Plan 5 measures the outage volume. A 503 keeps its error log with the exception, unchanged.
- Test double: `UploadFaultTests` puts an `IStartupFilter` in front of the request that replaces `IFormFeature` with one whose `ReadFormAsync` throws. Real endpoint, real Kestrel, so no classification-in-isolation was needed. Two tests: IOException gives 400 and one warning with the same exception object; `InvalidDataException` gives 400 and no entry.
- **RED:** with the two `src/` files at HEAD, 1 of 2 failed (`An_io_error_reading_the_form_is_400_and_one_warning`, collection empty). Green with the change: 24 / 24 with `DeploymentTests`.
- The `ASPNETCORE_TEMP` sentence went into the docs commit.

## Commit 5: Serilog (`09dfb1d`), Q9

- **Package:** `Serilog.AspNetCore` **10.0.0** (central version), referenced from `Engine.Host` only. It brings `Serilog.Sinks.File` 7.0.0, so that is not listed separately; nothing else was added. **Not the latest:** 11.0.0 has a `net10.0` group but depends on `Microsoft.Extensions.*` 11.0.0 (checked in the nuspecs of Serilog.AspNetCore, Serilog.Extensions.Hosting and Serilog.Settings.Configuration), which this net10.0 / 10.0.15 host does not use; 10.0.0 depends on 10.0.0. Same reasoning as the OpenTelemetry 1.20.1 note in the plan.
- **Wiring** (`EngineHostBuilder.AddLogging`): `AddSerilog` reading the `Serilog` section, `writeToProviders: true` (every other `ILoggerProvider` keeps receiving every entry: the test recorder, OpenTelemetry's), `preserveStaticLogger: true`.
  - The second flag was needed: without it, hosts that run in parallel in one process shared `Log.Logger`, and a disposed host lost other hosts' entries (3 to 4 failures in the classes run together; gone with the flag). I found this by running two classes together, not by reading.
  - Serilog writes a string argument in quotes into the recorder's message, so `InternalErrorTests.LoggedResponse` expects `503 "database-unavailable"`.
- **`appsettings.json`:** the `Logging` section is gone; `Serilog:MinimumLevel` Default Information, `Microsoft.AspNetCore` Warning (the same levels as before); one File sink: `logs/engine-.log`, `rollingInterval` Day, `retainedFileCountLimit` 31, `fileSizeLimitBytes` 100 MiB with `rollOnFileSizeLimit`, template `{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}`, so type, message and stack trace are in the file in full.
- **Tests write no file:** `EngineApiFactory.HostSettings` (single source of the test host's settings) sets `Serilog:WriteTo:0:Args:restrictedToMinimumLevel` to `Fatal`; a rolling file sink opens its file on the first entry, so none is created. `HostTests.A_test_host_writes_no_log_file` asserts there is no `logs` directory.
- **Tests:** `LogFileTests` (new): the file has the entry with level and category (`[INF] Test.Category: ...`); a logged exception reaches it with type, message and the stack trace frame of the throwing method. They use a folder under the test output (`log-file-tests-<guid>`), removed afterwards, and build the host without starting it (no database). `LayeringTests.Only_the_host_uses_Serilog` (5 projects: no `Serilog*` reference, no `using Serilog`).
- **RED:** with `AddLogging` commented out, `LogFileTests` 2 / 2 failed; green with it.
- **Docs:** the Logging section (path, rolling, retention, size, levels, how to change them, the protect-it-like-a-secret-store sentence, the engine's own calls never write tokens, passwords, authorization headers, cookies or connection strings) and the `Serilog` row of the configuration table.
- The path is relative to the process's working directory (Serilog resolves it so), not to the application base directory; the guide says so and tells a service to set an absolute path. See item 2 below.

## Commit 6: docs (`a20875b`)

`docs/operations/engine-host.md`: listening address (`--urls`, `ASPNETCORE_URLS`) and what the host does not configure; a "Roles and tenants" table (the K61 roles) with the `Auth:RequireTenantClaim` warning for a multi-tenant installation (M6, M10); the `Engine:MaxPoolSize` replaces `Maximum Pool Size` sentence (M7); the replay-to-whoever-sends-the-key sentence (M8); an Uploads section with `ASPNETCORE_TEMP` (M3); a "Service task failures" section (Q10); the health endpoints as probes outside the RFC 7807 rule, not routed from the public side (M5 / Q11). `IServiceTaskHandler`'s XML doc says the exception message is stored, kept and shown to `engine-admin` and `engine-service` callers (Q10).

**M7 is a docs fix, not a code fix**, as the review's first option. The other option, "let the keyword win", needs either Npgsql in `Engine.Host` (`LayeringTests` forbids it) or a way for the runtime to tell the host's computed default from an explicit setting. I judged that a design change, not a small fix. If you want it as code, say so; see item 3.

## Commit 7: OTLP logs and framework telemetry (`c51d337`)

- `EngineHostBuilder.ConfigureSignals` is the one place that names the signals: resource, `WithMetrics` (`Meters`), `WithTracing` (`Sources`, plus `SpanTagRedactor`), `WithLogging` (`IncludeFormattedMessage`). `AddTelemetry` calls it and then `UseOtlpExporter`; K58 is unchanged (nothing is registered without `Telemetry:OtlpEndpoint`). The log provider is one more next to the Serilog file provider and the test recorder (`TelemetryTests.A_logged_entry_reaches_the_log_signal_and_the_recorder`).
- `Meters` and `Sources` already held `Microsoft.AspNetCore.Hosting`, `...Server.Kestrel`, `Npgsql` and the `Microsoft.AspNetCore` and `Npgsql` sources; the one name missing, `System.Runtime`, was added to the same array. No package was added.
- **Privacy, measured, not assumed.**
  - ASP.NET Core 10.0.15's own `Microsoft.AspNetCore.Hosting.HttpRequestIn` span has **no tags at all** (display name, kind and duration only): it records no `url.query`, no URL, no header, no cookie. So no query redaction is needed, and none was written. The route and status of requests come from the `Microsoft.AspNetCore.Hosting` meter. The cost: request spans have no attributes, so a trace in SigNoz shows the request as one unnamed-by-route span with the Npgsql spans below it. I did not add `OpenTelemetry.Instrumentation.AspNetCore` because the built-in source does give request spans (the brief allowed a package only if it could not); that is item 4 for you to decide.
  - Npgsql's spans carry `db.npgsql.data_source`, which is the connection string without the password (host, user, database, options). The owner's rule covers connection strings, so `SpanTagRedactor` (new, a `BaseProcessor<Activity>`, added before any exporter) removes it. The SQL text has parameter names and no values.
  - `TelemetryTests.Spans_and_logs_carry_no_query_string_no_credentials_and_no_connection_string` sends `/tasks?assignee=probe-user-4711` with a bearer token and a cookie through the real host with the host's own signals and capture processors, and asserts that no span or log record holds the user id, the cookie value or the token, that no span has `url.query` or `db.npgsql.data_source` or `Username=`, and that spans exist. No network, no exporter.
  - **RED:** before `SpanTagRedactor` and `appsettings.Development.json`, 2 of the 15 failed (the data-source assertion, the missing Development file); green after.
- **Local config:** `src/Engine.Host/appsettings.Development.json` (`Telemetry:OtlpEndpoint` `http://localhost:4317`, `ServiceName` `bpmn-engine`) and a new `Properties/launchSettings.json` (profile `Engine.Host`, `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT` Development, application URL `http://localhost:5080`; I chose the port, it is not from the brief). `appsettings.json` has no endpoint (`Development_exports_to_the_local_collector_and_production_exports_nothing`).
- **Tests do not export, and the reason matters:** the test factory runs in `Development` (the log shows "Hosting environment: Development"), so it does load `appsettings.Development.json`. `EngineApiFactory.HostSettings` therefore sets `Telemetry:OtlpEndpoint` to an empty string; `HostTests.Telemetry_is_registered_only_with_an_endpoint` (which has no endpoint, and now also checks the logger provider) proves no provider is registered.
- **Docs:** the Telemetry section lists the three signals, the meters and sources, what is removed and why, and local SigNoz (collector `localhost:4317` gRPC, UI `http://localhost:18099`).
- Not tested here: that SigNoz actually receives the data (the controller's smoke check); that `System.Runtime` metrics are produced (the name is registered; nothing asserts it).

## Review items: status

| Item | Status |
|---|---|
| I1, M1, deferred 9 | Closed (commit 1) |
| I2 | Closed (commit 2) |
| I3 | Accepted by ruling Q9: no `FailureSummary`, no guard test; exceptions stay in the log calls; logs go to the Serilog rolling file (commit 5) |
| I4 | Accepted by ruling Q10: documented (commit 6) |
| M3 | Closed (commit 4; docs sentence in commit 6) |
| M4 | Dropped by the owner: full logs; Plan 5 measures the outage volume |
| M5 | Accepted by ruling Q11, documented (commit 6) |
| M6, M7, M8, M10 | Documented (commit 6); M7 as docs only, see above |
| T1 to T9, D6 | Closed (commit 3). T9: all `AssertProblemAsync` sites; files that pin wire values keep literals |
| Deferred 3, 4, 5, 7, 10 (names) | Closed (commit 3) |
| Deferred 1 | Accepted by Q9 (I3) |
| Deferred 2, 6, 8 | As the review decided (Plan 5; accept; accept with Q11) |
| M2 | Plan 5, as the review decided |
| M9 (two spellings of codes) | Left: the review wants a sentence in the OpenAPI descriptions or a decision before Plan 4; not in this round's list |
| M11 / D1 to D5 (source duplication) | Left: D1 (the `/process-definitions` route constant), D2 (health check name), D3 (`Paging.AddKey`), D4, D5 are `src/` changes the round's list did not include. The review rated D1 "worth fixing now"; it is the one I would do next |
| M13's two `src/` style leftovers (`ProblemShaping.cs:17`, `:54`) | Left (the commit 3 brief was test-only) |
| Plan 4 / Plan 5 recommendations | Not this round |

## Unsure / judged / left

1. **Serilog 10.0.0, not 11.0.0** (commit 5): the brief said "latest stable that supports net10.0". 11.0.0 does list `net10.0` but pulls `Microsoft.Extensions.*` 11.0.0 into a host that runs on the 10.0.15 shared framework. If you want 11.0.0 anyway, the whole `Microsoft.Extensions.*` set moves with it.
2. **Log path** (commit 5): the brief asked for a path "under the app's base directory". Serilog resolves a relative path against the current directory, not `AppContext.BaseDirectory`. The file ends up next to the app when the host is started from its own folder, and under `src/Engine.Host/logs` with `dotnet run --project`, which is already covered by `.gitignore` (`[Ll]ogs/`). A service manager that starts it elsewhere needs an absolute path; the guide says so. Anchoring it to the base directory would need code that rewrites the configured path; I did not add it.
3. **M7**: docs only (above). A code fix is a design decision.
4. **Request spans have no attributes** (commit 7), so a SigNoz trace shows the framework's span with no route or status. If that is not enough, `OpenTelemetry.Instrumentation.AspNetCore` (same 1.x family) would add them, and it redacts query values by default; the new test would then need its `url.query` assertion to keep passing, which it would show.
5. The exception text goes to the file, and with `WithLogging` also to SigNoz as the log record's exception attributes. That is Q9's accepted risk (full logs), but it now leaves the node when an endpoint is set; the Q9 decision to revisit "when logs leave the node" is reached in development at once. Production exports nothing unless configured.
6. Where I3 would have touched what I changed: the three `Log.cs` files and `InternalErrorTests` were not touched for I3. Nothing I changed conflicts with the Q9 decision. `UploadUnreadable` follows it (the exception object is passed).
7. Line endings: the working tree is CRLF and git normalizes; my edits were normalized with a script before each commit, so the diffs hold only the real changes. A stray `\n` in a regex-edited test string once broke a build (fixed before the commit).
8. Not done by me, as instructed: nothing under `.superpowers/` or `docs/superpowers/` was edited except this report; nothing pushed or merged.

---

# Second fix series (after the final-fix review and the SigNoz smoke check), HEAD `0d50b04`

| # | SHA | Subject |
|---|---|---|
| 8 | `0883c96c67af8bb3d624cd90a2d9a009e6691f34` | fix(host): Serilog as one provider; no connection string in telemetry |
| 9 | `218bde9880190e3b989feb1b375d41f792d4624c` | fix(runtime): a pool size in the connection string is a start error (M7) |
| 10 | `a88ceb823cff0c1280ad3fb53781d7e5fbe1a9f8` | feat(host): request spans with route and status; DB spans only under a parent |
| 11 | `0d50b04c6c2de020e9aa04ed55cd99a1d3c65844` | fix: final-fix review minors |

**Verification at `0d50b04`:** build 0 warnings; Core 934 / 934; full integration run `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` with `ENGINE_TEST_POSTGRES` (same connection string as before): **951 / 951**, 0 failed, 489.5 s, the process exited by itself. Focused runs per commit: commit 8 (LogFileTests, InternalErrorTests, TelemetryTests, HostTests, UploadFaultTests, LayeringTests) 77 / 77; commit 9 (HostingTests, HostTests, ShutdownTests) 58 / 58, then HostingTests 17 / 17; commit 10 (TelemetryTests, WorkerTelemetryTests, HostTests) 59 / 59 twice; commit 11 (every class under `Api/` and `Host/`, LayeringTests, CommandProcessorTests, SurfaceTests) 555 / 555.

One run of mine used Docker by mistake (I started it without exporting `ENGINE_TEST_POSTGRES`) and my `timeout` killed it after a few seconds; Testcontainers' reaper removed its container (no `ryuk` container is left, checked with `docker ps -a`). No database of the shared server was involved.

## Commit 8: Serilog as one provider, no connection string in telemetry (`0883c96`)

- **Serilog (Important 1).** `AddSerilog(writeToProviders: true)` is gone, with `preserveStaticLogger`. The host registers one `SerilogLoggerProvider` through a factory (`services.AddSingleton<ILoggerProvider>(_ => new SerilogLoggerProvider(logger, dispose: true))`), so every provider, the file's included, keeps the `Logging` filters.
  - Two traps found by testing: `builder.Logging.AddSerilog(...)` adds an `AddFilter<SerilogLoggerProvider>(null, Trace)` rule that lets everything through (the filter test failed on it), and `AddProvider(instance)` is not disposed by the container, so the file was never closed (reading it failed with a sharing violation). The factory registration is why.
  - **Levels now live in `Logging`** (restored in `appsettings.json` exactly as before: Default Information, `Microsoft.AspNetCore` Warning), for every provider; Serilog itself filters nothing (`MinimumLevel.Verbose()`). This replaces the commit-5 arrangement ("levels under `Serilog`"), which cannot coexist with provider filters. The `Serilog` section is gone from `appsettings.json` and no `ReadFrom.Configuration` is used.
- **File sink only when the path is set.** New `LogFileOptions` (section `LogFile`: `Path` `logs/engine-.log`, `RetainedFileCountLimit` 31, `FileSizeLimitBytes` 100 MiB), bound and validated like the other options. An empty `Path` adds no provider. `EngineApiFactory.HostSettings` sets `LogFile:Path` empty, so tests depend neither on a sink index nor on Fatal.
- **Relative path anchored** to `AppContext.BaseDirectory` (`LogFileOptions.FileIn`, `Path.GetFullPath(path, base)`); an absolute path is used as it is. The unit test uses a base directory of its own (the test process's working directory equals its base directory, so an integration test cannot tell the two rules apart); the integration test checks the file lands under the base directory.
- **Data source name (Important 2).** `CreateDataSource` builds through `NpgsqlDataSourceBuilder` with `Name = DataSourceName` (`"engine"`, a constant). `TelemetryTests.No_metric_tag_carries_the_connection_string` captures the exported metrics with an in-memory exporter, asserts `db.client.connection.pool.name=engine`, and that no tag holds `Max Auto Prepare` (only the engine's string has it; the pools the test process opens for its databases are named by their own strings, so a broader text check flagged them). `SpanTagRedactor` stays as the safety net. `NpgsqlDataSource.Name` is not public, hence the metric test instead of a direct one.
- **Development endpoint** `http://127.0.0.1:4317` (test and docs updated). The `503 "database-unavailable"` quoting change in `InternalErrorTests` is reverted (the recorder is a native provider again).
- Docs: the Logging section rewritten (levels in `Logging`, `LogFile`, anchoring, the Console provider also gets every entry with its exception, the Event Log keeps its Warning default).
- **RED:** 8 of 24 failed before the code (the four LogFileTests, two InternalErrorTests, the Development endpoint, the metric tag); after the first implementation 3 still failed (the two traps above and the metric test's over-broad text check), then all passed.
- Tests: file entry; exception with stack; relative path; anchoring rule (theory); empty path; **filters kept by the file and by a second provider**; `A_test_host_writes_no_log_file` (compares the `*.log` files under the test output before and after; a fresh temporary folder cannot be used, because the default path is under the base directory); `Only_the_host_uses_Serilog` unchanged.

## Commit 9: M7 as a start error (`218bde9`)

- `CreateDataSource`: when `Engine:MaxPoolSize` is set and `ShouldSerialize("Maximum Pool Size")` is true, it throws `InvalidOperationException` ("The connection string sets 'Maximum Pool Size' (n) and Engine:MaxPoolSize (m) is set as well. Set the pool size only in Engine:MaxPoolSize ...") next to the Max Auto Prepare check. The host always sets the option, so the host does not start. Docs updated (`MaxPoolSize` is the alias).
- Tests: `HostingTests` theory (`Maximum Pool Size`, `MaxPoolSize`), `HostTests.A_pool_size_in_the_connection_string_stops_the_host`. New `TestDatabase.HostConnectionString` (the string without its pool size) is what the tests' hosts use. **RED:** 3 failed before the check.
- My first theory row, `Max Pool Size`, was not a keyword Npgsql knows; the row is `MaxPoolSize`.

## Commit 10: request spans, DB spans under a parent (`a88ceb8`)

- **Package:** `OpenTelemetry.Instrumentation.AspNetCore` **1.20.1** (the version of the other OpenTelemetry packages; its `net10.0` group depends only on `OpenTelemetry.Api.ProviderBuilderExtensions` >= 1.20.1), central version, `Engine.Host` only. 1.21.0 exists and was not used (same reason as for the others).
- `AddAspNetCoreInstrumentation` with a `Filter` that leaves `/health` out (`HealthEndpoints.Prefix`, now the one `/health`). Query values are redacted by its default; no header option is switched on. The bare `Microsoft.AspNetCore` source is no longer named, so requests are traced once.
- **DB spans:** `NpgsqlDataSourceBuilder.ConfigureTracing` with `ConfigureCommandFilter` and `ConfigureBatchFilter` = `Activity.Current is not null`, in the runtime where the data source is built. Metrics unchanged. `CONNECT` spans (one per physical connection that opens) are not covered by that filter and remain; they are bounded by the pool size, not by polling.
- **Tests** (new shared `TelemetryCapture` with in-memory exporters, used by `TelemetryTests` and the new `WorkerTelemetryTests`): a request span has `GET`, `/tasks`, `200` and the name `GET /tasks`; health probes make no span; no span or record holds the user id, cookie or token; no span has a header tag or `db.npgsql.data_source`; a `url.query` tag, when present, holds no user id; an idle worker (poll interval 50 ms, proven to have polled by the server's own read counter of the `job` table) has no database command span other than the test's own probe. Every activity listener of the process hears every host in it, so the tests tell their own host's spans by `server.port` and `db.namespace`.
- **RED:** 2 failed before the code (the request span without tags; the idle-worker command spans).
- Docs: the Telemetry section (the package, the request span, the DB-span rule, the data source name, **spans and log records carry exception text (Q9)**, as the file and the console do).

## Commit 11: minors (`0d50b04`)

- The upload warning says a client can cause the `IOException` too; its logger category is `typeof(DeploymentEndpoints)` (test checks text and category). **RED:** 2 failed (that and M9).
- `CommandProcessor` doc: `Unchanged` is also an empty patch, whose keyed replay is applied, not a duplicate.
- CONTRACT.md: references are echoed as written, bounded by the document and the 100 errors.
- D1: `DefinitionEndpoints.PathPrefix`, `VersionName` (`[FromQuery(Name = VersionName)]`) and `LocationOf`, used by the reads, the start route and the deployment's `Location`.
- M13's two `src/` lines (`ProblemShaping`). M9: `OpenApiSetup.CodesNote` is the document's `info.description` (kebab-case problem codes; PascalCase engine codes passed on as they are), tested.
- The docs for exception text on spans and the console provider went in with commits 8 and 10, where the behavior changed. D2 to D5 are still left.

## Open points

1. Levels are in `Logging` (one place, per provider), not under `Serilog`; a level for one provider is `Logging:<Provider>:LogLevel` (the file is `Serilog`).
2. `CONNECT` spans remain (commit 10).
3. The instrumentation redacts query values by default; an environment variable (`OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION`) would switch that off. The host does not set it; the test would catch it only if it were set in the test process.
4. A leftover `logs/` and several `log-file-tests-*` folders from my failing intermediate runs were in the worktree's test output (`bin/`, git-ignored); I removed them. The full run left none.