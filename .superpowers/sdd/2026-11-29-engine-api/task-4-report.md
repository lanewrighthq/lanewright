# Task 4 report: deployment and definition endpoints

Commit: `879f44d` (`feat(api): deployment and definition endpoints`), on `claude/bpmn-project-review-4debd3`, only `src/` and `tests/` (12 files, +698).

## Changes
- Persistence: `Definitions/DefinitionCatalog.cs` (`DefinitionSummary`, `DefinitionCatalog.FindAsync` / `FindXmlAsync`). One WHERE/ORDER/LIMIT text shared as a const; only the column list differs. Dapper through `Pg`, parameterized (`@version::int IS NULL OR version = @version`).
- Api: `Contracts/{Deployments,Definitions}.cs`, `Http/ProcessKeyRouteConstraint.cs`, `Endpoints/{DeploymentEndpoints,DefinitionEndpoints}.cs`; `EdgeLimits.MaxProcessKeyLength = 255` (G14); `EngineApiExtensions`: constraint registered with `SetParameterPolicy`, `DefinitionCatalog` via `TryAddSingleton`, both modules mapped, `FormOptions` configured.
- Tests: `DefinitionCatalogTests` (4), `DeploymentTests` (11 incl. malformed form and role check), `DefinitionTests` (12 rows: 5 facts/theories, incl. MemberData for unusable keys, role check); `ApiCalls.DeployAsync` / `DeployBytesAsync`.

## Rulings and notes
- K70: policy `Deploy`, `BodyLimit(MaxDeploymentBytes)` read once at map time from `IOptions<ApiOptions>`; not a form -> 415; `ReadFormAsync`, exactly one file part `file` (else `ApiProblem.Invalid`); strict `UTF8Encoding(false, true)` + BOM detection; 422 `invalid-definition` with `errors` (every `ParseError`, in order); 201 + `Location` / 200; no `Idempotency-Key`.
- G4: the form is read in `try`; filter `IsMalformedForm`: `InvalidDataException`, or `IOException` that is not `BadHttpRequestException` while `RequestAborted` is not cancelled -> 400 "The body is not a valid multipart form."; Kestrel's 413 propagates. `MultipartBodyLengthLimit = max(default, MaxDeploymentBytes)` (never below the body limit). `Deployment_with_a_malformed_form_is_400` covers no boundary and a truncated chunked body, and asserts no `UnexpectedFailure` log.
- G9: `p%00` row asserts 400 (Kestrel, no problem body) and no error-level log; the 256-char row (MemberData, `MaxProcessKeyLength + 1`) asserts 404 `not-found`.
- G14: no literal 255 (`EdgeLimits`); `DefinitionSummary` and `DefinitionResponse` stay separate, mapped in one static method (`DefinitionEndpoints.ToResponse`); deployment errors mapped in one method.
- Q8: all problems via `ApiProblem` (one writer). No `Caller` first-parameter exception; every endpoint takes it first.
- G8: tests run with `ENGINE_TEST_POSTGRES` (local server), `-maxThreads 3`; no Docker.
- BodyLimit: endpoint routing applied the `BodyLimit` metadata; no fallback middleware was needed (K67). Proof: with `Api:MaxRequestBodyBytes` 1024 and `MaxDeploymentBytes` 4096, a ~3 KB file deploys (201) and an 8 KB file is 413.

## RED evidence (Step 2)
- `DefinitionCatalogTests`: failed at compile level first (type missing). My behavior-level stub tripped the analyzers (CS9113, CA1822), so I wrote the real catalog before the first run; catalog tests were green on that first run.
- API classes with the catalog in but no endpoints: `-class "*.DefinitionCatalogTests" -class "*.DeploymentTests" -class "*.DefinitionTests"` -> Total 27, Failed 21. Typical lines: `Expected 400, got 404: {"code":"not-found",...}` (all endpoints unmapped), `Expected: Created / Actual: NotFound`.
- After implementing: Total 27, Failed 0.

## Verification
| Command | Mode | Result |
|---|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | | 916 passed, 0 failed |
| `tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` (full) | `ENGINE_TEST_POSTGRES` local PG, `-maxThreads 3` | Total 680 (653 + 27), 0 failed, 0 errors; run finished and exited normally (~296 s tests, then DB drop) |

## SuppressMessage
None.

## Notes / unsure
- `Location` uses `Uri.EscapeDataString(key)`; keys with special characters would be escaped (the test checks `p`).
- `RouteGroupBuilder` hides `ServiceProvider`, so `DeploymentEndpoints.Map` casts to `IEndpointRouteBuilder` to read `ApiOptions` once at map time.
- Two bash heredocs failed to parse in this environment again; the affected files were written with the file tools.
- `Deployment_without_a_file_part_is_400` treats "exactly one" as exactly one file part named `file` (other-named file parts are not counted but leave the count at zero or the wrong name -> 400).
- 413 test sends 8 KB over a loopback client; no connection-reset flakiness seen in the runs.

## Fix round

Commit: `ee3a7f6` (`fix(api): Task 4 review follow-ups`), src/ and tests/ only (10 files).

1. Process key length: `BpmnParser.MaxProcessKeyLength = 255` (Engine.Core, next to `MaxElementDepth`). `ProcessReader.Read` reports a longer process id as `ParseError(key, InvalidAttribute, ...)` (the existing code for an unusable attribute value; no dedicated code exists and a new one would widen the contract), so deploy answers 422 `invalid-definition` and nothing is stored. `EdgeLimits.MaxProcessKeyLength` is now that constant (no second 255). `CONTRACT.md` Limits table has the new row. Tests: Core 255 accepted / 256 refused (`BpmnParserErrorTests`); API 256 -> 422 with the id as `elementId`, 1 row stored only for 255, read back via `Location`.
2. Minor 1: `MapEngineApi` reads `MaxDeploymentBytes` from `ApiOptions` once and calls `DeploymentEndpoints.Map(api, maxBytes)`; the cast and the DI/Options usings are gone from the endpoint.
3. Minor 2: only `multipart/form-data` (parsed media type, case-insensitive) is accepted; urlencoded -> 415 (test `Only_a_multipart_form_is_accepted`, nothing stored).
4. Minor 3: `Other_parts_beside_the_one_file_are_ignored` (a field and a second field around one `file` part -> 201); the zero/two-file cases were already tested.
5. Minor 4: `charset` is asserted as `utf-8` on the XML response.
6. Minor 5: `An_empty_file_is_an_invalid_definition` (422, one `InvalidXml` error), `An_empty_form_is_400`, `A_chunked_body_over_the_limit_is_413` (nothing stored; `ChunkedForm` replaces `TruncatedForm`), non-ASCII id round trip (`s\u00fcre\u00e7_onay`, Location followed, key read back). None answers 500.
7. Minor 6: one `ApiCalls.JsonAsync(this HttpResponseMessage)`, used by both test classes; the local helpers are removed.

Verification (mode: `ENGINE_TEST_POSTGRES`, `-maxThreads 3`, run finished and exited normally):
| Command | Result |
|---|---|
| `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | 918 passed (916 + 2) |
| Integration, full | Total 687 (680 + 7), 0 failed, 0 errors |
