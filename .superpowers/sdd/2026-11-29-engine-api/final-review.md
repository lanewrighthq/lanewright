# Plan 3 final whole-branch review (3d4bf9f..7122778)

Reviewer: Fable/high, read-only. Scope: `review-3d4bf9f..7122778.diff` (17 commits, 154 files), read in passes.
Read in full at head: every file under `src/Engine.Api` and `src/Engine.Host`, the new and changed files of
`src/Engine.Persistence`, the `Engine.Runtime` and `Engine.Core` hunks with their callers, `docs/operations/engine-host.md`,
the test infrastructure (`Api/Infrastructure`, `HostTests`, `ShutdownTests`, `InternalErrorTests`,
`AuthorizationMatrixTests`, `LayeringTests`). The other test files were read selectively. Requirements read: the plan
(Global Constraints, Review Focus, DRY map, K43–K84), `rulings.md` (Q0–Q8), `preflight.md` (G1–G21), the spec (§2, §5.1,
§5.3, §5.4, §5.9–§5.12, §6), Plan 2's hand-over list, the ledger and the eight task reviews.

What I ran (nothing else was executed; the full suite and the build were not re-run, as instructed):

- Two focused tests: Core `*.Setting_no_variables_changes_nothing` 1/1, Integration `*.SurfaceTests` 7/7
  (`ENGINE_TEST_POSTGRES`, `-maxThreads 3`). Afterwards the server held 0 `engine_test%` databases (read-only count).
- Three in-memory probes against the built assemblies (PowerShell 7.6 on .NET 10.0.15; no file, no database):
  `BpmnParser.Parse` with long ids (I1), `BpmnParser.Parse` with process ids that hold path characters (M1), and
  `PageTokens.TryDecode` with 14 forged tokens (never throws; a token with a non-UTC offset decodes, and
  `Pg.Timestamp` sends it as UTC).
- `JwtBearerHandler` 10.0.15 decompiled to standard output, to check what an unreachable identity provider does
  (see "Declined to judge").

Everything else below is from reading the code. A finding that is reasoned and not executed says so.
Line numbers are those of the files at head (`7122778`).

---

## Strengths

- **One way out for every error, and it holds across all eight tasks.** No endpoint chooses a status code or builds
  a `ProblemDetails`: the only `new ProblemDetails` in `src/` is `ApiProblem.cs:68`, the only writer is
  `ProblemWriter`, the only counter is `ProblemShaping.cs:57`. Challenge, forbid, validation, status pages,
  exceptions and endpoint refusals all pass the same three files, so Q8 (problem+json whatever `Accept` says) and
  M8 (count every refusal once) are true by construction, not by discipline.
- **The tenant has one source.** `Caller` is the first parameter of every handler, it is built only by
  `CallerResolver`, and no contract, route or query carries a tenant (checked by search: the only `TenantId` in
  `Contracts/` is the answer of `/me`). Every store call in the five endpoint modules passes `caller.TenantId`,
  and every new SQL text filters on `tenant_id` in the statement itself, including the claim's classification
  read (G15) and the existence check of the history page.
- **The claim is correct by construction.** `UserTaskStore.cs:66-70` is one guarded `UPDATE … AND assignee IS NULL`,
  the follow-up read only names the reason, and `Classify` (`:150-161`) is the one place that compares holder and
  user, used by the claim and by the completion path. The premise ("an assigned task never changes its assignee",
  Q4) is written where a later unclaim feature will find it.
- **Edge checks are declared, not hand-written.** Lengths and storability are attributes plus one route constraint;
  the limits live in `EdgeLimits`, and the process-key limit is the Core's own constant (`EdgeLimits.cs:12`), so
  the deploy check and the route agree by definition.
- **The layering is enforced by tests.** `LayeringTests` proves that Api and Host have no Npgsql or Dapper, in code
  and in the project files; all new SQL is constant text with positional or named parameters in
  `Engine.Persistence`, through `Pg`. I found no SQL outside Persistence and none built from input.
- **The host fails early and loudly.** Every options class is validated on start, roles are parsed before anything
  is registered, a renamed readiness check stops the build (`HealthEndpoints.cs:24-30`), and the pool check never
  blocks a start but always logs.
