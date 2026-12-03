# Task 8 review (Sonnet / medium) — e2e27bf..c0174cb

**Task quality: Approved.** Critical: none. Important: none.

## Spec compliance: ✅
- Table matches K61 cell by cell and the live policies (`EnginePolicies.cs:31-35`): tasks and `/me` any authenticated caller; incidents, cancel, variables Admin; start, instance GET, history Admin + Service; definition GET/xml Admin + Deployer + Service; deployments Admin + Deployer.
- Anonymous → 401 `unauthenticated` on every non-open row through `AssertProblemAsync` (problem+json, `code`, `type`, `traceId`, title). ✗ → 403 `forbidden`; ✓ → not 401/403 and, on non-open rows, < 500.
- `Matrix` generated from one `Table`; `Matrix_covers_every_endpoint` compares with `EndpointDataSource` both ways (14 API routes = 14 rows; health and openapi listed as anonymous).
- `Tenants_are_isolated`: all five families for a t2 caller, t1 data re-checked unchanged. `Each_refusal_is_counted_once`: one `engine.api.problems` measurement per code.
- Failure shapes through a real `POST …/start`: 500 exactly code/status/title/traceId/type, no detail or secret, logged once; 503 with `Retry-After`; permanent `DbException` → bare 500.
- Production fix: `EngineExceptionHandler.cs:27` passes `error.Status`/`error.Code` from the one `ProblemCatalog.ForException` result; still inside the `>= 500` branch (logged once).
- ⚠️ RED evidence; `OutboxDispatcher` from `Api.Services`; `Processes.*` fixtures; existing helpers' APIs.

## Minor
1. `InternalErrorTests.cs` ~52-62: the 503 test does not assert G20's title; the 500 test neither (only non-empty).
2. `InternalErrorTests.cs:62`: `Retry-After` `"5"` literal; `ProblemCatalog.RetryDatabaseSeconds` is the source.
3. `InternalErrorTests.cs:44` and the 503 `Contains("503 database-unavailable", …)`: coupled to the log template text.
4. `AuthorizationMatrixTests.cs:328`: `Table.Length * callers == Matrix.Count` is tautological.
5. `AuthorizationMatrixTests.cs:288-303`: `"p"` literal; relies on no composite enum members. Fine today.
6. Pre-existing (Task 3 design): the logger receives the raw exception, whose message can carry a secret (e.g. `Password=…`); the body stays clean. Owner rule: logs never contain passwords or connection strings.

## Controller decision
- Minors 1–4: one small fix commit (test-only): titles from the catalog's constants; `Retry-After` from `ProblemCatalog.RetryDatabaseSeconds`; assert structured log state (status, code) if the recorder exposes it, else keep the text match; drop the tautology. Combined with the flaky `HostTests` fix if the investigation finds a small one.
- Minor 5: left.
- Minor 6: for the final whole-branch review (the 5xx logging design against the owner's log rule).

## Flaky HostTests investigation (Sonnet / medium, read-only)
- Root cause (from the decompiled `Microsoft.AspNetCore.Mvc.Testing`, with the already-installed `ilspycmd`, and the repo code; not reproduced in 18 stress runs): `EngineApiFactory` resolves `Program` through `HostFactoryResolver` (`stopApplication: false`), so `Program`'s `Build(args).Run()` runs on an entry-point thread. For `Engine:Outbox:BatchSize=0` that thread fails at once (`OutboxDispatcherService.cs:12` reads `options.Value` while the hosted services are built) and `RunAsync`'s `finally` disposes the provider. If that happens before the test thread's `CreateHost` → `TryConfigureServerPort(() => host.Services.GetRequiredService<IServer>())`, the test sees `ObjectDisposedException` instead of `OptionsValidationException` (`HostTests.cs:144-146` takes the innermost exception). Same pattern in `Api_options_are_validated_only_for_the_api_role` (`HostTests.cs:118-122`).
- Test defect, not production: a production host runs `Run()` on one thread and fails cleanly; nothing starts before validation fails.
- Fix (test-only, `HostTests.cs`): the failing-start cases build the host on the test thread with `EngineHostBuilder.Build(args)` and assert on `StartAsync`, so start and dispose happen on one thread. No retry, no accepting `ObjectDisposedException`.
- Goes into the Task 8 fix round with Minors 1–4.

## Fix-round re-review (Sonnet / low) — c0174cb..7122778

Verdict: Approved (two Minor notes, no Critical or Important).

- Minor 1 ✅ InternalErrorTests.cs `AssertCatalogTitle` compares with `ProblemCatalog.For(code).Title`; used for 500, 503 and permanent 500.
- Minor 2 ✅ `Retry-After` comes from `ProblemCatalog.For("database-unavailable").RetryAfterSeconds` (InternalErrorTests.cs:60-62). A literal is used, but `ApiErrors.DatabaseUnavailable` exists (ApiErrors.cs:31); see Minor A.
- Minor 3 ✅ `LoggedResponse` builds "{Status} {code}" from the catalog (InternalErrorTests.cs `LoggedResponse`).
- Minor 4 ✅ The tautological count check is removed (AuthorizationMatrixTests.cs ~:132); the real checks (mapped vs listed, no duplicate rows) remain.
- Flaky fix ✅ The three tests build on the test thread with `EngineHostBuilder.Build` and `--Key=value`; `await using` disposes the host even when `StartAsync` throws; no retry. The assertion is still `IsType<OptionsValidationException>` plus the key name (HostTests.cs `Every_options_class_is_validated_on_start`), or `ArgumentException` with "Host:Roles" for the roles case. `ObjectDisposedException` is not accepted. A missing argument cannot pass vacuously: the defaults are set, and a wrong failure type or message fails the test. No secret is hard-coded (connection string from the test database, issuer and audience from `TestTokens`).

New findings
- Minor A: literals "internal-error" / "database-unavailable" in InternalErrorTests.cs:35,58,59,61,67,79; use `ApiErrors.InternalError` / `ApiErrors.DatabaseUnavailable`.
- Minor B (DRY): `BuildHost` defaults (HostTests.cs, `BuildHost`) repeat the settings of `EngineApiFactory.ConfigureWebHost` (EngineApiFactory.cs:48-52), and `MaxPoolSize=8` is not copied (default pool size). Share one list if it changes again.
- Minor C: `Api_options_are_validated_only_for_the_api_role` still opens a `Factory("worker")` (success path, no race), so "no factory in these tests" is not fully true; harmless.
