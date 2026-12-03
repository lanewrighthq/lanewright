# Task 4 review: instance store (optimistic locking, summary table)

Base `5a0d983`, head `e93a8bf`, diff `review-t4-r0.diff` (6 new files, +823). Read in one pass. Outside the diff I
read only `src/Engine.Persistence/Migrations/Scripts/0001_initial.sql` (table and partition shapes, for risks 2 and
3), `src/Engine.Core/Execution/InstanceState.cs:6-12` (the `InstanceStatus` members, for risk 2) and
`tests/Engine.Integration.Tests/Infrastructure/DatabaseTest.cs` (the `ScalarAsync` and `Ct` helpers). No tests re-run:
nothing in the code raised a doubt that the reported 83/83 (controller-verified) does not answer.

## Spec Compliance

- ✅ **Spec compliant.**
  - The brief's types appear exactly as specified: `StoredInstance`, `InstanceTargetKind`, `InstanceTarget` with its
    three factories, `InstanceView`, `InstanceCommit` with `ConsumedJobId`/`IdempotencyKey`, `CommitOutcome` with
    all four members, `IInstanceStore`, and `PostgresInstanceStore(NpgsqlDataSource)`
    (`IInstanceStore.cs:12-116`, `PostgresInstanceStore.cs:13`).
  - The four state commands match the brief's table one for one (`PostgresInstanceStore.cs:114-172`). They use
    positional `$n` parameters, version 1 on insert, `version = version + 1`, `status = State.Status.ToString()` and
    `ended_at = InstanceEnded.At`. On the v>0 ending path, `started_at`, `business_key` and `definition_id` come
    from the deleted row.
  - `LoadAsync` takes no lock. It runs one query per target kind and reads `state` as `byte[]`
    (`PostgresInstanceStore.cs:34-53`). `FindAsync` reads `process_instance`, or `instance_summary` once the
    instance has ended (`:55-81`). `state` is written as `NpgsqlDbType.Jsonb` from UTF-8 bytes (`:194-195`).
  - No other effects, `ConsumedJobId` or `IdempotencyKey` are written, as the brief says (Task 5).
  - All 11 brief tests are present and match their specs: `InstanceStoreTests.cs:42, 59, 76, 119, 138, 151, 178,
    192, 266, 280, 341`.
  - `Processes` and `CoreRun` match the produced signatures. `CoreRun.Time` starts at 2026-01-01T00:00:00Z,
    `Commit` uses `Serialize(result.State)` and `Time.GetUtcNow()` (`CoreRun.cs:26, 45-56`).
  - Global constraints checked:
    - Every query filters on `tenant_id`.
    - Every timestamp is sent through `Pg.Utc` (`:197-198`).
    - SQL text is constant.
    - Dapper columns are named with `AS` to the record's fields (`:63-64`).
    - Raw Npgsql is used only where bytes or a batch are involved.
    - Enums are stored as their C# names.
    - `Ct` is passed on every call.
- Extra: `tests/Engine.Integration.Tests/Infrastructure/ProcessesTests.cs` is not in the brief's file list. It is a
  small, justified guard that every body parses (Minor M4). The eight extra store tests are in scope and strengthen
  the brief's ones; none is over-engineering.
- ⚠️ Cannot verify from this diff (forward checks for the controller):
  - **Task 5:** the whole batch runs in one `ExecuteNonQueryAsync` before `RecordsAffected` is checked
    (`PostgresInstanceStore.cs:99-100`). If the state command affects 0 rows and a later effect command then raises
    an error (a unique violation on an idempotency key, say), the caller gets a `PostgresException`, not `Conflict`.
    Task 5 must decide which outcome wins: Conflict before DuplicateKey or the reverse. It should test the
    "stale version and a duplicate key" case.
  - **Task 6:** a straight-through start stores `started_at = commit.Now` and `ended_at = InstanceEnded.At`. If the
    runtime reads `Now` after `Execute`, `started_at > ended_at` (report concern 1). Task 6 should take `Now` from
    before the run.
  - **Task 6:** a repeated `ExpectedVersion = 0` active start reaches the caller as an Npgsql `PostgresException`
    (23505), as the brief's test mandates (`InstanceStoreTests.cs:266-277`). Runtime can only handle it by catching
    an Npgsql type. Task 6 should not need to, because ids come from `IIdGenerator`, but check it.