- **Tests go through the real server.** The API tests run on Kestrel with real tokens, so body limits, path rules
  and the authentication handler are the production ones. The authorization matrix is one table checked both ways
  against `EndpointDataSource`. The five Review Focus tests exist under the plan's names.
- **No owner-rule breach of the simple kinds.** No empty `catch`, no blocking call, no `Task.Delay` wait in tests,
  no clock read in Api or Host, no secret in `appsettings.json`, two narrow and justified suppressions, readers and
  commands disposed with `await using`.

### Requirement coverage

| Requirement | Where met | Result |
|---|---|---|
| Spec §5.9: the twelve routes, `Idempotency-Key`, JWT, the four roles | `Endpoints/*.cs`, `EnginePolicies.cs:30-36`; pinned by `Document_lists_every_route` and the matrix | Met. Additions: `/me` (K63), `/history` (K73, spec §5.4) |
| Tenant only from the token | `Caller.cs`, `CallerResolver.cs:27-36`; `Tenants_are_isolated` | Met |
| Instance ids from the server only | `StartRequest` has no id, `JsonSetup.cs:21`; `Start_body_with_an_instance_id_is_400` | Met |
| Every non-2xx body is RFC 7807 with `code` | `ProblemWriter.cs`, `ProblemShaping.cs` | Met for the API. Not for the health endpoints (M5) and for Kestrel's own refusals (G9, accepted) |
| A 5xx carries no detail | `ProblemShaping.cs:34-44`, `EngineExceptionHandler.cs:30` | Met for the body. The log is I3 |
| No client input ends in a 500 | Review Focus 3, 4, 5 tests; forged page tokens probed | **Not met in two places: I1 and I2** |
| Dependency direction, no database client in Api/Host | `LayeringTests.cs:54-78` | Met |
| Packages: the five named, nothing else | `Directory.Packages.props` | Met |
| The API reads no clock | search of `src/Engine.Api`, `src/Engine.Host` | Met |
| Review Focus 1–5 | `TaskTests.cs:403`, `UserTaskStoreTests.cs:254`, `AuthTests.cs:109`, `InstanceTests.cs:183`, `DeploymentTests.cs:88, 107` | Met |
| Plan 2 hand-over: no client id, error mapping, replay rule in the docs, edge checks (M9), own refusals counted (M8), read stores in Persistence, guarded claim, pool sizing, default tenant, M13 | Tasks 1–7; `SurfaceTests`, `IdempotencyKey.cs:16-24`, `PoolSizing.cs`, `Tenants.cs` | Met. M13's promise "no client call gets `Unchanged`" is false for one input (I2) |
| Plan 2 M8 first half: a cancelled command is not a failure | `CommandTelemetry.cs:46-50` | Met |
| DRY map: each shared piece written once | checked piece by piece | Met; the remaining copies are in the DRY pass |

### Rulings checked

Q0–Q8 and G1–G21 were checked against the code. I found no ruling that the code contradicts. Four notes:

- **K48 / M13** rest on "no client call can end as `Unchanged`". One can (I2).
- **Task 4's re-review** accepted the echo of an over-long key as "bounded by the body limit". It is not bounded:
  the echo is multiplied by the number of errors (I1).
- **G4** turns every `IOException` of the form reader into a 400. A fault of the server's own disk then looks like
  a client error and leaves no log line (M3).
- **The Global Constraint on error bodies** has a third exception beside G9's: the health endpoints (M5). It
  should be written down.

---

## Issues

### Critical (Must Fix)

None found. I looked for a tenant leak in every endpoint and SQL text, for a way to act on another user's task,
for a write without a guard, and for a claim race. Each is closed by construction or pinned by a test.

### Important (Should Fix)

**I1. One small deployment can use up the node's memory: parse errors repeat a long id without any limit.**
*Executed.*
- **Where.** `src/Engine.Core/Parsing/ProcessReader.cs:511-523` (`ReportMissingId` copies the container's id into
  every message), `:121-122`, `:148-149`, `:452` (the container's id is the `ElementId` of an error of a child
  without an id), `:536-537` (no limit on the number of errors), `:37-48` (an over-long process key is reported
  and reading goes on). `src/Engine.Api/Endpoints/DeploymentEndpoints.cs:76-79` sends every error back.
