# Task 10 review: management operations and host wiring (with the P15 commit)

Base `c5d72a3`, head `b7ac6f1`, two commits: `411a4ac` (P15) and `b7ac6f1` (Task 10). Diff `review-t10-r0.diff`.
I read the production diff in full, and the new and changed tests in full. For one item (M1) I relied on
`JobExecutor.RunAsync` as I reviewed it in the Task 7 fix diff, which this task does not change. I re-ran no tests.
The controller verified 0 warnings, Core 914/914 and Integration 328/328.

## Spec Compliance

- ✅ **Spec compliant.**
  - **API.** `SetVariablesAsync`, `CancelAsync` and `RetryIncidentAsync` have the brief's signatures
    (`IProcessEngine.cs`, diff 656-679). `DatabasePreparationService` and `AddEngineWorkers` exist.
  - **Targets.** They are `Instance`, `Instance` and `Incident`, and each goes through
    `CommandProcessor.ExecuteAsync` (`ProcessEngine.cs`, diff 913-935). An unstorable reason gives `InvalidInput`
    through the processor's check.
  - **Hosting.** `AddEngineRuntime` registers `DatabasePreparationService` as its only hosted service.
    `AddEngineWorkers` adds the three loops. `SchemaMigrator` is registered with `TryAddSingleton`.
    `Microsoft.Extensions.Hosting` is added to the test project.
  - **Tests.** All of the brief's tests are present.
- **Deviation.** `DatabasePreparationService` also takes an `ILogger`. F5 requires it to log partition failures, so I
  accept it.
- **Extra.** The following go beyond the brief, and I accept all of them:
  - The "a round that ran 60 s or more resets the failure count" rule in `PollingLoop`. It is reasonable and tested.
  - `FailedOutboxRow` and `DispatchResult.Failed`, which carry each refused row's exception to the dispatcher's log,
    so the store still does not log (F12).
- ⚠️ **Cannot verify from this diff. The controller should act on the first item.**
  - **Task 11's F10 test conflicts with P15** (report concern 1; I agree from the code). A CHECK violation is SQLSTATE
    23514, which is now a data refusal. F10's `Dispatcher_crash_mid_batch_…` expects a `PostgresException`, an outbox
    of 20 and an empty history. It would instead get one row set aside and 19 written. Amend Task 11's brief before it
    is dispatched. It needs a failure that no row causes, such as a trigger raising P0001.
  - Task 12 adds health checks through the host, not through `AddEngineRuntime` (F23).

## Strengths

- **The management operations are thin.** They share one private `ExecuteAsync`, which `CompleteUserTaskAsync` now
  uses too (`ProcessEngine.cs`, diff 933-935). The conflict, idempotency, size and missing-row rules apply to them
  because there is no second path.
- **The row-by-row fallback is limited to data errors** (SQLSTATE classes 22, 23 and 54; `OutboxStore.cs`, diff
  203-208). An outage, a lock timeout or a schema change can therefore never push every tenant's history into
  `history_failed`. It runs in one new transaction with a savepoint per row and one commit, so history is still
  written exactly once. The report's mutation check ("treat every `PostgresException` as data") turns two tests red.
- **The `lock_timeout` is set after the advisory lock** in both `EnsureAsync` and `DropExpiredAsync`, so waiting for
  another node's maintenance never times out. `SET LOCAL` is issued before the first savepoint, so rolling back one
  partition keeps it in force.
- **Registration order is safe either way.** `AddEngineWorkers` registers the preparation service first. The test
  covers `workers → runtime → workers` and asserts the exact list.
- **The hosting failure cases are real hosts on real databases:** a changed checksum stops startup; a blocked month or
  a missing schema is logged and the host starts; with migration off, partitions are still prepared.

## Task-specific risks (one focused check each)

1. **P15.** I checked `PollingLoop.cs`, `OutboxStore.cs`, `EngineMaintenance.cs`, `PartitionMaintenance.cs` and their
   tests.
   - **Backoff.** The wait is `Backoff.Exponential(min(interval, 60 s), 60 s, failures)`, and success resets the
     count. `PollingLoopTests` pins `[1,2,4,8,16,32,60,60,1,1,2]` and the one-hour interval case `[60,60,3600]`.
     M1 covers one path that does not go through the loop.
   - **Row by row.** Only data errors take this path. Refused rows are re-inserted as `history_failed` with their
     tenant, payload and `created_at`. `A_row_the_history_refuses_…` gives 3 rows, 10 events and 1 set aside, with
     the other tenant's history written.
   - **Logging.** The dispatcher logs `OutboxRowFailed` once per refused row, with the exception.
   - **Non-data failure.** A renamed column (42703) leaves both rows as `history` and writes nothing.
   - **Drop timeout.** 55P03 is caught and logged, and the keys are still deleted
     (`RunOnce_deletes_old_keys_even_when_a_drop_cannot_get_its_lock`).
   - **Ensure timeout.** 500 ms applies to each `CREATE`. A locked table's months are reported, and the other
     table's are created (`A_partition_that_cannot_be_locked_…`).
   - **Pass.**
