# Task 5 review (Sonnet / high) — ee3a7f6..150791e

**Task quality: Needs fixes (one small fix).** Critical: none. Important: 1.

## Spec compliance: ✅
- Idempotency key passed through, never interpreted; `CommandResults.MarkReplay` adds `Idempotent-Replayed: true` only on `Duplicate`; replay tests compare body and `Location` byte for byte.
- `VariablesBinding.TryRead` (`JsonNode.Parse`, `AllowDuplicateProperties=false`) is the only way in. G6 (`null`, `[1]`, `"text"`, `7`, no body; fixed detail; no `UnexpectedFailure`), G11 (body-less start row), G5 (`errors.reason`), G1 (`[property: Range(1, int.MaxValue)]` with a remark), G16 (wording in `IdempotencyKey.Description` and the doc; worker-only expiry in the doc).
- One SQL text per query: `HistoryStore.ReadSql` serves `ReadAsync` and `ReadPageAsync`; `InstanceSql.Find` serves `FindAsync` and `GetAsync`.
- Tenant only from `Caller`; foreign = missing (404) for GET, history, cancel, PATCH; no Npgsql/Dapper in Api; `Unchanged`/`JobGone` impossible by type.
- Implementer's points judged: `Pg.Integer(int?)`, `JsonText`, `IdempotentCommand` earn their place; `PageTokens` strictness sound (token carries only `(version, ordinal)`, query always bound to tenant and instance); `Paging.ReadAsync` adding `limit + 1` is cleaner, callers consistent; 413 at the default 1 MiB acceptable.
- ⚠️ `Engine:Maintenance:Interval` hourly — controller checked: `MaintenanceOptions.cs:6` `TimeSpan.FromHours(1)` ✅. ⚠️ `Base64Url` error type for a 4n+1 length (Minor 7). ⚠️ `[Range]` actually running (Minor 2).

## Important
1. `InstanceEndpoints.cs:313`, `InstanceSql.cs:~20-25`: every history page checks existence through `FindAsync`, which now runs the shared `InstanceSql.Find` incl. `(state -> 'variables')::text`: up to 256 KiB extracted, sent and dropped per page of a polled endpoint. Breaks G19's premise ("the missing-row path is cold"); the new "this lookup is rare" comment is false.

## Minor
1. `InstanceSql.cs`: G19 wants the comment inside the SQL text (naming `InstanceStateSerializer` and `schemaVersion` 1), not only in XML remarks.
2. `Pagination.cs:657`, `InstanceTests.cs:~1628`: the `< 1` check duplicates `[Range]`; `pageSize=0`/`-3` rows assert no detail, so removing the attribute breaks nothing.
3. `Paging.cs:1062`: `limit + 1` overflows at `int.MaxValue`.
4. `InstanceEndpoints.cs:272` repeats the `"/process-instances/"` literal that `InstancePath` holds.
5. `HistoryStore.cs:820` `Paging.Paging.ReadAsync`: plan-mandated name, cosmetic.
6. `history_event` has no unique `(tenant, instance, version, ordinal)` (partitioned by `at`); keyset order is total only because the dispatcher writes each pair once. Note the assumption.
7. Token tests thin: add `bnVsbA` (null), unknown member, wrong type, 4n+1 length.
8. `Json_body_over_the_limit_is_413` hard-codes `1_200_000`; derive from `ApiOptions` default.
9. No API test for a business key over `EdgeLimits.MaxBusinessKeyLength` (`[MaxLength]` on `StartRequest`); NUL in reason/key is runtime-owned.
10. `InstanceTests.cs:1240` fully qualified `DispatchResult`.
11. Variables come back in jsonb key order; one sentence in the `InstanceResponse.Variables` doc.

## Controller decision (fix round, one commit; then a narrow re-review, Sonnet / low)
- Important 1: `InstanceQueries.ExistsAsync(tenantId, instanceId)`, a parameterized existence query over the same two sources as `InstanceSql.Find` that reads no state. History reads the page first and calls `ExistsAsync` only when the page has no items (history is tenant-filtered, so a non-empty page already proves the instance is the caller's). The "rare" comment true again; tests: unknown, foreign, no-events-yet, beyond-the-end token.
- Minors 1, 2 (test asserts `errors.pageSize` on the `0` and `-3` rows; the duplicate `< 1` branch in `Pagination` goes, `Paging`'s guard stays the internal check), 3, 4, 6 (one comment line on `ReadSql`), 7, 8, 9 (over-long business key → 400 `errors.businessKey`), 10, 11.
- Minor 5: left (plan-mandated name).

## Fix-round re-review (Sonnet / low) — 150791e..bd6a304

**Verdict: Approved**

- ✅ Important 1: `InstanceSql.cs` `Exists`/`ExistsAsync` is parameterized, tenant-filtered, uses the same two sources as `Find`, and reads no state. `InstanceEndpoints.cs` `HistoryAsync` reads the page first and calls `ExistsAsync` only when `Items.Count == 0`. `HistoryStore.ReadSql` filters by `tenant_id` AND `instance_id`, so a non-empty page proves ownership; no race (an instance that has just ended is still in the summary table). The "rare" comment on `FindAsync` is now true.
- ✅ Important 1 tests: unknown 404 (`InstanceTests.cs` ~504), foreign tenant 404 (existing, line 352), no events yet and beyond-the-end token (empty 200, ~482), `Exists_...` at the persistence level. Note: these would also have passed on 150791e (the fix changes cost, not behaviour); they are regression guards, not RED tests.
- ✅ Minor 2: `Pagination.TryResolve` keeps only `limit > MaxPageSize`; `PageQuery` has `[Range(1,int.MaxValue)]`, and `Paging.ReadAsync` still throws for `< 1`, so no value < 1 reaches SQL. Rows `0` and `-3` assert `errors.pageSize`. (That assertion would also have passed before; it only documents where the 400 comes from.)
- ✅ Minor 3: `Paging.cs` `ThrowIfGreaterThanOrEqual(limit, int.MaxValue)` makes `limit + 1` safe; test `A_limit_without_room_for_the_extra_row_is_refused`.
- ✅ Minors 1, 4, 6, 7, 8, 10, 11: doc/comment/constant/token-row changes are in the diff and look right (`InstancesPath` constant, `ReadSql` comment, extra bad-token rows, `MaxRequestBodyBytes + 1` body, Variables doc, SQL comment in `Find`, `using` for `DispatchResult`).
- ✅ Minor 9: `Business_key_over_the_cap_is_400` asserts `errors.businessKey` and no row written; it fails if the `[MaxLength]` goes.
- No new findings: no second SQL for the same job (`Find` and `Exists` differ in purpose), no swallowed exception, no echo of raw input in details.
- Minor (new): `InstanceTests.cs` uses fully qualified names (`Engine.Api.Http.EdgeLimits`, `Engine.Api.ApiOptions`, `Engine.Persistence.Paging.HistoryKey`) in new tests while a `using` for `Engine.Api.Http` already exists; style only.
