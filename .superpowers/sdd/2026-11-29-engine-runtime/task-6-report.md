# Task 6 report: command processor

**Status:** DONE_WITH_CONCERNS · **Commit:** `9cdb243 feat(runtime): command processor with conflict retry, idempotency keys and state cap`

## What was built

### New project `src/Engine.Runtime`
- It references Core, Expressions and Persistence, plus the packages `Microsoft.Extensions.Hosting.Abstractions` and `Microsoft.Extensions.Options` (10.0.15). It is in `BpmnEngine.slnx`.
- It has `InternalsVisibleTo Engine.Integration.Tests`.

### Public types
- **`EngineException` / `EngineErrorCode`** (K24), as the brief gives them.
- **`IProcessEngine`, `CommandStatus`, `CommandResult`, `ProcessEngine`**
  - `StartAsync` runs the input check before `GetLatestAsync` (F8). A missing definition gives `DefinitionNotFound`. A start gets `new StartInstance(ids.NewId(), …)`.
  - `CompleteUserTaskAsync` targets `InstanceTarget.UserTask(taskId)`.
  - The XML doc of every `variables` parameter says it must be built by `JsonNode.Parse` (F17 / CONTRACT 9). `CommandRequest.Command` says the same.
- **`CommandRequest`, `CommandProcessorOptions`**: as the brief gives them.

### `CommandProcessor.ExecuteAsync`
Each attempt runs these steps:
1. **Input check, once per call.**
   - A `StartInstance` here is an `ArgumentException`; starts go through `StartAsync`.
   - Tenant and key are checked by `EnsureInput`: an empty tenant, or a key that is empty (P10), longer than 128 characters or unstorable, gives `InvalidInput`.
   - The caller's text is checked before `Execute` (F2). For `CompleteUserTask`, an unstorable `CompletedBy` gives `InvalidInput`, and its `Variables` go through `StorableText.EnsureVariables`. `SetVariables` variables go through `EnsureVariables` too.
   - An unstorable `CancelInstance.Reason` gives `InvalidInput` (see "Beyond the brief").
2. **Load.** If no row is found, the missing-row rule applies (K22, Review Focus 3):
   - a key that was already applied gives `Duplicate`;
   - a `UserTask` target gives `TaskNotFound`, an `Incident` target gives `IncidentNotFound`;
   - an `Instance` target with `ConsumedJobId` calls `ConsumeJobAsync` and gives `Unchanged`;
   - otherwise `FindAsync` decides: an instance in the summary gives `InstanceNotActive`, none at all gives `EngineException(InstanceNotFound)`.
3. **Definition, state, run.**
   - The definition is `definitions.GetAsync(tenant, stored.DefinitionId)`, so the instance runs on the version it started on (CONTRACT 1).
   - The state is deserialized. A `JsonException` from it is not caught, and nothing is written (CONTRACT 8).
   - **`now = time.GetUtcNow()` is read before `Execute` (P8).**
   - If `Execute` throws an `ExecutionException` and the key was already applied, the result is `Duplicate`; otherwise the exception propagates.
4. **Unchanged.** If `!result.Changed`, `ConsumeJobAsync` runs when a job was named (CONTRACT 5 / R15 / P10), and the result is `Unchanged`.
5. **Handler variables.** A `CompleteJob`'s variables are checked with `EnsureVariables` only after the run (F2).
6. **Size rule (K21).**
   - The new state is serialized only while it is active; an instance that has ended stores no state.
   - Only commands that bring variables can be refused: `StartInstance`, `CompleteUserTask`, `CompleteJob` and `SetVariables`.
   - Such a command is refused with `StateTooLarge` when the new size is above `MaxStateBytes` **and** above the old state's `Serialize` size. The old size is computed only when the new size is over the cap.
