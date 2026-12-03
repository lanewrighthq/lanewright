# Task 9 report: outbox dispatcher, history writer and partition maintenance

**Status:** DONE · **Commits:**
- `ee07bf7 fix(runtime): schedule due-now timer starts; no now() in tests` (Task 8 follow-ups)
- `c5d72a3 feat(runtime): outbox dispatcher, history writer and partition maintenance`

## Part 1: Task 8 follow-ups (`ee07bf7`)
- **P14 (M1).** `DefinitionStore.PlanTimerStarts` skips a one-off timer only when `DueAt < now`.
- **Tests:**
  - The `DueAt == now` case moved out of `Past_date_timer_start_is_not_scheduled`. In its place, the past case now uses the instant one tick before T0.
  - New `Timer_start_due_at_the_deploy_instant_is_scheduled_and_fires_once`, for both a `timeDate` equal to T0 and `PT0S`: it is scheduled at T0, fires once, and leaves no job.
- **RED:** both new cases failed with an empty `TimerStarts`. **GREEN** after the one-character change.
- **M2.** `now()` in `Deploy_waits_for_a_firing_and_removes_the_job_it_inserted` is now a parameter. No SQL `now()` is left in `src/` or `tests/`. The Core's `now()` hits are the expression language's function.
- Verified with the plain build (0 warnings, 0 errors) and the suite (914 + 259) before committing.

## Part 2: Task 9 (`c5d72a3`)

### `Engine.Persistence`

**`OutboxStore`**
- `DispatchHistoryAsync` runs in one read-committed transaction:
  1. take the batch;
  2. `HistoryPayload.Read` each row;
  3. re-insert the unreadable ones as `history_unreadable`, keeping tenant, payload and `created_at`;
  4. binary `COPY` into `history_event`;
  5. commit.
  - The take is `WITH taken AS MATERIALIZED (… ORDER BY id LIMIT … FOR UPDATE SKIP LOCKED) DELETE … USING taken RETURNING`. I used a materialized CTE instead of the brief's `IN (subquery)`: the planner may re-run such a subquery with `SKIP LOCKED` and take more rows than the limit. The meaning is the same.
  - Rows are sorted by id before writing, and the reader is closed before `COPY`.
  - `JsonException` and `FormatException` set a row aside. `HistoryPayload.Read` only throws `JsonException` (Task 5).
  - It does not log (F12).
- `GetBacklogAsync` counts only `kind = 'history'` (F16), across tenants (F20), capped at 10 000.
  - The oldest age is clamped at 0 when another node's clock is ahead.

**`HistoryStore.ReadAsync`** is tenant-scoped and ordered by `(instance_version, ordinal)`.

**`PartitionMaintenance`**
- `PartitionName` accepts only the two partitioned tables and a real month. It is the only place that builds DDL names.
- `EnsureAsync` (F5):
  - it runs under `pg_advisory_xact_lock(724_002)`;
  - each `CREATE TABLE IF NOT EXISTS … PARTITION OF` has its own savepoint;
  - bounds are UTC literals with `+00`;
  - a 23514 rolls back to the savepoint, and the other months are still created;
  - after the commit it throws **`BlockedPartitionsException : InvalidOperationException`**, naming the skipped partitions, with the last `PostgresException` as its inner exception.
- `DropExpiredAsync`:
  - it takes the advisory lock, and only then sets `lock_timeout = '500ms'`, so waiting for another node's maintenance does not time out;
  - it drops only names that match `{table}_yYYYYmMM` whole and lie before the cutoff month;
  - the default partitions are never dropped.
- `GetStatusAsync`: next month's partition is *attached* to both tables (`pg_inherits`), and whether either default partition has rows.

**`IdempotencyKeyStore.DeleteOlderThanAsync`** is as the brief gives it.

### `Engine.Runtime`

**`PollingLoop` (F27)** is one internal helper for all three background services: `JobExecutorService`, `OutboxDispatcherService` and `MaintenanceService`.
- It runs a round, then waits the interval unless the round reports more work.
- A failed round is logged and followed by a wait.
- Only shutdown ends the loop, quietly (F4).
- The job worker keeps its own pace (P12), so its "round" is its whole `RunAsync`. The loop only restarts it after a failure.

**`OutboxDispatcher`** logs one error when `SetAside > 0` (F12). **`OutboxDispatcherService`** goes on at once after a full batch.

**`EngineMaintenance.RunOnceAsync`** runs Ensure, then DropExpired (logging what it dropped), then deletes keys until a pass deletes none.
- A `BlockedPartitionsException` is logged (`PartitionsBlocked`) and the round goes on (F5).
- Every other failure propagates; `MaintenanceService` logs it and tries again.

**`MaintenanceService`** runs at start-up and then every `Interval`.

**Option checks** are made in the constructors of `OutboxDispatcher` (both options) and `EngineMaintenance`: all five options, with `MonthsAhead ≥ 1` so that the next month is always ready.
- The `Require` helper that `JobExecutor` and `CommandProcessor` each had is now the shared `OptionChecks`. This avoids a third and fourth copy.
- `OptionChecks.IsDelay` also refuses waits longer than `Task.Delay` accepts. Such a wait would throw out of the poll loop.

**`Log.cs`:** events 1010–1014.