- **What happens.** Only the process key has a length limit, and breaking it does not stop the reader. A
  sub-process id has no limit at all. Probe: a document of 133,136 bytes (one sub-process id of 100,000
  characters, 3,000 `<userTask/>` without an id) gives 3,004 errors that hold 300 million characters of messages
  and 300 million of `elementId`; the heap grew by 780 MB in 333 ms, and the 422 body would be about 600 MB. A
  42 KB document costs 82 MB. The cost grows with (id length × number of children), and the deployment limit is
  4 MiB, so one request can ask for hundreds of gigabytes.
- **Why it matters.** Any caller with `engine-deployer` can stop a node that also serves other tenants and, with
  both roles, runs their jobs. It is the same anti-goal as M9: caller text must not be able to hurt the server.
- **Fix (a `fix(core)` commit plus one API test).** (1) One limit for every id, not only the process key (the
  existing 255 fits: an element id is stored in `user_task`, `job`, `incident` and history rows); an id over it
  is reported once, without the value, and the reader does not descend into that element. (2) A limit on the
  number of reported errors (for example 100, then one last entry that says more were not listed).
  (3) `ReportMissingId` names the container only through `ElementId`. (4) Both limits in the CONTRACT.md table.
  Tests: the probe above as a Core test that bounds the total size of the errors, and an API test that bounds the
  422 body.
- This settles deferred minor 9 as "fix", not "accept".

**I2. `PATCH /process-instances/{id}/variables` with the body `{}` answers 500.** *Reasoned; both ends are pinned
by tests I ran.*
- **Where.** `src/Engine.Runtime/Commands/CommandOutcome.cs:31-37`, `CommandProcessor.cs:276-280`,
  `ProcessEngine.cs:84`; reached from `src/Engine.Api/Endpoints/InstanceEndpoints.cs:136-141`.
- **What happens.** `VariablesBinding` accepts an empty object. The core merges nothing and returns no effect
  (`RunContext.cs:346-349`; `UserTaskTests.Setting_no_variables_changes_nothing` asserts `Changed == false`). The
  processor then answers `Unchanged`, and `ToClientResult()` throws `InvalidOperationException` for `Unchanged`
  (`SurfaceTests.Unchanged_and_JobGone_never_become_client_results`). The API maps that to `internal-error` and
  writes an error log. No test sends `{}` as an admin: the only `{}` PATCH in the suite is the 403 case
  (`InstanceTests.cs:369`).
- **Why it matters.** A harmless, valid request (an admin tool that sends "no changes") gets a 500, an error log
  and a trace id. The plan's rule is that client input never ends in a 500, and K48's exhaustive switch was built
  on the wrong premise.
- **Fix.** In `ToClientResult`, `Unchanged` becomes `CommandStatus.Applied` (the command was accepted and there was
  nothing to change); `JobGone` keeps throwing. Update the summary of `CommandOutcome.Unchanged` and the
  `SurfaceTests` row; add `Patch_with_an_empty_object_is_200_and_stores_nothing` (API) and one runtime test.
  Refusing `{}` at the edge instead would leave `IProcessEngine.SetVariablesAsync` throwing for in-process callers.

**I3. A 5xx hands the raw exception to the logger (deferred minor 1). Plan-mandated; against the owner's log rule.**
- **Where.** `src/Engine.Api/Log.cs:8-12` and `Problems/EngineExceptionHandler.cs:25-28`; the same shape in
  `src/Engine.Host/Log.cs:16-20` (`PoolBudgetCheck.cs:32-35`) and in 12 methods of `src/Engine.Runtime/Log.cs`
  (Plan 2). The tests pin it: `InternalErrorTests.cs:46, 66, 83` assert that the exception with
  `Password=secret` in its message is the one the logger received.
- **What is wrong.** The owner's rule is absolute: a log never holds a password, a token or a connection string.
  An exception message is text the engine did not write, and it is the one place such a value can ride in. The
  known sources are safe today (Npgsql never prints the password; IdentityModel hides token text by default), but
  that is a property of today's dependencies, not of the design. A PostgreSQL message can also echo a data value
  (`invalid input syntax for type …: "<value>"`), which may be a customer or identity number. The runtime already
  states the right rule for traces: "The type only: messages can carry the caller's data"
  (`CommandTelemetry.cs:53`).
