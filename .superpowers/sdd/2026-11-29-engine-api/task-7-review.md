# Task 7 review (Sonnet / low) — e5fc49c..e689bd2

**Task quality: Approved.** Critical: none. Important: none.

## Spec compliance: ✅
- Files list complete; package `Microsoft.AspNetCore.OpenApi` 10.0.15, central version, the only new one.
- Document mapped outside the route group with `AllowAnonymous`; Bearer declared and required on every operation without `IAllowAnonymous`; `Only_the_document_is_anonymous` shows no other route is open; `Caller` absent (exact parameter-name lists).
- Idempotency text is `IdempotencyKey.Description` (`OpenApiSetup.cs:398`), not a copy; commands and non-commands checked for the header both ways.
- Q8: `Every_operation_has_an_id_security_and_problem_responses` asserts every ≥ 400 response has exactly `application/problem+json`; not vacuous.
- G14: `IncidentView` / `IncidentResponse` separate, one `ToResponse` (`IncidentEndpoints.cs:168`). Retry through `EngineCommand` + `RetryIncidentAsync`, `Keyed_retry_replays` asserts the replay header. List admin-only, tenant-filtered, one SQL text from `Paging.Start`; `ListSql` matches `incident_created (tenant_id, created_at, id)` (`0001_initial.sql:86`).
- G1 point: `[FromQuery(Name = …)]` keeps binding case-insensitive (no change for clients); `[property:]` attributes kept; `pageSize` errors key still asserted (`InstanceTests.cs:461`). Literals needed because an attribute argument cannot be a camel-cased `nameof`.
- ⚠️ OpenAPI 3.1.1 asserted as `StartsWith("3.1")` (brief allows); RED evidence not inspected; `/incidents/not-a-guid/retry` → 404 taken from the test.

## Minor
1. `IPageQuery.cs:23-24`, `Tasks.cs:18-19`: the query names `page`, `pageSize`, `assignee`, `candidateGroup` are literals, repeated in `OpenApiTests.cs:773-775` and `InstanceTests.cs:461`.
2. `Tasks.cs:18-19`: no test that a too-long `assignee`/`candidateGroup` gives a camelCase `errors` key (the `[FromQuery(Name)]` change touches this path).
3. `OpenApiSetup.cs:350`: `Info.Version = DocumentName` couples the document name `v1` and the version.
4. `IncidentEndpoints.cs:136`: route literal like the other modules; no action.

## Controller decision (small fix round, one commit; then a narrow re-review, Sonnet / low)
- Minor 1 (owner rule: no magic strings where a constant can exist): `const string` names in one place each (`PageQuery` for `page`/`pageSize`, `TaskFilter` for `assignee`/`candidateGroup`), used by the `[FromQuery]` attributes and by the tests.
- Minor 2: one `TaskTests` row each for an over-long `assignee` and `candidateGroup` → 400 with the camelCase `errors` key.
- Minor 3: the version gets its own constant.
- Minor 4: no action.

## Fix-round re-review (Sonnet / low) — e689bd2..e2e27bf
Verdict: Approved.
- Minor 1 ✅ `PageQuery.PageName/PageSizeName` (IPageQuery.cs:27,30) and `TaskFilter.AssigneeName/CandidateGroupName` (Tasks.cs:22,25) are used by the `[FromQuery]` attributes and by all four test files. No bare query-name literal is left in `src/` or those tests; the remaining `"assignee"` hits are JSON members or BPMN names (TaskTests.cs:131,138,282,305; Core/Persistence). `[property: ...]` validation attributes are unchanged.
- Minor 2 ✅ TaskTests.cs:218-229 (2 rows) asserts 400 `invalid-request` and the `errors` key with `MaxNameLength + 1`. It guards the key a client sees, so it still has value, even though removing `Name` would not turn it red.
- Minor 3 ✅ OpenApiSetup.cs:17 `DocumentVersion` is separate from `DocumentName` (used at line 30).
- No query string changed meaning: `Bad_paging_is_400` and the other rows keep the same values, only the names are now constants.
- Minor (new): TaskTests.cs:221 test name "names the member the client wrote" claims a little more than it proves (the key is camel-cased from the C# member either way). Consider "Overlong_filter_is_400_under_its_camelCase_key". Optional.