2. **Management operations.** I checked `ProcessEngine.cs` (diff 913-935) and `ManagementTests`.
   - All three go through `ExecuteAsync` with the idempotency key and tenant.
   - `Management_operations_pass_the_idempotency_key_on_and_stay_in_their_tenant` shows tenant isolation and
     `Duplicate` for a repeat.
   - **F9 (a)** asserts `InstanceNotActive` and that the status is still `Completed`.
   - **F9 (b)** asserts `InvalidInput`, version 1, and that the task row remains. Both assert real stored outcomes.
   - Bringing variables, and so the size rule, is decided in the processor. `SetVariables` is included there, and
     `Cancel` and `Retry` are not.
   - **Pass.**
3. **Host wiring.** I checked `DatabasePreparationService.cs`, the extension methods and `HostingTests`.
   - Only `MigrateAsync` and cancellation can escape `StartAsync`. Blocked partitions and every other partition
     failure are logged.
   - `SchemaMigrator` is registered (F15). No `AddHealthChecks` call exists (F23).
   - `Api_role_registers_no_worker_loops` asserts both exact lists.
   - **Pass.**
4. **End-to-end (F3).** I checked `ScenarioTests`.
   - Both bpmn.io fixtures run on PostgreSQL through four paths: approved, rejected, two approvals and expiry. Each
     ends with no task, job, incident or active-instance rows.
   - `erp.create-po` is registered as a keyed singleton that resolves the harness's `send-email` instance. It is the
     same object, so `h.Handler.Calls` sees both `notify` and `createPo`.
   - **Pass.**
5. **F17.** I checked every `variables` parameter in `IProcessEngine`.
   - `StartAsync` and `CompleteUserTaskAsync` carried the CONTRACT 9 text already. `SetVariablesAsync` now carries it
     too.
   - There are no other `variables` parameters.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1. A job-acquisition failure still does not back off** (`JobExecutor.RunAsync`, unchanged here).
  - **What happens.** That loop catches its own acquisition errors, waits the fixed `PollInterval` (500 ms) and logs
    `JobRoundFailed` at Error. The new backoff in `PollingLoop` never sees them, because `RunAsync` only throws for
    unexpected errors. In a database outage each node logs two errors a second. That is the symptom P15 fixed for the
    dispatcher.
  - **Fix.** Count consecutive acquisition failures in `RunAsync` and wait with the same `Backoff.Exponential`, capped
    at 60 s and reset after a successful acquisition.
- **M2. The fallback can open up to 500 savepoints in one transaction** (`OutboxStore.cs`, diff 180-194).
  - **What happens.** A savepoint that writes uses a subtransaction id. PostgreSQL caches 64 per backend. Past that,
    visibility checks across the whole cluster go to `pg_subtrans` while the transaction is open.
  - **When.** Only on the fallback path. It lasts until the bad rows are set aside, or repeats on each batch if a
    wrong constraint refuses everything. It matters at the 4000 commands/s target.
  - **Fix.** Cap the fallback's batch at about 64 rows (`rowByRow ? Math.Min(batchSize, 64) : batchSize`). Poisoned
    batches then drain in more, shorter transactions.
- **M3. In the API role, `MaintenanceOptions.MonthsAhead` is never validated**
  (`DatabasePreparationService.cs`, diff 535-546).
  - **What happens.** `EngineMaintenance`'s constructor checks it, but only the worker role builds that class. On an
    API-only host, `0` is accepted silently, so next month's partition is never prepared. A negative value is logged
    as a partition failure, and the host starts.
  - **Fix.** Validate the maintenance options once, for example with `.Validate(…)` where they are registered.
- **M4. Hosting tests depend on the wall-clock month** (`HostingTests.cs`, diff 1194-1195 and 1251).
  - **What happens.** `CurrentPartition()` reads `DateTime.UtcNow` again after the host has prepared the partitions.
    A run that crosses midnight at a month end would fail.
  - **Fix.** Register a `FakeTimeProvider` fixed at one instant for the hosts that only prepare the database. The
    smoke test can compute the month once, before it starts the host.

## Assessment

**Task quality:** Approved

**Reasoning:** The management operations add no new command path. The host starts in the right order and fails only on
a failed migration. P15's three decisions are implemented and tested, with set-aside limited to data errors. The four
Minors are polish. The one thing to act on before Task 11 is its brief's F10 test, which P15 has made wrong.

Counts: Critical 0 / Important 0 / Minor 4.