## Strengths

- The conflict path is right. The state command is the first one in the batch (`:98`). Any `RecordsAffected != 1`
  rolls back (`:100-104`), and `await using` rolls back on every exception path, so a conflict cannot leave a
  partial write.
- Read committed is chosen explicitly (`:91-94`), with the reason stated: under a stricter level a waiting writer
  would get a serialization error instead of the 0-row conflict. A careful, non-obvious choice.
- The v>0 ending is a single `WITH gone AS (DELETE … RETURNING) INSERT … SELECT FROM gone` (`:158-172`). The delete
  and the summary insert succeed or fail together. A stale version deletes nothing and therefore inserts nothing.
- The `ArgumentException` for an ended state without `InstanceEnded` is raised before a connection opens (`:139-141`)
  and is tested (`InstanceStoreTests.cs:326-338`).
- Mutation checks are reported, and they are why two tests were strengthened:
  - The concurrency test is now a theory with 8+0, 0+8 and 4+4 commits, and it asserts "exactly one table holds the
    instance" (`InstanceStoreTests.cs:93-116`).
  - The tenant-join test now has a deterministic stray row (`:228-254`).
- `FindAsync` is one `UNION ALL` statement, so an instance that is ending is never missed or seen twice under read
  committed (`:58-71`).
- `Boundary_cycles_and_join_arrivals_survive_jsonb` (`:300-323`) checks that jsonb's member reordering does not
  break the cases the serializer is most likely to get wrong, and that the stored state runs on.

## Task-specific risks (one focused check each)

1. **Version guard.** Checked `PostgresInstanceStore.cs:83-108`.
   - The state command is the batch's first and only command.
   - `RecordsAffected != 1` leads to `RollbackAsync` and `Conflict`, and anything else commits. An exception
     disposes the transaction, which rolls it back.
   - The guard applies to both v>0 commands: the UPDATE `WHERE … AND version = $3` and the DELETE in the CTE.
   - The caller gets a distinct `CommitOutcome.Conflict`.
   - The tests cover a stale update (`:76-91`), a stale ending (`:138-148`) and the concurrent races (`:93-116`).
   - No side-table writes exist yet. The structure guarantees none would survive a rollback, but see the Task 5 ⚠️.
   - **Pass.**
2. **Ended instances.** Checked `:139-172` against `0001_initial.sql:25-35`.
   - The DELETE and the summary INSERT are in one statement inside the transaction (K7/K8).
   - `status` is `State.Status.ToString()`, so `Completed`, `Terminated` and `Cancelled` are stored by name
     (`InstanceState.cs:6-12`).
   - `started_at` comes from the deleted row. `ended_at` comes from `InstanceEnded.At`.
   - An ending at the first command goes straight to the summary, with `started_at = Now`.
   - Tests: the active row is gone (`:130`), `FindAsync` returns the exact view with T0 and T0+1h (`:131-133`), and
     `LoadAsync` returns null (`:134`). The cancelled status is kept (`:164-175`).
   - Nothing is left behind. `Terminated` is untested (M3).
   - **Pass.**
3. **Review Focus 5.** Checked `InstanceStoreTests.cs:341-351` and `0001_initial.sql:34-35`.
   - The migration creates only `instance_summary_default`. No monthly partitions exist before Task 9, so May 2031
     truly has no partition.
   - The commit succeeds, and `tableoid::regclass::text` proves the row landed in `instance_summary_default`.
   - It meets the brief's requirement. Because no month has a partition, the test cannot show the contrast "this
     month has one, the missing month falls to default" (M1).
   - **Pass.**