**DI:** `AddEngineRuntime` now registers `OutboxStore`, `HistoryStore`, `PartitionMaintenance`, `IdempotencyKeyStore`, `OutboxDispatcher` and `EngineMaintenance`, plus `OutboxOptions` and `MaintenanceOptions`. Hosted services are left to Task 10.

**Harness:** `DispatchAsync()` (totals) and `HistoryAsync(id)`.

## TDD evidence
- **RED.** Tests and harness first, with every new behaviour stubbed (`NotImplementedException`). The filter `HistoryTests|PartitionTests|MaintenanceTests` gave `Failed: 41, Passed: 0, Total: 41`.
- **GREEN.** The same filter gave 41/41 on the first run.
- **One more test was added afterwards:** `Ensure_of_existing_partitions_does_not_wait_for_writers`.
  - It passed on its first run, so it pins existing behaviour rather than driving it.
  - It answers a risk I wanted checked: with the hourly maintenance, an `IF NOT EXISTS` that locked the parent table would stall every command writing `instance_summary` or history. PostgreSQL returns before taking the lock.
- **Final:**
  - `dotnet build BpmnEngine.slnx -warnaserror`: 0 warnings, 0 errors.
  - `dotnet test BpmnEngine.slnx`: Engine.Core.Tests 914/914, Engine.Integration.Tests 301/301. The integration suite was green on 3 runs.

**Mutation checks** (each reverted):

| Mutation | Tests that failed |
|---|---|
| outbox delete committed before the write | `Failed_write_leaves_the_outbox_untouched`, the two set-aside tests, the dispatcher-loop recovery |
| no rollback to the savepoint | both blocked-partition tests |
| backlog counts every kind | `Backlog_leaves_set_aside_rows_out_and_spans_every_tenant` |
| retention off by one | `Drop_expired_keeps_twelve_full_months` |

## Tests
All the tests in the brief are there. Review Focus 5 is `Event_in_a_month_without_partition_lands_in_default`.

F9(c): `Concurrent_maintenance_runs_do_not_fail` now asserts the exact set of partitions of both tables from `pg_inherits`, so each exists exactly once.

Added:
- **Outbox:**
  - a batch of only unreadable rows;
  - the set-aside row keeps tenant, payload and `created_at`, and is logged exactly once;
  - the backlog leaves out set-aside rows and spans tenants;
  - the 10 000 cap and a clamped negative age;
  - the loop survives a failing round;
  - option checks.
- **Partitions:**
  - names are built only for the two tables and real months, including an injection-shaped table name;
  - UTC month bounds under an `Europe/Istanbul` database time zone with a `+03:00` clock;
  - a drop leaves the defaults and an odd name alone;
  - a drop gives up on a locked table with `55P03` and succeeds later;
  - a blocked month is skipped while the others are created;
  - status needs the next month of every table, and checks both default partitions.
- **Maintenance:**
  - keys deleted in batches across tenants;
  - the key store's batch and cutoff;
  - expired partitions dropped through `RunOnceAsync`;
  - the round carries on past a blocked month;
  - the loop runs at start-up and survives a failing round;
  - option checks.

## Files changed
- **Created:**
  - `src/Engine.Persistence/Outbox/OutboxStore.cs`
  - `src/Engine.Persistence/History/HistoryStore.cs`
  - `src/Engine.Persistence/Partitions/PartitionMaintenance.cs`
  - `src/Engine.Persistence/Instances/IdempotencyKeyStore.cs`
  - `src/Engine.Runtime/History/{OutboxDispatcher,OutboxOptions,OutboxDispatcherService}.cs`
  - `src/Engine.Runtime/Maintenance/{EngineMaintenance,MaintenanceOptions,MaintenanceService}.cs`
  - `src/Engine.Runtime/{PollingLoop,OptionChecks}.cs`
  - `tests/Engine.Integration.Tests/Persistence/PartitionTests.cs`
  - `tests/Engine.Integration.Tests/Runtime/{HistoryTests,MaintenanceTests}.cs`
- **Modified:**
  - `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`
  - `src/Engine.Runtime/Log.cs` (F12)
  - `src/Engine.Runtime/Jobs/JobExecutorService.cs` (F27)
  - `src/Engine.Runtime/Jobs/JobExecutor.cs` and `src/Engine.Runtime/Commands/CommandProcessor.cs` (the shared option check only)
  - `tests/Engine.Integration.Tests/Infrastructure/RuntimeHarness.cs`

## Deviations from the brief
1. **`EngineMaintenance` takes an `ILogger<EngineMaintenance>`** that the brief's constructor does not list. F5 says maintenance treats the blocked-month exception the way F4 does: it logs and continues. Without a logger, it could only rethrow at the end of the round. It is resolved from DI, like every other service (F14).
2. **`BlockedPartitionsException`** is a subtype of the `InvalidOperationException` that F5 names. Maintenance catches only that, so any other `InvalidOperationException` (a broken connection, say) is not taken for a blocked month.
3. **The take statement** is a materialized CTE rather than `IN (subquery)`, as above.

## Self-review
- All SQL is parameterized, except:
  - the partition DDL, whose names come only from the two table constants and year/month integers;
  - the `DROP`, whose name must match the whole partition pattern.
- Outside the global scans, every statement is tenant-scoped. The cross-tenant ones are dispatch, backlog, key cleanup and partition status.
- No analyzer rule was turned off, and there is no `[SuppressMessage]`.

## Concerns
None.

## Disputed findings
None.
