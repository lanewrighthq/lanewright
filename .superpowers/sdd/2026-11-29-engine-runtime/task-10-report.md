# Task 10 report

**Status:** DONE_WITH_CONCERNS · **Commits:**
- `411a4ac fix(runtime): history and maintenance robustness`
- `b7ac6f1 feat(runtime): incident retry, cancel, set-variables and host wiring`

---

## Commit 1: `411a4ac`, P15 (Task 9 review M1–M3)

### What changed

**`PollingLoop` backoff**
- After a failed round it waits `Backoff.Exponential(min(interval, 60 s), 60 s, failures in a row)`.
- A successful round resets the count.
- The wait after a failure is never above 60 s, so the hourly maintenance retries within a minute.
- A round that **ran for 60 s or more** before it failed starts the count again. Without this rule the job worker would pile up failures: its "round" is its whole `RunAsync`, which never returns successfully, so a few rare crashes spread over days would end up at the 60 s cap.

**Row-by-row fallback** (`OutboxStore`)
- The fallback runs only when the history **refuses the data**: SQLSTATE class 22 (data exception), 23 (integrity constraint) or 54 (program limit).
- It then repeats the batch in a new transaction, writing each row's events under its own savepoint.
- Only the refused rows are re-inserted as **`history_failed`**, keeping tenant, payload and `created_at`. Everything else is written, and one commit covers all of it, so events are still written exactly once.
- **Any other error** (database away, lock timeout, missing column or table, disk, permission) rolls back the whole batch and propagates. Nothing is set aside, and the poll loop backs off. Without this limit, an outage or a schema problem would move every tenant's history into `history_failed` one row at a time.
- `DispatchResult` gained `Failed` (`FailedOutboxRow(Id, TenantId, Failure)`). `SetAside` counts both kinds.
- The store still does not log (F12). The dispatcher logs `OutboxRowFailed` (1015, Error, with the exception, new row id and tenant) per refused row, and `OutboxRowsSetAside` only for unreadable rows.
- The backlog still counts only `kind = 'history'` (F16).

**Drop lock timeout**
- `EngineMaintenance` catches 55P03 from `DropExpiredAsync`, logs `PartitionDropDeferred` (1016, Warning) and goes on to delete the old keys.

**`EnsureAsync` lock timeout**
- `SET LOCAL lock_timeout = '500ms'` is set after the advisory lock and applies to every `CREATE`.
- A 55P03 rolls back to the partition's savepoint and the partition is reported like a blocked one.
- The `BlockedPartitionsException` message now says, per partition, whether its rows are in the default partition or its table stayed locked.
- The `PartitionsBlocked` log message no longer claims that every case needs hand work.

### TDD
- **RED:** 7 new tests failed (3 `PollingLoopTests`, 2 refused-row tests, the locked-partition test and the drop-timeout test). The 43 existing and other tests passed.
- **GREEN:** the first implementation left 2 old tests failing on record equality (an empty `List` against `[]`). Now an empty `Failed` is the shared empty array.
- **Changed tests:**
  - `Failed_write_leaves_the_outbox_untouched` and `Dispatcher_loop_survives_a_failing_round` used a CHECK constraint as their failure. Under P15 that is now a refused row, so both now rename the `data` column (42703), which is no row's fault.
- **Added:**
  - `A_row_the_history_refuses_is_set_aside_and_the_rest_is_dispatched` (three rows, two tenants);
  - `An_unreadable_row_and_a_refused_row_are_set_aside_under_their_own_kinds`;
  - `PollingLoopTests` (4, on a `TimeProvider` that records each wait);
  - `A_partition_that_cannot_be_locked_is_skipped_and_created_later`;
  - `RunOnce_deletes_old_keys_even_when_a_drop_cannot_get_its_lock`.
- **Mutation check:** treating every `PostgresException` as the data's fault turns `Failed_write_leaves_the_outbox_untouched` and the loop recovery test red.
- **Verification before the commit:** build 0 warnings, 0 errors; 914 + 309 tests.

---

## Commit 2: `b7ac6f1`, Task 10

