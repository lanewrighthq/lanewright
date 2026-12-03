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

## Controller rulings (binding; they override the plan text wherever they differ)

All of `.superpowers/sdd/2026-11-29-engine-api/rulings.md` binds this task (Q0–Q7). The ones that change this task's text, in full (G1 and G11 also name Task 6; here they apply to `PageQuery` and `StartRequest`):

**G1 — Tasks 5, 6 and 7: the OpenAPI document is a 500 while an `[AsParameters]` record has a validation attribute on a positional parameter.**
- Evidence: the plan declares `PageQuery(string? Page, [Range(1, int.MaxValue)] int? PageSize)` (plan:768) and `TaskListQuery([MaxLength…, Storable] string? Assignee, …, [Range(1, int.MaxValue)] int? PageSize)` (plan:906–909), both bound with `[AsParameters]`.
- Probe: with Microsoft.AspNetCore.OpenApi 10.0.15, `GET /openapi/v1.json` throws `InvalidCastException: Unable to cast 'System.Attribute[]' to 'IEnumerable<ValidationAttribute>'`. The throw is at `CustomAttributeExtensions.GetCustomAttributes[T](ParameterInfo)` ← `JsonNodeSchemaExtensions.ApplyParameterInfo`, and the request ends as a 500.
- The same `[AsParameters]` record without attributes works. So do `[Range]` on a plain query parameter and `[MaxLength]` on a JSON-body record's parameter.
- Every test in Task 7's `OpenApiTests` fails, and the production document is down.
*Ruling:* "In a record bound with `[AsParameters]` (`PageQuery`, `TaskListQuery`), every validation attribute takes the `property:` target, for example `[property: Range(1, int.MaxValue)] int? PageSize` and `[property: MaxLength(EdgeLimits.MaxNameLength), Storable] string? Assignee`. `StorableAttribute` keeps `AttributeTargets.Property | AttributeTargets.Parameter`. JSON-body records (`StartRequest`, `CancelRequest`) and plain handler parameters keep parameter targets. Task 7's `Document_is_served_anonymously` is the guard."
*Verified:* with `[property: …]`, and also with a class with `init` properties, the document is 200. Validation still refuses `pageSize=0`, a too-long assignee and `a%00` with 400, and accepts `pageSize=3`.
*If wrong:* none; the attributes keep their meaning.


**G5 — Tasks 3 and 5: validation `errors` keys are C# member names, not JSON names.**
- Evidence: `Cancel_needs_a_reason_within_the_cap` expects "errors.reason" (plan:851).
- Probe: `{"errors":{"Reason":["The Reason field is required."]}}` and `{"errors":{"BusinessKey":[…]}}`, with camelCase web JSON options configured. A query parameter keeps its own name (`version`).
- The body fields the client sends are camelCase, so the keys do not match what the client wrote.
*Ruling:* "`ProblemShaping.Customize` rewrites the keys of `HttpValidationProblemDetails.Errors` with `JsonNamingPolicy.CamelCase`. This is the one place, so the keys name the JSON members the client sent (`reason`, `businessKey`, `pageSize`). Tests assert the camelCase key."
*If wrong:* a second key spelling can appear only for a member whose JSON name differs from its camelCased C# name, and the contracts have none.


**G6 — Task 5: `PATCH /process-instances/{id}/variables` with the body `null` reaches `SetVariablesAsync(null)` → 500.**
- `VariablesBinding.TryRead`: "null stays null" (plan:764). The PATCH body is a `JsonElement` (plan:800), and a JSON `null` body binds as `ValueKind.Null`, not as a missing body.
- `ProcessEngine.SetVariablesAsync` throws `ArgumentNullException` for null (ProcessEngine.cs:51), so a client's `null` becomes `internal-error` with an error log. That is against the plan's rule that client input never gives a 500.
*Ruling:* "`VariablesBinding.TryRead` takes `bool required`. With `required: true` (the PATCH body), a missing or `null` value is `invalid-request` "The body must be a JSON object."; with `false` (start, complete), `null` stays null. Add a `null` row to `Unusable_variables_are_400_and_store_nothing` for the PATCH."
*If wrong:* none.


**G11 — Tasks 5 and 6: a body-less `POST …/start` or `POST /tasks/{id}/complete` is a 400.**
- `StartRequest` and `CompleteRequest` are required body parameters. Spec §5.9 shows bodies whose members are all optional, and a completion without variables is common.
- Minimal APIs answer an empty body with a 400 "Required parameter".
*Ruling:* "Both bodies are optional: `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StartRequest? body` (and `CompleteRequest?`). A missing body means no variables and no business key. Add one body-less row to `Start_is_201…` and to `Completing_an_unassigned_task_claims_it`."
*If wrong:* clients must send `{}`; nothing else changes.