7. **Commit.** `CommitAsync(ExpectedVersion = stored.Version, …)`:
   - `Committed` gives `Applied`.
   - `DuplicateKey` gives `Duplicate`, with the instance `FindAppliedKeyAsync` returns.
   - `Conflict`: after more than `MaxConflictRetries` attempts it throws `TooManyConflicts`. Otherwise it waits `Random.Shared.NextDouble() × Backoff.Exponential(base, max, attempt)` through `Task.Delay(wait, time, ct)`, with no wait when that is zero, and starts again from step 2. Each attempt builds a new commit (CONTRACT 3).
8. **P10.** An exception from `CommitAsync` propagates, and that commit is never sent again. This is documented on `CommandProcessor` and in one added `<remarks>` sentence on `IInstanceStore.CommitAsync` (Task 5 review M1).

### `PrepareStart`, `StartAsync`
- **`PrepareStart`** does no I/O. In order:
  1. `EnsureInput` (F8);
  2. an unstorable business key gives `InvalidInput`;
  3. `EnsureVariables` (F2: before the run);
  4. `now` is read before the run (P8);
  5. `Execute`;
  6. the size rule, with an old size of 0;
  7. the commit at `ExpectedVersion = 0`.
- **`StartAsync`** = `PrepareStart` + `CommitAsync`.
  - `DuplicateKey` gives `Duplicate`, with the key's instance.
  - **P8:** a `PostgresException` 23505 on `process_instance_pkey` (a second start of the same instance id) never reaches the caller. With an applied key it gives `Duplicate`; otherwise it becomes `ExecutionException(InstanceAlreadyStarted)`, with the `PostgresException` as its inner exception. A `Conflict` from a store (possible only with a fake) is handled the same way.

### Supporting code
- **`StorableText`**
  - `IsStorable`: no U+0000 and no lone surrogate, with a vectorized fast path (`IndexOf('\0')`, `IndexOfAnyInRange(D800–DFFF)`).
  - `Sanitize`: replaces each bad UTF-16 unit with U+FFFD.
  - `EnsureVariables` walks the names and string values iteratively:
    - an `ArgumentException` (duplicate key) or `InvalidOperationException` (unreadable name or value) becomes `ExecutionException(InvalidVariables)`;
    - so does an unstorable name or value;
    - the message names the JSON path, e.g. `'$.a.b[1]'` (F2).
- **`Backoff.Exponential(base, max, attempt)`** (F27): one internal helper for both backoffs. The caller applies the jitter; Task 7 reuses it. The arithmetic is done in doubles, so it caps instead of overflowing.
- **`AddEngineRuntime`**
  - `AddOptions<EngineOptions>`, plus `configure` when one is given, and `AddOptions<CommandProcessorOptions>`.
  - These are registered with `TryAddSingleton`:
    - the `NpgsqlDataSource`, created from `EngineOptions.ConnectionString`; an empty string throws a clear `InvalidOperationException` when it is resolved;
    - `TimeProvider.System`, `IIdGenerator` → `GuidV7IdGenerator`, `IExpressionCompiler` → `ExpressionCompiler`;
    - `BpmnParser`, `ProcessExecutor`, `DefinitionStore`;
    - `IInstanceStore` → `PostgresInstanceStore`;
    - `CommandProcessor`, `IProcessEngine` → `ProcessEngine`.
  - There is no `AddHealthChecks` (F23) and no hosted service.

### Test infrastructure
- **`RuntimeHarness`**
  - It builds services the way the brief describes. In order:
    1. `AddLogging()` (F15);
    2. the test database's `NpgsqlDataSource`;
    3. a `FakeTimeProvider` at `StartTime`, together with `ConflictBackoffBase = 0`, unless `realTime`;
    4. the `InterceptingInstanceStore`, also registered as `IInstanceStore`;
    5. `AddEngineRuntime()`;
    6. the test's `configure`.
  - It builds with `ValidateOnBuild` and `ValidateScopes`. Nothing calls a constructor directly (F14).
  - It owns and disposes its database unless one was passed in. The container does not dispose the shared `NpgsqlDataSource`.
  - `Time` throws when `realTime` is set.
  - `TasksAsync` reads with plain Npgsql, because Dapper cannot pass a `text[]` to a record constructor. The other helpers use Dapper, and every one passes `TestContext.Current.CancellationToken`.
