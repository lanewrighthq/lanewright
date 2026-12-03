# Task 1 report: the runtime's client surface

**Status:** DONE · **Commit:** `0066445 refactor(runtime): narrow the client surface (Plan 2 hand-over M9, M13)` (on `claude/bpmn-project-review-4debd3`, from `1788b01`; only `src/` and `tests/`)

## What changed

### `src/Engine.Runtime`
- **Public surface (M13).** Now `internal`: `CommandProcessor`, `CommandRequest`, `ProcessEngine`, `JobExecutor`, `JobExecutorService`, `TimerStartRunner`, `OutboxDispatcher`, `OutboxDispatcherService`, `EngineMaintenance`, `MaintenanceService`, `DatabasePreparationService`, the four health checks, `EngineMetrics`. `CommandTelemetry` was internal already. `OptionChecks` and `StorableText` are public (K52); `StorableText.Sanitize` and `EnsureVariables` became `internal`, so `IsStorable` is its only public method.
- **Status split (K48).** New `Commands/CommandOutcome.cs`: `internal enum CommandOutcome { Applied, Unchanged, Duplicate, JobGone }` and `internal sealed record ProcessedCommand(InstanceId, Outcome)` with `ToClientResult()` (throws `InvalidOperationException` for Unchanged and JobGone). `CommandStatus` is now `{ Applied, Duplicate }`. The processor, `JobExecutor` (`result.Outcome == JobGone`) and `TimerStartRunner` use `CommandOutcome`. `ProcessEngine` calls `ToClientResult()` in its two places (`StartAsync` and the private `ExecuteAsync`). `CommandTelemetry.Succeeded(CommandOutcome)` and `EngineMetrics.TrackAsync<T>(…, Func<T, CommandOutcome> outcomeOf)`; the strings `applied`, `duplicate`, `unchanged` are unchanged.
- **`IdempotencyKeyReused` (K50).** New last member of `EngineErrorCode`; `AppliedKeyAsync` throws it, same message.
- **M9 (K51).** `EnsureInput` refuses a tenant that `IsStorable` rejects (`InvalidInput`, via the existing `Unstorable`). `ProcessEngine.StartAsync` skips the lookup for an unstorable `definitionKey` and throws `DefinitionNotFound`; there is one throw site for the message.
- **Data source.** `EngineOptions` gets `MaxPoolSize` (`int?`) and `MaxAutoPrepare` (`int?`, G17) and `internal Validated()` (pool null or ≥ 1; auto prepare null or ≥ 0). `AddEngineRuntime` registers them with `AddValidatedOptions<EngineOptions>`; the connection string stays optional. `CreateDataSource` uses `NpgsqlConnectionStringBuilder`.

### `tests/Engine.Integration.Tests`
- New `Runtime/SurfaceTests.cs` (7 cases, no database): export list, `StorableText` shows only `IsStorable`, `CommandStatus` has two values, `ToClientResult` mapping (2 Theory cases) and refusal (2 cases).
- `CommandProcessorTests`: processor helper returns `ProcessedCommand`; 3 `Unchanged` asserts moved to `CommandOutcome`; new `Unstorable_tenant_is_InvalidInput` (2 cases) and `Unstorable_definition_key_is_DefinitionNotFound`.
- `IdempotencyTests`: test renamed to `…_is_IdempotencyKeyReused` and asserts the new code; the processor-level duplicate assert is a `ProcessedCommand`.
- `HostingTests`: pool and auto prepare from options; defaults (pool string value kept, auto prepare 64); connection string value kept when the option is null (both spellings, `Max Auto Prepare` and `MaxAutoPrepare`); out-of-range pool and auto prepare stop the host (2 cases).
- G3 files: `RuntimeHarness` (`Commands`, `Jobs`, `NewExecutor` are `internal`; the class stays public), `StateLimitTests`, `InstanceContentionTests` (read `.Outcome` / `CommandOutcome`).

## Rulings
- **G3.** Applied as written: harness members internal, the two test files read processor results through `ProcessedCommand.Outcome`, `ProcessEngine` and `CommandRequest` internal, and the export-list test decides what stays public. All five test usages of `Unchanged` (CommandProcessorTests 3, InstanceContentionTests 2 lines) are `CommandOutcome`; engine-level asserts keep `CommandStatus`.
- **G13.** Counts used: Core 916, integration 393 + new. New tests: 16 (393 → 409).
- **G17.** `MaxAutoPrepare` is `int?`, default null. Null keeps the connection string's value when it has one, else 64 (`EngineOptions.DefaultMaxAutoPrepare`, internal). The "has one" test is `NpgsqlConnectionStringBuilder.ShouldSerialize("Max Auto Prepare")`. `ContainsKey` is not usable: it is true for every known keyword, and my first run failed on it (30, 0 instead of 30, 64). `ShouldSerialize` also covers the synonym `MaxAutoPrepare` (tested).
- **G8.** Mode: `ENGINE_TEST_POSTGRES` (local server), `-maxThreads 3`.

