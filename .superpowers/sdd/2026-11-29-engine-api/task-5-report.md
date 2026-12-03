# Task 5 report: instance endpoints, Idempotency-Key, paging

Commit: `150791e` (`feat(api): instance endpoints, Idempotency-Key and paging`), on `claude/bpmn-project-review-4debd3`; `src/`, `tests/` and `docs/operations/` only (25 files, +1371/-45).

## Changes
- Persistence: `Paging/Page.cs` (`TimeKey`, `HistoryKey`, `Page<T>`), `Paging/Paging.cs` (internal `Paging.ReadAsync` adds the LIMIT parameter as limit + 1 and trims the extra row into `HasMore`; `Paging.Start`), `Instances/InstanceSql.cs` (`Find`, the one query, plus the shared `InstanceRow` with `ToView()` and `FindAsync(dataSource, ...)`), `Instances/InstanceQueries.cs` (`InstanceDetails`, `GetAsync`), `History/HistoryStore.cs` (one SQL text: `(instance_version, ordinal) > ($3, $4) ... LIMIT $5`; `ReadAsync` passes (0, -1) and a NULL limit; `ReadPageAsync`), `Pg.Integer(int?)`. `PostgresInstanceStore.FindAsync` now calls `InstanceSql.FindAsync`; its private `InstanceRow` is gone.
- Api: `Http/{IdempotencyKey,CommandResults,VariablesBinding,IPageQuery (IPageQuery + PageQuery),PageTokens,Pagination,JsonText}.cs`, `Endpoints/{InstanceEndpoints,IdempotentCommand}.cs`, `Contracts/{Instances,Paging}.cs`; `EndpointConventions.EngineCommand`; `EngineApiExtensions` registers `InstanceQueries` and maps the module.
- Docs: `docs/operations/engine-host.md`, new section "Idempotency-Key" (G16 wording; only worker nodes expire keys).
- Tests: `InstanceQueriesTests` (4), `HistoryPagingTests` (5 cases), `InstanceTests` (45 cases), `ApiCalls.SendJsonAsync`.

