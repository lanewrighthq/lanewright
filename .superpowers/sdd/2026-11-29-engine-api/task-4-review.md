# Task 4 review (Sonnet / medium) — c84115d..879f44d

**Task quality: Approved.** Critical: none. Important: none.

## Spec compliance: ✅
- Decoding strict and BOM-tolerant (`DeploymentEndpoints.cs:183`; fixed 400 text `:186-189`); UTF-8 BOM and UTF-16 LE BOM give 200 `isNewVersion` false; invalid bytes `3C C3 28` → 400.
- G4: `IsMalformedForm` (`:213-215`) excludes `BadHttpRequestException`, ignores aborted requests; malformed-form test covers no boundary and a truncated chunked body, with no `UnexpectedFailure` log.
- Size: `BodyLimit` read at map time; `MultipartBodyLengthLimit = Math.Max(default, MaxDeploymentBytes)`; the endpoint limit overrides the JSON limit; no fallback middleware needed (K67 confirmed).
- 422 with every error in order through one `ToResponse`; 201 + `Location`; repeat 200.
- `DefinitionCatalog`: one shared tenant-filtered parameterized SQL through `Pg`; G14 (separate types, one mapping); route constraint uses `EdgeLimits.MaxProcessKeyLength` + `IsStorable`; G9 `p%00` row; `application/xml; charset=utf-8`; `Caller` first; policies `Deploy`/`ReadDefinitions`; streams disposed.
- Implementer's points: the cast is safe (Minor 1); two `file` parts / other name / text field named `file` → 400, an extra part beside one `file` part is ignored (untested); 413 holds for Content-Length (chunked over the limit untested); `DefinitionCatalogTests` had no behavior-level RED.
- ⚠️ Not verifiable from the diff: whether deploy limits the process key length; keys with escaped characters in `Location`; an empty file.

## Minor
1. `DeploymentEndpoints.cs:144`: `((IEndpointRouteBuilder)api).ServiceProvider` is a hidden dependency; pass the limit in from `MapEngineApi`.
2. `DeploymentEndpoints.cs:158`: `HasFormContentType` accepts `application/x-www-form-urlencoded` (→ 400 instead of 415).
3. `DeploymentEndpoints.cs:174`: extra parts beside one `file` part are silently accepted; untested.
4. `DefinitionTests.cs:479`: only `MediaType` asserted, not `charset=utf-8`.
5. Test gaps: empty file/form; chunked body over the limit; a 255-character key; 401 on definition endpoints; tenant from the token at API level.
6. `DefinitionTests.cs:449` / `DeploymentTests.cs:575`: `JsonAsync` duplicated (owner DRY rule).
7. Process: no behavior-level RED for `DefinitionCatalogTests`.

## Controller check of the ⚠️ key length
`process_definition.key` is `text` (`0001_initial.sql:4`) and the validator has no length rule. So a process id of 256+ characters deploys but can never be read through the API (the route constraint stops at 255), and one over ~2700 bytes exceeds the btree row size of the `(tenant_id, key, version)` unique index → PostgreSQL 54000 → a 500 on deploy. Client input must never give a 500.

## Controller decision (fix round, one commit; then a narrow re-review, Sonnet / low)
- **Key length:** one limit, owned by the engine: a constant in `Engine.Core` (the process key limit, 255) checked at deploy (a `ParseError` → 422 `invalid-definition`); `EdgeLimits.MaxProcessKeyLength` uses that constant. Core test + API test (256-character id → 422; 255 deploys and reads back).
- Minor 1 (pass the limit in), Minor 2 (only `multipart/form-data`; urlencoded → 415, tested), Minor 3 (pin "one `file` part, other parts ignored" with a test), Minor 4 (assert the charset), Minor 6 (one `JsonAsync` in `ApiCalls`).
- Minor 5 partly: empty file (and empty form) tests; a chunked body over the limit → 413 with nothing stored; a key with non-ASCII letters round-trips through `Location`. The 401 and tenant-from-token cases stay with Task 8 (matrix, `Tenants_are_isolated`).
- Minor 7: noted.

## Fix-round re-review (Sonnet / low) — 879f44d..ee3a7f6
**Verdict: Approved.** Read-only check of the diff; I did not build or run tests.

1. ✅ Key length. One constant `BpmnParser.MaxProcessKeyLength` = 255 (`BpmnParser.cs:22`). Checked in `ProcessReader.cs:38` as `InvalidAttribute`, so 422. `EdgeLimits.cs:12` uses it. The route constraint (`ProcessKeyRouteConstraint.cs:22`) and the deploy check both count `string.Length` (UTF-16 chars), so they agree. CONTRACT.md:58 is updated. Tests: Core `BpmnParserErrorTests.cs:421-438` (255 ok, 256 refused); API `DeploymentTests.cs:253-272` (256 → 422 with nothing stored, 255 reads back).
2. ✅ `DeploymentEndpoints.Map(api, maxBytes)` (`DeploymentEndpoints.cs:22`); `EngineApiExtensions.cs:77` reads the option once. The cast and the service lookup are gone.
3. ✅ `IsMultipartForm` (`DeploymentEndpoints.cs:94`); test `DeploymentTests.cs:243`: urlencoded → 415, nothing stored.
4. ✅ `Other_parts_beside_the_one_file_are_ignored` (`DeploymentTests.cs:204`) → 201.
5. ✅ `DefinitionTests.cs:59` asserts `utf-8`.
6. ✅ Empty file → 422 `InvalidXml` (`:221`); empty form → 400 (`:233`); chunked body of 2×limit → 413, 0 rows (`:190`); `süreç_onay` round-trips through Location (`:275`).
7. ✅ One `JsonAsync` in `ApiCalls.cs:65`. No local copy is left in tests. It disposes the `JsonDocument` after `Clone()`.

New findings: no Critical, no Important.
- Minor: `ProcessReader.cs:40`: the error's `elementId` is the raw over-long key, so the 422 echoes client input back (up to the body limit). It is a fixed message text, and the same happens for other element ids; so only note it.
- Minor: `BpmnParserErrorTests.cs:442`: the `Body` constant sits after the tests; move it to the top with the other fields. Style only.