4. **Tenant scoping and loading.** Checked every SQL text in `PostgresInstanceStore.cs`.
   - `LoadByInstance` filters on `tenant_id = $1`. The task and incident loads filter on `t.tenant_id = $1` and join
     on `i.tenant_id = t.tenant_id` (`:15-30`).
   - `FindAsync` filters both arms on `@tenantId` (`:58-71`). UPDATE, DELETE and both INSERTs carry `$1`.
   - The tests cover reading across tenants (`:192-204`), committing across tenants with update and ending
     (`:206-223`) and joins with a same-id twin and a stray row (`:228-254`).
   - Load returns `(id, definition_id, version, state bytes)`. The bytes deserialize with `InstanceStateSerializer`
     and match deep-equal (`:42-57, 59-73`).
   - A missing row is `LoadAsync → null`, while a stale version is `CommitAsync → Conflict`, so the two can be told
     apart. `CommitAsync` on a missing row also returns `Conflict`, as `IInstanceStore.cs:82-86` documents. Task 6
     tells the cases apart with `FindAsync`, as A17 intends.
   - **Pass.**
5. **The `IInstanceStore` seam (K4).** Checked `IInstanceStore.cs` in full.
   - The only import is `Engine.Core.Execution`.
   - Three async methods take only BCL, Core and Persistence-record types, and no Npgsql type appears in a
     signature.
   - `InstanceCommit` is a plain `init` record. A fake can implement the interface in a few lines and return
     `Conflict` on demand, or throw to simulate a crash, which is what Task 6 needs.
   - The only Npgsql leak is the 23505 exception on a duplicate active start, which the brief mandates (see the
     Task 6 ⚠️).
   - **Pass.**

Also checked: tests compare timestamps read from the database by equality (`:55, 131-133, 160, 184-186`). The
Global Constraints discourage that because `timestamptz` keeps only microseconds. Here every value comes from a fake
clock at whole seconds, so nothing is truncated and the brief mandates these comparisons. Not a finding.

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1 — `InstanceStoreTests.cs:341-351`: the Review Focus 5 test has no contrast.**
  - With only a default partition in the schema, every month falls into default. The test would pass the same way
    if partition routing were misconfigured.
  - Fix: add a 2026-01 partition by SQL in the test. Commit one instance at T0 and assert it lands in
    `instance_summary_2026_01`, then commit the 2031-05 one and assert it lands in default.
  - Task 9 and Task 12 cover the same focus point from the maintenance side, so this is polish.
- **M2 — `PostgresInstanceStore.cs:143-156` and `:61`: no database guard against reusing an id when an instance ends
  at its first command.**
  - An `ExpectedVersion = 0` ending commit succeeds even if the id is active, or already in the summary at another
    `ended_at`, because the PK includes the partition key.
  - `FindAsync` then hits two rows, and `QuerySingleOrDefaultAsync` throws an unhelpful `InvalidOperationException`.
  - The implementer reports this (concern 2), and the design relies on `IIdGenerator`.
  - Fix, if it is to be closed: add `WHERE NOT EXISTS (SELECT 1 FROM process_instance WHERE tenant_id = $1 AND id =
    $2)` on the first-command summary insert, which turns the reuse into `Conflict`. Alternatively, record it as an
    accepted limitation.
- **M3 — `InstanceStoreTests.cs:164-175`: no test ends with `Terminated`.**
  - `Completed` and `Cancelled` are covered. `Terminated` takes the same `!= Active` path, so the risk is low.
  - Fix: add a terminate-end case to the cancelled-status test, as an `InlineData`.
- **M4 — `tests/Engine.Integration.Tests/Infrastructure/ProcessesTests.cs`: a file outside the brief's file list.**
  - It is benign and useful: it catches a broken body for later tasks early.
  - It is noted only because the file list was exact.

## Assessment

**Task quality:** Approved

**Reasoning:** The commit transaction is correct: the state command comes first, exactly one affected row is
required, rollback is guaranteed and the isolation level is explicit. The ending path is a single atomic CTE, every
query is tenant-scoped, and the tests were hardened by mutation. The seam is clean and fakeable. What remains is
test-contrast polish and one documented reliance on unique ids.

Counts: Critical 0 / Important 0 / Minor 4.
