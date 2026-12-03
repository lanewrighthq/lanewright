# Task 9 review: outbox dispatcher, history, partitions (with the Task 8 follow-up)

Base `a35e600`, head `c5d72a3`, two commits: `ee07bf7` (P14 follow-up) and `c5d72a3` (Task 9). Diff
`review-t9-r0.diff`. I read all the production code in full. I read the key tests in full: concurrent maintenance,
the blocked month, the failed write, and the P14 tests. I skimmed the rest by name. I read nothing outside the
diff, and I re-ran no tests. The controller verified 0 warnings, Core 914/914 and Integration 301/301.

## Spec Compliance

- ✅ **Spec compliant.**
  - **API.** The brief's API is present:
    - `OutboxBacklog`, `DispatchResult`, `OutboxStore` with `SetAsideKind`, `DispatchHistoryAsync` and
      `GetBacklogAsync`;
    - `HistoryStore.ReadAsync`;
    - `PartitionMaintenance` with `AdvisoryLockKey = 724_002`, `Tables`, `PartitionName`, `EnsureAsync`,
      `DropExpiredAsync` and `GetStatusAsync`;
    - `IdempotencyKeyStore.DeleteOlderThanAsync`;
    - `OutboxOptions`, `OutboxDispatcher` and its service;
    - `MaintenanceOptions` with the brief's defaults, `EngineMaintenance` and its service;
    - the harness methods `DispatchAsync` and `HistoryAsync`.
  - **DI.** The six new singletons and two options are registered, with no hosted services (Task 10's job).
  - **Tests.** All brief tests are present.
- **Deviations the report states.** I accept all three:
  - **`EngineMaintenance` takes an `ILogger`.** F5's "log and continue" needs one, and it is resolved from DI (F14).
  - **`BlockedPartitionsException : InvalidOperationException`.** It is narrower than F5's base type, so a broken
    connection is never taken for a blocked month.
  - **The `MATERIALIZED` CTE take** (`OutboxStore.cs`, diff 171-176) instead of `IN (subquery)`. The meaning is the
    same, and the reason is sound: a subquery with `SKIP LOCKED` that the planner re-runs could take more rows than
    the limit.
- **Extra.** Both extras are justified:
  - `PollingLoop.cs` is F27's helper.
  - `OptionChecks.cs` merges the copies of `Require` that `JobExecutor` and `CommandProcessor` each had, before a
    third and fourth were made. It also refuses waits too long for `Task.Delay`.
- ⚠️ **Cannot verify from this diff:**
  - **Task 10.** It registers `OutboxDispatcherService` and `MaintenanceService` for the host roles, and runs
    migration and partition preparation at startup (K39).
  - **Task 12.** `GetStatusAsync` and `GetBacklogAsync` feed its health check and gauges. A default partition with
    rows must turn the health check `Degraded` (Review Focus 5).

## Strengths

- **The dispatch is one read-committed transaction.** It takes the batch, reads every row, re-inserts the unreadable
  ones as `history_unreadable` (keeping tenant, payload and `created_at`), runs one binary `COPY`, and commits. A
  failure anywhere disposes the transaction, which rolls it back. The mutation "commit the outbox delete first" fails
  four tests.
- **`EnsureAsync` is written the way F5 asks.**
  - It runs under the advisory lock, with a savepoint per partition.
  - A 23514 rolls back only that savepoint, and the other months are still created.
  - The skipped partitions are named in an exception thrown after the commit, which maintenance logs before going
    on.
  - The bounds are UTC literals with `+00`. A test pins them under an `Europe/Istanbul` session with a `+03:00`
    clock.
- **`DropExpiredAsync` sets `lock_timeout` only after it holds the advisory lock,** so waiting for another node's
  maintenance cannot time out. It drops only names that match the whole `{table}_yYYYYmMM` pattern and are older
  than the cutoff month, so the defaults are never dropped.
- **`Ensure_of_existing_partitions_does_not_wait_for_writers`** checks that an hourly `IF NOT EXISTS` on partitions
  that already exist never queues behind command transactions. That was the risk that mattered most for throughput.
- **One `PollingLoop` serves all three services.** The job worker, which sets its own pace (P12), is treated as a
  single round that only a failure restarts. This removes the duplicated loop with no special case.

## Task-specific risks (one focused check each)

1. **Exactly-once history (K36, K37, F12).** I checked `OutboxStore.DispatchHistoryAsync`/`TakeAsync`/`SetAsideAsync`/
   `CopyAsync` (diff 193-327) and the tests at diff 1551-1641.
   - **Take and write.** `DELETE … RETURNING` and the binary `COPY` share one transaction. The reader is closed
     before `COPY`, and an import that is not completed writes nothing.
   - **Failure.** `Failed_write_leaves_the_outbox_untouched` uses a CHECK that fails the `COPY`. Afterwards the
     outbox still has its `history` row and `history_event` is empty. Once the constraint is dropped, the next round
     writes 5 events.
   - **Two dispatchers.** `Two_dispatchers_write_every_event_exactly_once` gives 550 distinct
     `(instance, version, ordinal)` rows and an empty outbox.
   - **Order and token ids.** The read is ordered by `(instance_version, ordinal)`, and `token_id` is written as a
     uuid or `NULL`. `History_is_written_in_effect_order` checks the exact 11-event sequence.
   - **Unreadable rows (K37).** They are re-inserted under `history_unreadable` in the same transaction, and the rest
     is dispatched.
   - **Logging (F12).** The store does not log. `OutboxDispatcher` logs the set-aside count at Error.
   - **Pass.** One availability gap: M1.
2. **Partitions (F5, K38, Review Focus 5, F9c).** I checked `PartitionMaintenance` (diff 408-506) and the tests at
   diff 1254-1433.
   - **Per-partition savepoints.** A blocked month is skipped and named, and the other months are committed.
     `A_month_blocked_by_rows_in_default_is_skipped_and_the_others_are_created` shows this: `history_event_y2026m12`
     is skipped, while `instance_summary_y2026m12` and the other months exist.
   - **Startup.** `EngineMaintenance` catches `BlockedPartitionsException` and goes on, so a blocked month does not
     stop startup. See M3 for lock waits.
   - **Retention.** `cutoff = month(now) − 12`, and a partition is dropped only when its month is before that.
     `Drop_expired_keeps_twelve_full_months` pins the brief's example.
   - **Lock timeout.** `DROP` runs under `lock_timeout = '500ms'`. `Drop_gives_up_when_the_table_is_locked` gets
     55P03 and succeeds later. The failure propagates to `MaintenanceService`, which logs it and retries next
     interval (see M2 for what that skips).
   - **Exactly once (F9c).** Four concurrent Ensure-plus-Drop runs end with exactly the expected set of
     `pg_inherits` children per table.
   - **Review Focus 5.** An event in a month with no partition lands in `history_event_default`.
   - **Pass.**
3. **Loop robustness (F4, F27).** I checked `PollingLoop.cs` (diff 1078-1126) and the three services.
   - **Nothing escapes.** Every exception except a shutdown `OperationCanceledException` is logged through the
     caller's `[LoggerMessage]` action, followed by the interval wait. Shutdown ends the loop quietly.
   - **One loop.** `JobExecutorService`, `OutboxDispatcherService` and `MaintenanceService` all use the same
     helper. The old hand-written loop in `JobExecutorService` is gone (diff 823-859).
   - **Pass.**
4. **Backlog semantics (F16, F20).** I checked `BacklogSql`, `GetStatusAsync` and `IdempotencyKeyStore`.
   - **F16.** The backlog counts only `kind = 'history'` (a parameter), capped at 10 000. The age is clamped at 0.
     `Backlog_leaves_set_aside_rows_out_and_spans_every_tenant` covers it.
   - **F20.** The new cross-tenant statements are all maintenance or monitoring:
     - the dispatch take, the outbox dispatch the Global Constraints allow;
     - the backlog;
     - the default-partition `EXISTS` and the `pg_inherits` checks;
     - the key cleanup.

     `HistoryStore.ReadAsync` is tenant-scoped.
   - **Pass.**
5. **The P14 follow-up.** I checked commit `ee07bf7`.
   - **Comparison.** `DefinitionStore.cs:177` is now `occurrence.DueAt < now`.
   - **Due-now test.** `Timer_start_due_at_the_deploy_instant_is_scheduled_and_fires_once` covers a `timeDate`
     equal to T0 and `PT0S`. Each is scheduled at T0, fires once in one round, starts one instance, and leaves no
     job.
   - **Past-date test.** Its boundary case moved to one tick before T0.
   - **No `now()`.** The test's `now()` is replaced by `@dueAt`. A grep of the diff finds no `now()` left in test
     SQL.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1. A dispatch failure that repeats every time stalls all history and logs an error every 250 ms**
  (`PollingLoop.cs`, diff 1097-1123; `OutboxDispatcherService.cs`, diff 669-674).
  - **What happens.** If the head batch can never be written, every round fails at once and waits only the 250 ms
    poll interval. Examples: a row whose events violate a constraint, or a partition that stays locked. History
    then stops for every tenant behind that batch, and an Error is logged four times a second.
  - **Why K37 does not help.** It covers only rows whose JSON cannot be read.
  - **Fix.**
    - Give `PollingLoop` a growing wait after consecutive failures: the shared `Backoff.Exponential`, capped at about
      a minute and reset on success.
    - Optionally, when the `COPY` of a batch fails, retry its rows one at a time and set aside only the one that
      fails, as an extension of K37. That part is a controller call.
- **M2. A `DROP` that times out on its lock skips the idempotency-key cleanup for that round**
  (`EngineMaintenance.cs`, diff 955-965).
  - **What happens.** `DropExpiredAsync`'s 55P03 propagates out of `RunOnceAsync` before the key deletion runs. If a
    partition stays busy at every maintenance hour, old keys pile up.
  - **Fix.** Either delete the keys before dropping, or catch `PostgresException { SqlState: LockNotAvailable }` the
    way `BlockedPartitionsException` is caught: log it and go on.
- **M3. `EnsureAsync` waits on table locks with no timeout** (`PartitionMaintenance.cs`, diff 408-448).
  - **What happens.** Creating a new month's partition needs a strong lock on the parent table. Behind a long
    transaction on `history_event` or `instance_summary`, the `CREATE` waits, and every command that writes the table
    then queues behind the waiting lock request.
  - **When.** The existing-partition case is already safe; the report's test shows that. The risk is the monthly
    creation and the startup run (K39).
  - **Why a timeout is safe.** `MonthsAhead = 2` leaves about two months of slack, so failing fast costs nothing.
  - **Fix.** Use the same `SET LOCAL lock_timeout = '500ms'` after the advisory lock. Treat a 55P03 on one
    partition like a blocked one: roll back to the savepoint, report it, and retry next interval.

## Assessment

**Task quality:** Approved

**Reasoning:** History is written exactly once, in one transaction, with unreadable rows set aside. Partitions are
built per month under savepoints, with UTC bounds and safe naming. Retention and the `DROP` lock timeout follow K38,
and one polling loop serves all three services. The P14 follow-up is done. What remains is availability polish: a
backoff for a failure that repeats, key cleanup surviving a drop timeout, and a lock timeout for partition creation.

Counts: Critical 0 / Important 0 / Minor 3.