- **`InterceptingInstanceStore`**: `BeforeCommit` (a `null` return means "go to the real store") and a thread-safe `CommitCalls`.
- **Test project:** adds `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Logging` (10.0.15, F15) and the reference to Runtime.

## TDD evidence

**RED.** The tests and harness were written first. Every public member of Runtime was a stub throwing `NotImplementedException`; the records, options and DI were already real.
`dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Engine.Integration.Tests.Runtime."`
```
Failed!  - Failed:    56, Passed:     1, Skipped:     0, Total:    57
  64 System.NotImplementedException
```
The one that passed was `Default_state_cap_is_256_KB`, the options default.

**Intermediate failures, fixed on the way:**
- `ArgumentOutOfRangeException.ThrowIfNegative` does not take a `TimeSpan` (compile error). It became `ThrowIfLessThan(baseDelay, TimeSpan.Zero)`.
- Six theory cases failed because **xUnit's test-data serialization replaces a lone surrogate in an `[InlineData]` string** before the test sees it. The code was right. Those cases now use `{H}`/`{L}` placeholders, replaced inside the test. The JSON-escape cases (`"\ud800"` in a raw string) never had the problem.

**GREEN.**
- The same filter: `Passed! - Failed: 0, Passed: 58, Total: 58`.
- Whole suite: `dotnet build BpmnEngine.slnx -warnaserror` → 0 warnings, 0 errors; `dotnet test BpmnEngine.slnx` → Engine.Core.Tests 914/914, Engine.Integration.Tests 174/174.
- The integration suite ran three times, green every time.

**Mutation checks** (each one reverted afterwards):

| Mutation | Tests that failed |
|---|---|
| `now` read after `Execute` in `PrepareStart` | `Now_is_read_before_the_run` |
| no `ConsumeJobAsync` on the unchanged path | `Stale_job_command_deletes_the_job_row` |
| no before-run `EnsureVariables` for `SetVariables` | 4 of 5 `Variable_with_unpaired_surrogate_is_InvalidVariables` cases; the duplicate-key case still passes, because the core catches that one itself |

## Tests

**`CommandProcessorTests`**
- Every test the brief lists.
- Added:
  - `Incident_command_for_an_ended_instance_reports_IncidentNotFound`;
  - `Conflict_backoff_waits_and_retries_in_real_time`: a real-time harness, 3 conflicts and then success, which exercises the non-zero `Task.Delay` path;
  - `A_failed_commit_is_never_resubmitted` (P10): the first commit throws `NpgsqlException`, the exception propagates, the version stays 1, and the caller's retry is a different `InstanceCommit`;
  - `Now_is_read_before_the_run` (P8): `AutoAdvanceAmount = 1 s` on StraightThrough gives `started_at < ended_at`;
  - `A_second_start_of_the_same_instance_is_InstanceAlreadyStarted` (P8);
  - an unstorable cancel reason, inside `Business_key_or_completed_by_with_nul_is_InvalidInput`;
  - `Empty_tenant_is_InvalidInput`, on the engine, `ExecuteAsync` and `PrepareStart`.
- `Variable_with_unpaired_surrogate_is_InvalidVariables` is a theory over 5 JSON cases, asserting the path in the message: a value, a nested array element, an unreadable name, a name holding NUL, and a duplicate key.

**`IdempotencyTests`**
- Every test the brief lists.
- Added:
  - `A_keyed_command_that_the_core_refuses_after_it_was_applied_is_Duplicate`: this hits the step-3 branch, where the row is present and the core throws `TaskNotFound`;
  - `Concurrent_keyed_completions_apply_once`;
  - `Empty_or_unstorable_key_is_InvalidInput`, over `""`, NUL and a lone surrogate.

**`StateLimitTests`**
- Every test the brief lists.
- Added `An_ending_command_is_not_held_to_the_cap`.