## RED evidence (Step 2)
The tests were written after the first source edits, so RED was reproduced afterwards: `git archive HEAD` into a scratch folder, my new and changed test files copied in, `dotnet build tests/Engine.Integration.Tests -warnaserror`:
```
CommandProcessorTests.cs(18,25): error CS0246: The type or namespace name 'ProcessedCommand' could not be found
StateLimitTests.cs(22,25):       error CS0246: ... 'ProcessedCommand' ...
HostingTests.cs(193,38):         error CS0117: 'EngineOptions' does not contain a definition for 'MaxPoolSize'
HostingTests.cs(194,38):         error CS0117: 'EngineOptions' does not contain a definition for 'MaxAutoPrepare'
SurfaceTests.cs(42..56):         error CS0103/CS0246: 'CommandOutcome' does not exist
```
(`IdempotencyKeyReused` was not in that list because the compile stopped earlier; the rename test would not have built either.) I did not see the behavioural tests fail at run time against the old code (see below).

## Verification
| Step | Command | Result |
|---|---|---|
| Build | `dotnet build BpmnEngine.slnx -warnaserror` | 0 warnings, 0 errors |
| Core | `dotnet test --project tests/Engine.Core.Tests/Engine.Core.Tests.csproj --no-build` | 916 passed, 0 failed |
| Integration (full) | `ENGINE_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Username=postgres;Database=postgres;Options='-c synchronous_commit=off'" tests/Engine.Integration.Tests/bin/Debug/net10.0/Engine.Integration.Tests.exe -noLogo -noColor -maxThreads 3` | Total 409, Errors 0, Failed 0, Skipped 0 (198 s; the process exited after dropping its databases) |

## `[SuppressMessage]`
None.

## Notes and doubts
- **TDD order.** I edited the source before the tests, then reproduced RED from a clean checkout as above. Compile-level RED only; the new runtime behaviours (tenant check, key check, data source) were not run against the old code.
- **Theory data and lone surrogates.** xunit replaces a lone surrogate in `[InlineData]` text with U+FFFD, so `Unstorable_tenant_is_InvalidInput` takes the char code (0x0000, 0xD800) and builds the tenant in the test. The brief's `[InlineData("t\ud800")]` form would pass for the wrong reason. Same reason for the `CommandOutcome` theories in `SurfaceTests`: they pass the enum name as a string, because a public test method cannot take an internal type.
- **`StorableText_shows_only_its_check`** is an extra guard of mine (one public method), not in the brief.
- Not touched, as the brief says: the host requires the connection string only in Task 2.
- The processor still throws `IdempotencyKeyReused` from `AppliedKeyAsync` for the start path too (`StartOnceAsync`), same as before with `InvalidInput`.

## Fix round

**Commit:** `e84468c fix(runtime): Task 1 review follow-ups` (src/ and tests/ only). The implementer's commit `1d58d8e` carried this section as its message by mistake; the controller reworded it (content unchanged, unpushed).
- `CommandProcessor` docs: `ExecuteAsync` and `StartAsync` now list `IdempotencyKeyReused` (both can throw it through `AppliedKeyAsync`).
- `ProcessEngine.DeployAsync` calls `CommandProcessor.EnsureInput(tenantId, null)`, the one tenant check, so an unstorable tenant is `InvalidInput` before any SQL. Side effect: an empty tenant on deploy is now `EngineException InvalidInput` instead of the store's `ArgumentException`; no existing test depended on it.
- Tests: `Unstorable_tenant_is_InvalidInput` also covers `DeployAsync`; `Unstorable_definition_key_is_DefinitionNotFound` is a Theory over 0x0000 and 0xD800.
- Verification (implementer): build `-warnaserror` 0 warnings; Core 916 passed; integration (ENGINE_TEST_POSTGRES, `-maxThreads 3`) Total 410, Failed 0, Errors 0.
- An earlier integration run of this round was stopped mid-run; it left 294 `engine_test_c4baae67_*` databases, which the controller dropped.