### What was built
- **`IProcessEngine` / `ProcessEngine`**
  - `SetVariablesAsync`, `CancelAsync` and `RetryIncidentAsync` are thin wrappers over `CommandProcessor.ExecuteAsync`, targeting `Instance`, `Instance` and `Incident`.
  - K22's missing-row rules, P10 and idempotency therefore apply unchanged.
  - An unstorable reason gives `InvalidInput` (the processor's check).
  - XML docs follow F17. `CompleteUserTaskAsync` now uses the same private helper.
- **`DatabasePreparationService`**
  - `MigrateAsync` runs only when `MigrateOnStartup` is on; its failure stops host startup.
  - `EnsureAsync(now, MonthsAhead)` always runs. A `BlockedPartitionsException` is logged (`PartitionsBlocked`), any other failure as `PartitionPreparationFailed` (1017), and the host starts (F4/F5). Startup cancellation still propagates.
- **`AddEngineRuntime`** now does `TryAddSingleton<SchemaMigrator>` (F15) and `AddHostedService<DatabasePreparationService>`. It calls no `AddHealthChecks` (F23).
- **`AddEngineWorkers`** registers `DatabasePreparationService` first, then the three loops. `AddHostedService` is idempotent, so the preparation stays first even if the workers are added before the runtime.
- **Packages:** `Microsoft.Extensions.Hosting` 10.0.15 in the test project.

### TDD
- **RED:** the tests were written first, with `NotImplementedException` stubs and an empty `AddEngineWorkers`. `Failed: 15, Passed: 4, Total: 19`. The 4 that passed are the scenarios, which use only features that already exist.
- **GREEN:** 19/19 on the first run.
- **Final:** `dotnet build BpmnEngine.slnx -warnaserror` gave 0 warnings and 0 errors. `dotnet test BpmnEngine.slnx` gave Engine.Core.Tests 914/914 and Engine.Integration.Tests 328/328; the integration suite was green on 3 runs.

### Tests
All of the brief's tests are there.
- **F9 (a):** `SetVariables` on a completed instance gives `InstanceNotActive`, and the status stays `Completed`.
- **F9 (b):** a cancel reason with NUL gives `InvalidInput`; version 1, and the task row stays.
- **F3:** `ScenarioTests` registers the harness's one `RecordingHandler` under `erp.create-po` as well, by resolving the keyed `send-email` instance.

Added:
- `Management_operations_pass_the_idempotency_key_on_and_stay_in_their_tenant`;
- hosting:
  - a blocked partition is logged and the host starts (F5);
  - a failed migration (changed checksum) stops host startup;
  - with `MigrateOnStartup = false`, the partitions are still prepared;
  - an unmigrated database with migration off is logged, and the host starts;
  - the worker-before-runtime registration order;
- the smoke test also asserts that nothing was logged at Error or above.

### Files changed
- **Created:** `src/Engine.Runtime/Hosting/DatabasePreparationService.cs`; `tests/Engine.Integration.Tests/Runtime/{ManagementTests,ScenarioTests,HostingTests}.cs`.
- **Modified:** `src/Engine.Runtime/{IProcessEngine,ProcessEngine,Log}.cs`, `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `Directory.Packages.props`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj`.

### Deviations
- `DatabasePreparationService` takes an `ILogger` that the brief's constructor does not list: F5 requires it to log `EnsureAsync` failures.

## Self-review
- No analyzer rule was turned off, and there is no `[SuppressMessage]`.
- No exception escapes a `BackgroundService` (F4). The startup service lets only migration failures and cancellation out.

## Concerns
1. **Task 11's F10 test conflicts with P15.**
   - F10 makes `Dispatcher_crash_mid_batch_neither_loses_nor_duplicates_history` add `CHECK (NOT (instance_id = … AND ordinal = 4))` and expect `PostgresException`, with outbox 20 and history 0.
   - Under P15 a check violation is a refused row, so the dispatcher sets that one row aside and writes the other 19.
   - Task 11 needs a different mid-batch failure that is no row's fault. One option is a trigger that raises a non-22/23/54 error (e.g. `RAISE EXCEPTION`, P0001) on the last row. The controller should amend its brief.
2. **A data error that hits every row** (say, a wrong constraint added by hand) sets every row aside as `history_failed`. That is P15's "set aside only the failing rows". Nothing is lost: changing `kind` back to `history` replays them, and each row is logged.

## Disputed findings
None.