- **Smallest safe design.** No `Exception` object and no message text goes to a logger. One helper (for example
  `FailureSummary.Of(exception)` in `Engine.Runtime`, which Api and Host both reference) returns: the chain of
  exception type names (outer to inner), the `SqlState` when a `DbException` is in the chain, and the stack trace.
  It never reads `Message`, `ToString()` or `Data`. `UnexpectedFailure` logs it as a `{Failure}` argument; the
  trace id in the response body still links the log line to the request. A source-scan test in the style of
  `LayeringTests` ("no `[LoggerMessage]` method takes an `Exception`") makes the rule structural. The failure
  tests then assert that the log holds the type name and not `secret`.
- **Scope.** API 3001 and Host 2002 are this plan's code. The runtime's 12 sites should use the same helper in the
  same round: `JobAttemptFailed` (`Runtime/Log.cs:8-13`) logs the message of a service-task handler's exception,
  which is foreign code and the likeliest carrier of a secret in the whole product.
- **If the owner wants the messages kept for diagnosis,** the alternative is redaction by pattern
  (`password|pwd|secret|token|authorization = …`). It keeps more detail and guarantees less; I do not recommend it.

**I4. The API shows the message of a service-task handler's exception to callers.** Runtime behavior from Plan 2,
made visible outside by this branch; needs a decision before merge.
- **Where.** `src/Engine.Runtime/Jobs/JobExecutor.cs:374` builds `"{Type}: {Message}"`; it becomes the incident's
  message (`Engine.Core/Execution/Handlers/FailJobHandler.cs:10-15`) and the `message` of the history event
  (`Engine.Persistence/Outbox/HistoryPayload.cs:152-157`). The new endpoints return both:
  `IncidentEndpoints.cs:60-67` (`engine-admin`) and `InstanceEndpoints.cs:145-152` (`engine-admin` and
  `engine-service`).
- **Why it matters.** A handler usually fails because a system behind it failed, so the text is system detail by
  nature: a host name and port, an SQL error, a login name, at worst a connection string. The owner's endpoint rule
  is "no sensitive data in responses". The reader is a tenant's administrator or service client, not the operator
  who wrote the handler, and in a multi-tenant installation these are different parties. The text is also stored
  for the retention time of history.
- **Smallest fix.** The executor stores the type name only (`"HttpRequestException"`), unless the handler threw a
  new public exception that says "this text may be shown" (for example `ServiceTaskFailedException(message)`); one
  line in `IServiceTaskHandler`'s documentation says so. This adds one exported type (`SurfaceTests`).
- **Or accept it in writing** (a ruling): then `docs/operations/engine-host.md` and the XML doc of
  `IServiceTaskHandler` must say that a handler's exception message is stored and shown to `engine-admin` and
  `engine-service` callers, and must hold no secret.

### Minor (Nice to Have)

**M1. A process id that a URL path cannot carry deploys, and can then not be read or started.** *Parser part
executed.* `BpmnParser.Parse` accepts the ids `a/b`, `.` and `..` (probe). `DeploymentEndpoints.cs:89` then answers
201 with `Location: /process-definitions/a%2Fb`, which routing does not decode to `a/b`, or
`/process-definitions/..`, which is a dot segment. This is the case Task 4's fix wanted to exclude ("deployed and
never read"), and `ProcessEngine.cs:29` already says "process ids are xsd:ID", which nothing enforces. Fix: check the
process id as an XML `NCName` at deploy (`XmlConvert.VerifyNCName`), a 422. bpmn-js writes valid ids, so only
hand-written XML is affected.

**M2. The candidate-group list is not served in index order (deferred minor 2; plan-mandated, K78).**
`UserTaskStore.cs:58-63`. The GIN index holds `candidate_groups` only, so each page reads every open task of that
group name in every tenant, filters by tenant, and sorts. It is the only list whose cost does not depend on the
page size, and the only one where one tenant's data slows another tenant. It is a read, so §5.12's command p99 does
not measure it directly, but it shares the 32 connections of an API node with the commands: slow inbox reads can
hold the pool and so delay completions. Decision: Plan 5 (see the triage).