## Rulings and notes
- G1: `PageQuery(string? Page, [property: Range(1, int.MaxValue)] int? PageSize)`. `StartRequest`/`CancelRequest` keep parameter targets. Not exercised by an OpenAPI test yet (Task 7's guard).
- G5: used as is; `Cancel_needs_a_reason...` asserts the camelCase `errors.reason`.
- G6: `VariablesBinding.TryRead(element, field, required, ...)`; PATCH uses `required: true` with field `body` -> "The body must be a JSON object."; rows `null`, `[1]`, `"text"`, `7` and no body, each asserting nothing stored and no `UnexpectedFailure` log.
- G11: `[FromBody(EmptyBodyBehavior = Allow)] StartRequest?`; `Start_is_201...` is a Theory with a body-less row and a `null`/`null` row.
- G16: `IdempotencyKey.Description` carries "for at least 24 hours (the default of `Engine:Maintenance:IdempotencyRetention`)" and, as the last sentence, "After that time the key is forgotten when the maintenance runs, and may be used again." The doc section is the same text plus the worker-nodes note and the 400 for an unusable key.
- G19: the SQL carries a remark naming `InstanceStateSerializer` and schema version 1 (XML doc of `InstanceSql.Find`); `Active_instance_has_its_variables` is the guard; `FindAsync` ignores the column.
- G8/Q5: tests run on the local server (`ENGINE_TEST_POSTGRES`), `-maxThreads 3`.
- Q8: every problem goes through `ApiProblem`; no second writer.
- Hard requirement 1: `StartRequest` has no id; `Start_body_with_an_instance_id_is_400` asserts 400 `invalid-request` and 0 rows in `process_instance` + `instance_summary`.
- Review focus: the key is passed unchanged (`Unusable_key_is_400` shows the runtime's `InvalidInput`, also for an empty header value); a replay answers the first status and body plus `Idempotent-Replayed: true` (start 201 with the same `Location`, cancel 200; body compared as text); variables enter the engine only through `JsonNode.Parse` in `VariablesBinding`; one SQL text per query.

## Decisions the brief did not settle
- History of an unknown or foreign instance is 404 `instance-not-found` (checked with `IInstanceStore.FindAsync` after the paging arguments are validated); an instance with nothing dispatched yet is an empty 200 page. Tested.
- `PageTokens` makes every member of the key required (a `DefaultJsonTypeInfoResolver` modifier) and refuses unknown members: STJ builds a struct through its default constructor, so `e30` (`{}`) otherwise decoded to the zero key (found by `Bad_paging_is_400("?page=e30")`; `RespectRequiredConstructorParameters` did not help for a struct).
- `VariablesBinding` parses with `AllowDuplicateProperties = false` and answers `invalid-request` on a `JsonException`, as the guard of the only way in (the body's own parse already refused the duplicate row).
- `Paging.ReadAsync` adds the limit parameter itself (limit + 1) instead of expecting the caller to; the command's SQL ends with `LIMIT $n` for the next parameter.
- `Json_body_over_the_limit_is_413` sends a 1.2 MB body against the default 1 MiB limit instead of lowering `Api:MaxRequestBodyBytes` to 4096: `Patch_that_outgrows_the_state_cap_is_422` needs a 300 000-character body in the same class (`Settings` are per class).
- `InstanceTests.History_is_paged` completes the task with `{approved: true}` (11 events, 6 pages of 2); without variables the history has 10 events.

## RED evidence (Step 2)
- `InstanceQueriesTests` and `HistoryPagingTests`: compile errors (`InstanceQueries`, `Page<>`, `Engine.Persistence.Paging` missing). A behavior-level stub was not made.
- `InstanceTests` with the two persistence test files set aside: `-class "*.InstanceTests"` -> Total 45, Failed 45 (`Expected: Created / Actual: NotFound` x31; `Expected "instance-not-found" / Actual "not-found"`; `Expected 422, got 404 ... "not-found"`: every route unmapped).
- First green attempt: Total 54, Failed 4: two `HistoryPagingTests` and `History_is_paged` (my count of 11 events was 10 without completion variables), and `?page=e30` (200 instead of 400). Fixed as above; then 54/54.

## Verification
| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 918 passed, 0 failed |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3 -class "*.InstanceQueriesTests" -class "*.HistoryPagingTests" -class "*.InstanceTests"` | `ENGINE_TEST_POSTGRES` local PG 18, `-maxThreads 3` | Total 54, 0 failed, 0 errors |
| `Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` (full, includes `InstanceStoreTests`, `HistoryTests`) | same | Total 741 (687 + 54), 0 failed, 0 errors; ~313 s tests; process exited normally, no run left databases behind |

## SuppressMessage
None.

## Unsure / not done
- G1 (`[property: Range]` on `PageQuery`) is untested until Task 7's OpenAPI test; I did not probe `/openapi/v1.json` here (no OpenAPI package wiring yet in this task's scope).
- `Paging.Start` and `TimeKey` have no user yet (Tasks 6 and 7); they are covered only by compilation.
- `HistoryAsync` reads the whole instance row (including variables) for the existence check, per the shared `InstanceSql.Find`; cheap for the page rate expected, but a lighter existence query is possible if reviewers object.
- The bash tool failed to parse some heredocs again; those files were written with the file tools.

## Fix round

Commit: see `git log` (`fix(api): Task 5 review follow-ups`), src/ and tests/ only.

- Important 1: `InstanceSql.Exists` + `InstanceQueries.ExistsAsync` (two `EXISTS`, no state read). History reads the page, then calls `ExistsAsync` only when the page is empty. Tests: unknown -> 404, foreign tenant -> 404 (existing), no events yet -> empty 200, token beyond the end -> empty 200, `ExistsAsync` for active/ended/foreign/unknown.
- Minor 1: G19 comment is now a `--` comment inside `InstanceSql.Find`. Minor 2: `pageSize=0`/`-3` assert `errors.pageSize`; the `< 1` branch is gone from `Pagination`. Minor 3: `Paging` refuses `limit >= int.MaxValue` (test). Minor 4: `InstancesPath` constant; `Location` and `InstancePath` both use it. Minor 6: comment on `HistoryStore.ReadSql`. Minor 7: token rows `bnVsbA`, an unknown member, a wrong member type, a 5-character string: all 400 with the fixed text and no `UnexpectedFailure`; `Base64Url` needed no filter change. Minor 8: 413 body is `new ApiOptions().MaxRequestBodyBytes + 1`. Minor 9: business key over the cap -> 400 `errors.businessKey`. Minor 10: `using` for `DispatchResult`. Minor 11: doc sentence on jsonb key order. Minor 5 left.

| Command | Result |
|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | 918 passed |
| Integration full (`ENGINE_TEST_POSTGRES`, `-maxThreads 3`) | Total 750 (741 + 9), 0 failed, 0 errors; process exited normally, no leftover databases |