**G16 — Task 5: the idempotency text promises a fixed 24 hours.**
- `IdempotencyKey.Description` (plan:807) says "for 24 hours … After 24 hours the key may be used again".
- The retention is `MaintenanceOptions.IdempotencyRetention` (configurable, default 24 h), and keys are deleted by the maintenance loop (hourly, worker role only). So a key lives between 24 and about 25 hours by default, and forever in a cluster without a worker node.
*Ruling:* "The text says 'for at least 24 hours (the default of `Engine:Maintenance:IdempotencyRetention`); after that the key is forgotten when the maintenance runs, and may be used again'. `docs/operations/engine-host.md` notes that only worker nodes expire keys."
*If wrong:* none.


**G19 — Task 5: `InstanceSql.Find` reads the state's JSON layout in SQL.**
- `state -> 'variables'` relies on the camelCase member name of `InstanceState` (InstanceStateSerializer.cs:35), outside `InstanceStateSerializer`'s schema-version check (CONTRACT 8).
- Shared with `FindAsync`, it also reads variables on the runtime's missing-row path.
*Ruling:* "Accepted. The SQL text carries a comment naming `InstanceStateSerializer` and `schemaVersion` 1. `InstanceQueriesTests.Active_instance_has_its_variables` is the guard. `FindAsync` ignores the column: the missing-row path is cold, and for an ended instance the column is NULL."
*If wrong:* a state schema change must update one SQL text, and the test catches it.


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

- **Tasks 1–4 are done.** Reuse what exists: the problem pipeline and `ApiProblem` (Task 3; `ProblemShaping` already camel-cases validation keys per G5, so `errors.reason` is what the test asserts), `EndpointConventions.EngineQuery`, `EdgeLimits`, `BodyLimit`, `JsonSetup`, `ProcessKeyRouteConstraint` and the definition endpoints (Task 4), the test helpers (`TestTokens`, `TestCaller`, `ApiCalls`). Read the current files before you change them. `EngineErrorCode.IdempotencyKeyReused` maps to 422 `idempotency-key-reused` (Tasks 1 and 3); the runtime already refuses an empty or over-long key with `InvalidInput`.
- **G16 overrides "copy fixed":** `IdempotencyKey.Description` and the "Idempotency-Key" section of `docs/operations/engine-host.md` use the plan's text with G16's wording for the time ("for at least 24 hours (the default of `Engine:Maintenance:IdempotencyRetention`); after that the key is forgotten when the maintenance runs, and may be used again"), and the doc notes that only worker nodes expire keys. Everything else in the text stays as the plan writes it.
- **G1 for this task:** `PageQuery(string? Page, [property: Range(1, int.MaxValue)] int? PageSize)`. Task 7's `Document_is_served_anonymously` will guard it; until then nothing tests it, so get it right now.
- **G11 for this task:** `StartRequest` is an optional body (`[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StartRequest? body`); add the body-less row to `Start_is_201…`. (`CompleteRequest` is Task 6's.)
- **Computed test rows** (129 × 'k', variables nested 40 deep, a 1001-character reason, a 300 000-character variable) cannot be constants: put those rows in a `MemberData` (Global Constraints, Tests). Lone surrogates, if any, are built from char codes (xunit turns them into U+FFFD in `[InlineData]`).
- **Test commands:** as G8. Step 2's filter: `-class "*.InstanceQueriesTests" -class "*.HistoryPagingTests" -class "*.InstanceTests"`. Step 4 also needs Plan 2's `InstanceStoreTests` and `HistoryTests` green (the full run covers them).
- **Ruling Q8 (after Task 3's review):** every problem goes through the API's own `ProblemWriter` (always problem+json, counted once); a `BadHttpRequestException` (binding, body size, media type) gets a fixed `detail` per status from `ProblemCatalog.DetailFor`, never the framework's message, so assert codes and fixed details, not framework wording. Endpoint-built details through `ApiProblem` are fine. `ApiProblem` refuses extension names that collide with the problem's own members. The role policies also require an authenticated user.
- **After Task 4 (`879f44d` + fix `ee3a7f6`):** the process-key limit is `BpmnParser.MaxProcessKeyLength` (Engine.Core), and `EdgeLimits.MaxProcessKeyLength` points to it; do not add another. `ApiCalls.JsonAsync` is the one helper that reads a JSON response body in tests; use it, do not write a local copy. `MapEngineApi` reads options once and passes limits into each area's `Map` (no service-provider lookups inside `Map`).