**M3. A disk fault during an upload is answered as 400 and not logged (ruling-mandated, G4).** *Reasoned.*
`DeploymentEndpoints.cs:51-54, 100-102`. ASP.NET Core buffers a file part over 64 KB in a temporary file. A full
disk or a read-only root file system (a common container hardening) fails with `IOException`, which the filter
turns into "The body is not a valid multipart form." with no log line. The operator sees every larger deployment
refused and nothing to explain it. Fix: when the failure is an `IOException` that is not an `InvalidDataException`,
log one warning (through I3's helper) before the 400; add to the operations guide that the host needs a writable
temporary directory (`ASPNETCORE_TEMP`).

**M4. A database outage writes one error log with a stack trace per request.** `EngineExceptionHandler.cs:25-28`
logs every status ≥ 500, so `503 database-unavailable` too. At the target load that is thousands of error entries
a second during the outage, when the log pipeline is needed most. Fix: log 503 as a warning without the stack, or
let Plan 5 decide after measuring.

**M5. The health endpoints are outside the API's rules, and nothing says so (deferred minor 8).**
`HealthEndpoints.cs:33-40`. `/health/ready` answers 503 as `text/plain`, `/health` answers 503 in its own JSON
shape; neither is counted in `engine.api.problems`. That is right for probes (an orchestrator reads the status
only), but it contradicts the letter of the Global Constraint. Also `/health` runs four database queries for an
anonymous caller on the API's port, one of them the outbox scan, and `/openapi/v1.json` is generated per request.
Fix: one sentence in the operations guide ("health answers in the health-check format, not as problems; do not
route `/health*` and `/openapi` from the public side, or cache them") and a one-line ruling.

**M6. The default tenant is the default behavior, and the guide does not warn a multi-tenant operator.**
`CallerResolver.cs:30-33`, `engine-host.md:44-45`. With `Auth:RequireTenantClaim` left at `false`, a client whose
token lacks the claim (a missing mapper at the identity provider) works in `default` without any sign. K60 decided
this; the guide should say "a multi-tenant installation must set `Auth:RequireTenantClaim` to `true`".

**M7. The host silently replaces a `Maximum Pool Size` written in the connection string.**
`EngineHostBuilder.cs:70-71` always fills `MaxPoolSize`, and `EngineServiceCollectionExtensions.cs:120-123` then
overwrites the keyword. `Max Auto Prepare` works the other way round (G17: the string wins over the default). The
guide (`engine-host.md:55-57`) does not mention the keyword. Fix: one sentence in the guide, or let the keyword win
as G17 does.

**M8. A keyed replay answers a caller who could not have run the command.** `TaskAccess.cs:74-82`. For a task
that is gone, the check defers to the engine, and the engine answers `Duplicate` to anyone in the tenant who sends
the same key for the same task id: 200 with the instance id. The caller needs the task id and the key, and learns
only an instance id, so I would accept it; the idempotency text ("for the whole tenant") should add "whoever sends
it".

**M9. The API spells codes in two ways.** Problem `code` values are kebab-case (`invalid-definition`); the
`errors[].code` of a deployment, an incident's `code`, a history `kind` and an instance `status` are PascalCase
(`UnsupportedElement`, `JobFailed`). Both are contract once Plan 4's modeler reads deployment errors. Decide before
that; writing "these come from the engine as they are" in the OpenAPI descriptions is enough.

**M10. The operations guide does not name the roles.** `engine-admin`, `engine-deployer` and `engine-service`
appear only in `EngineRoles.cs`; an operator who sets up the identity provider needs the K61 table in
`engine-host.md`. The guide also does not say how the listen address is set (`--urls` / `ASPNETCORE_URLS`).

**M11. Source duplication across tasks** (DRY pass D1–D6).

**M12. Test duplication across tasks** (DRY pass T1–T9).

**M13. Style leftovers** (deferred minors 7 and 10): fully qualified names at `InstanceTests.cs:268, 475, 490`,
`ShutdownTests.cs:41, 43, 53`, `ProblemShaping.cs:54`; a trailing space at `ProblemShaping.cs:17`; the test name at
`TaskTests.cs:221`.

---

## DRY pass

Method: I compared the route templates, constants and literals of the endpoint modules, every SQL text and
parameter block of the new stores, the helper methods of every new test class, and the settings each test host is
built from. I checked each row of the plan's DRY map for a second implementation.

**Already single-sourced (checked, nothing to do):** the problem pipeline (catalog, writer, shaping, counter);
`Caller`/`CallerResolver`; the policies; `EndpointConventions` on all 14 routes; `Pagination`/`PageTokens`/
`Paging.ReadAsync` on the three lists; `VariablesBinding` on start, PATCH and complete; `CommandResults`;
`InstanceSql.Find`; `HistoryStore.ReadSql`; `UserTaskStore.Columns` and `Classify`; `StorableText.IsStorable`;
`OptionChecks`; the process-key limit; the query-name constants; the test doubles (`FakeDbException`,
`UnusableClaims`, `TaskRows`).

| # | Duplication | Where | Matters? | Smallest fix |
|---|---|---|---|---|
| D1 | The route prefix `/process-definitions` and the query name `version` are written in three modules of two tasks | `DefinitionEndpoints.cs:17` (and the parameter name at `:37, :43`), `InstanceEndpoints.cs:32`, `DeploymentEndpoints.cs:89` | Moderately: a renamed route or parameter leaves a `Location` that answers 404, and no test follows the header | One internal constant for the path (and one for the query name) on `DefinitionEndpoints`, used by all three |
| D2 | The name of the database health check | `Engine.Host/HealthEndpoints.cs:16`, `Engine.Runtime/Health/EngineHealthChecksBuilderExtensions.cs:18` | Little: a mismatch stops the host at build (`HealthEndpoints.cs:27-30`) | A public constant beside `AddEngineChecks`; the host uses it |
| D3 | "The `TimeKey` or the start, as two parameters" | `UserTaskStore.cs:183-188`, `IncidentStore.cs:30-34` | Little | `Paging.AddKey(command, TimeKey? after)` |
| D4 | Limits repeated as numbers inside text | `IdempotencyKey.cs:17` ("1 to 128", "24 hours") against `CommandProcessorOptions.MaxIdempotencyKeyLength` and `MaintenanceOptions`; copied to `engine-host.md:88-94` (plan-mandated copy) | Little | One test: the description contains the constant's value |
| D5 | Small repeats in the problem texts | `ProblemCatalog.cs:101-111` and `:124-129` switch on the same statuses; "The request is not valid." at `:28` and `:34`; `TaskAccess.cs:39` repeats the title at `ProblemCatalog.cs:48` | No | Leave; drop a `detail` that only repeats the title when the file is next touched |
| D6 | A nullable `timestamptz` read inline (deferred minor 3) | `Engine.Persistence/Jobs/JobStore.cs:154` against `Pg.cs:58-59` | Little, but the helper now exists | One line |
| T1 | "Start over HTTP, expect 201, return the instance id" four times | `ApiScenarioTests.cs:27-32`, `InstanceTests.cs:40-45`, `TaskTests.cs:61-66`, `IncidentTests.cs:21-27` | Yes (owner rule: no copies across test files) | `ApiCalls.StartInstanceAsync(client, key, json, idempotencyKey)` |
| T2 | "Deploy as the deployer and expect 201" four times | `InstanceTests.cs:34-38`, `TaskTests.cs:51-58`, `IncidentTests.cs:14-19`, `DefinitionTests.cs:23-26` | Yes | One helper on `ApiTest` |
| T3 | The dispatcher resolved from the host and run once | `ApiScenarioTests.cs:54`, `InstanceTests.cs:53`, `TaskTests.cs:92` | Little | `EngineApiFactory.DispatchHistoryAsync()` |
| T4 | The same other-tenant caller | `ApiScenarioTests.cs:21`, `TaskTests.cs:23` | Little | A member of `TestCaller` |
| T5 | `Nested(depth)` | `InstanceTests.cs:31-32`, `JsonSetupTests.cs:28-29` | Little | One static helper |
| T6 | The "read every page" loop | `HistoryPagingTests.cs:28-40`, `UserTaskStoreTests.cs:40-52` | Little | One generic helper taking the read and the key function |
| T7 | The settings a test host is built from, three times (deferred minor 5); the third copy was not in the ledger | `EngineApiFactory.cs:54-58`, `HostTests.cs:35-41`, `ShutdownTests.cs:23-28` | Yes: the copies already differ (`MaxPoolSize` 8 is missing in `HostTests`) | One static list on `EngineApiFactory` (key, value), used by `UseSetting` and by both argument lists |
| T8 | Valid `AuthOptions` as literals | `AuthOptionsTests.cs:7`, `CallerResolverTests.cs:9` against `TestTokens.Issuer` / `Audience` | Little | Use the two constants |
| T9 | Wire codes as literals (deferred minor 4 is six of them) | 96 `AssertProblemAsync(status, "code")` calls in `Api/`; `InternalErrorTests.cs:35, 58, 59, 61, 67, 79` | See the triage | See the triage |

D1 and T1, T2, T7 are worth fixing now. The rest can ride along with the same test-only commit or with the next
change to each file.

---

## Deferred-minor triage

| # | Item | Status at head | Decision | Why |
|---|---|---|---|---|
| 1 | Task 8 Minor 6: a 5xx log receives the raw exception | open; pinned by `InternalErrorTests.cs:46, 66, 83` | **Fix in the final fix round** (I3) | The owner's log rule is absolute and an exception message is foreign text. Design: no `Exception` and no message to a logger; one `FailureSummary` (type chain, `SqlState`, stack trace); a source-scan guard test; API, Host and the runtime's 12 sites |
| 2 | Task 6 Minor 3: candidate-group list on the GIN index alone (K78) | open (`UserTaskStore.cs:58-63`) | **Defer to Plan 5** | Plan-mandated, a read, no wrong result and no tenant leak. The fix needs measurements: a `btree_gin (tenant_id, candidate_groups)` index removes the cross-tenant scan but not the sort; a side table gives index order but adds one written row per candidate group, against §5.12's "3–4 rows per step". Plan 5 must add an inbox read to its mix and decide (M2) |
| 3 | Task 6 Minor 7: `JobStore.cs:154` inline nullable `DateTimeOffset` | open | **Fix in the final fix round** | One line; the helper exists since Task 6 (D6) |
| 4 | Task 8 Minor A: code literals in `InternalErrorTests` | open | **Fix in the final fix round**, and decide the suite's rule once | The six sites use `ApiErrors.*`. The same literal style is in 96 `AssertProblemAsync` calls. The owner's rule says a constant where one exists, and `ProblemCatalogTests.Problem_codes_are_stable` already pins the wire values, so replacing all of them is safe and mechanical. My recommendation: do it in the same test-only commit; if the owner prefers wire literals in black-box tests, write that down as a ruling instead |
| 5 | Task 8 Minor B: `HostTests.BuildHost` repeats the factory's settings | open; a third copy in `ShutdownTests.cs:23-28` | **Fix in the final fix round** | T7: the copies already differ |
| 6 | Task 6 re-review: `TaskRows` opens its own connection | open | **Accept** | `DatabaseTest.ScalarAsync` is a protected instance method; a static helper shared by two test classes cannot call it. The SQL is parameterized and written once |
| 7 | Task 5 re-review: fully qualified names in `InstanceTests`; Task 7 re-review: the name at `TaskTests.cs:221` | open | **Fix in the final fix round** | Four lines, test-only, same commit as 4 and 5 (M13) |
| 8 | Task 3 ⚠️: `/health/ready` 503 is `text/plain` | open | **Accept, with one sentence in the guide and a ruling** | Health endpoints are probes of the host, not API operations: not in the OpenAPI document, anonymous, not counted. The constraint's wording must name this exception beside G9's (M5) |
| 9 | Task 4 re-review: an over-long process key is echoed as `elementId` | **changed by the whole-branch view** | **Fix in the final fix round** (I1) | The echo is multiplied by the number of errors, and sub-process ids have no limit at all; measured: 133 KB in, 780 MB of heap |
| 10 | Task 2 Minors 3–4: fully qualified names in `ShutdownTests`; the implicit retries count | open | **Fix** the three names with item 7; **accept** the retries count | The `(3, 0)` at `ShutdownTests.cs:50` is explained by the comment above it |

---

## Declined to judge

- The BPMN semantics, the commit path, the job executor and the outbox: Plans 1 and 2 own them. I read only their
  hunks in this range and the paths the API calls.
- Recorded decisions with a stated cost: K57 (health anonymous, lag not in readiness), K60 (default tenant), K61
  (a normal user cannot start a process or read an instance), K74 (keyset paging, no page numbers), K75 (a group
  list includes assigned tasks, so members see each other's user ids), K76 (a claim writes no history), K77 (a
  claim survives a refused completion), K81 (no key on deploy and claim), G20 (every transient database failure is
  a 503), Q6 (hand-written parameterized SQL in Persistence).
- An unreachable identity provider. In the decompiled `JwtBearerHandler` 10.0.15 the configuration manager is
  handed to the token handler, which (by my knowledge of IdentityModel, not executed) logs a failed metadata read
  and fails the validation: every token then gets 401 `unauthenticated`, not a 500. Readiness does not show it.
- Real identity providers: how Keycloak or Entra ID shape `roles` and `groups`, and the groups-overage case.
- What the ASP.NET Core and Npgsql meters and activities really emit (the pre-flight did not observe them either).
  One point to check there: whether the request activity carries the query string, which holds `assignee` values.
- TLS, forwarded headers, CORS, rate limits and request timeouts: none is configured by the host; they belong to
  the deployment and to Plan 4.
- Whether routing's own media-type check answers before `DeploymentEndpoints.IsMultipartForm`: either way the
  answer is the same 415 problem.
- History rows of one instance written out of order by two dispatchers while a client pages: history is
  asynchronous by design (spec §5.4).
- The Docker (Testcontainers) path: not run here; this machine uses `ENGINE_TEST_POSTGRES`.
- The flaky `HostTests` root cause: taken from the investigation; not reproduced.
- Measured throughput and latency: Plan 5.

---

## Recommendations

### For the final fix round

1. One `fix(core)` commit: I1 and M1 (id limit, error limit, no id in the message, `NCName` for the process key;
   CONTRACT.md).
2. One `fix(runtime)` commit: I2 (`Unchanged` → `Applied`), and I4 if the owner chooses the code fix.
3. One commit for I3 (the helper, the three `Log.cs` files, the guard test, the changed failure tests) with M3's
   warning and, if wanted, M4.
4. One test-only commit: T1, T2, T7 and the rest of the T rows, deferred minors 4, 5, 7, 10, and D6.
5. One docs commit: M5, M6, M7, M8, M10, and I4's text if it is accepted instead of fixed.

### For Plan 4 (modeler)

1. The API sets no CORS policy. A modeler served from another origin needs one (with `Location`,
   `Idempotent-Replayed` and `Retry-After` exposed) or a same-origin proxy.
2. `GET /me` tells the page which roles the token has; `POST /deployments` answers 422 with
   `errors[] { elementId, code, message }`, bounded after I1. Decide M9 before the page reads `errors[].code`.
3. A non-admin must put their own user id in the URL (`GET /tasks?assignee=<id>`), so user ids land in proxy
   access logs. If user ids are personal numbers, consider an alias such as `assignee=me` (additive).

### For Plan 5 (load test)

Counted from the code, per completion by a non-admin (50 % of the load mix): one read of the task
(`TaskAccess.cs:74`), plus the claim for an unassigned task (one or two statements), then the engine's three round
trips. That is 4 to 6 round trips and 3 to 5 pool rents where Plan 2 counted 3 and 2.

1. Measure the completion p99 with this path. If it misses 50 ms, let the engine check the assignee in its own
   load of the task (the row is read there anyway), so the API's read disappears.
2. Add inbox reads to the mix: `?assignee=` and `?candidateGroup=` with group names shared by many tenants (M2).
3. Pool exhaustion: Npgsql waits `Timeout` (15 s by default) for a free connection before it fails. Decide a short
   timeout for API nodes, so that a full pool is a fast 503 and not a 15 s wait; check the "Sizing" line of the
   pool formula against the rents counted above.
4. Run one scenario with the database stopped: the 503 rate, the log volume (M4), the recovery.
5. Measure a 4 MiB deployment (parse time and memory) after I1, and many versions of one key: the definition
   cache has no bound (Plan 2 M11) and the API puts no quota on deployments.
6. Decide the limits the host does not set: concurrent connections, request and header timeouts, a rate limit per
   tenant.
7. Look at one exported trace: confirm that no query string, token or variable value is in it.

---

## Assessment

**Ready to merge?** With fixes.

**Reasoning:** No Critical issue: tenant isolation, authorization and the claim are correct by construction and
pinned through real HTTP, and the suite is green at head. Four things should be settled first: a small deployment
can exhaust a node's memory (I1, measured), an empty PATCH answers 500 (I2), exception text reaches the log
against the owner's rule (I3, the fix is small and structural), and handler exception text reaches API callers
(I4, fix or a written acceptance). All four are small, local changes.

Counts: Critical 0 / Important 4 / Minor 13. DRY items: 15.