**`CommandPrimitivesTests`** (new file): the `Backoff.Exponential` table and its zero base, plus `StorableText.IsStorable` and `Sanitize`.

## Files changed

- **Created:**
  - `src/Engine.Runtime/Engine.Runtime.csproj`, `EngineException.cs`, `IProcessEngine.cs`, `ProcessEngine.cs`;
  - `src/Engine.Runtime/Commands/{CommandProcessor,CommandRequest,CommandProcessorOptions,StorableText}.cs`;
  - `src/Engine.Runtime/Hosting/{EngineOptions,EngineServiceCollectionExtensions}.cs`;
  - `tests/Engine.Integration.Tests/Infrastructure/{RuntimeHarness,InterceptingInstanceStore}.cs`;
  - `tests/Engine.Integration.Tests/Runtime/{CommandProcessorTests,IdempotencyTests,StateLimitTests}.cs`.
- **Modified:** `Directory.Packages.props` (4 packages at 10.0.15), `BpmnEngine.slnx`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj`.
- **Outside the brief's list:**
  - `src/Engine.Runtime/Backoff.cs`: the shared helper F27 asks for, which Task 7 reuses.
  - `tests/Engine.Integration.Tests/Runtime/CommandPrimitivesTests.cs`: unit tests for `Backoff` and `StorableText`.
  - `src/Engine.Persistence/Instances/IInstanceStore.cs`: one `<remarks>` sentence, "never sent again; load and run again" (Task 5 review M1 / P10).

## Deviations from the brief text

1. **`CommitCalls` assertions are relative.**
   - The harness's own start goes through the intercepting store, so the absolute counts in the brief are one higher (12 instead of 11, 4 instead of 3).
   - Each test captures `commitsBefore` before it sets the hook and asserts the brief's number as the difference: `11` and `3`.
2. **Unstorable `CompletedBy` and `CancelInstance.Reason` are checked in the processor,** not only in `ProcessEngine`. That way `CommandProcessor.ExecuteAsync` callers (Task 10's management operations) get `InvalidInput` too, instead of a jsonb error at commit. `ProcessEngine.CompleteUserTaskAsync` relies on that check.
3. **The P8 mapping is `ExecutionException(InstanceAlreadyStarted)`.**
   - This is the core's code for "a start for an instance that exists". The `PostgresException` stays available as `InnerException`.
   - With an applied idempotency key the result is `Duplicate` instead. Runtime matches the constraint name `process_instance_pkey` as a constant.

## Self-review

- `ExecutionResult.State` is only read (CONTRACT 4). The size rule serializes the deserialized *input* state, and the run never mutates that state.
- Every step that can refuse runs before the commit, and every refusal stores nothing. The tests check version, tasks, outbox and idempotency rows after each refusal.
- No catch swallows anything. The `ExecutionException` handler rethrows unless the key was already applied. The `PostgresException` filter catches only 23505 on `process_instance_pkey`.
- No analyzer rule was turned off and there is no `[SuppressMessage]`. No `[LoggerMessage]` was needed: Task 6 logs nothing.

## Concerns

1. **Reading of P10.** I read "it reloads and re-executes" as describing the *caller's* retry. The processor itself does not retry after an exception from `CommitAsync`: it propagates the exception and never resubmits.
   - The reason: if the processor re-ran internally after a commit that had in fact succeeded, a keyless `CompleteUserTask` would report `TaskNotFound` for a command that succeeded.
   - Task 7's job executor backs off and re-runs the whole job. An API client retries with its key.
   - If the controller wants an internal reload-and-rerun on `NpgsqlException`, it is a small change in `ExecuteAsync`'s loop.
2. **A repeated start that ends at its first command is not detected.** A StraightThrough start repeated with the same `InstanceId` writes a second `instance_summary` row instead of raising 23505; this is Task 4 review M2, an accepted limitation. Only a caller that builds `StartInstance` itself can trigger it: `ProcessEngine` always generates a new id. With an idempotency key, the repeat is a `Duplicate`.

## Disputed findings

None.
