# Task 5 report: effect applier

**Status:** DONE_WITH_CONCERNS · **Commit:** `f74dc5b feat(persistence): apply effects, history outbox row and idempotency key in the state transaction`

## What was built

- **`EffectBatchWriter.Append(batch, commit, newVersion)`** (`src/Engine.Persistence/Instances/EffectBatchWriter.cs`)
  - Adds one command per effect, in list order, as the brief's table maps them.
  - `UserTaskCreated` → `INSERT user_task`; `UserTaskCompleted` / `UserTaskCancelled` → `DELETE user_task`.
  - `JobScheduled` → `INSERT job`, with `kind = Kind.ToString()`. `attempts`, `locked_*`, `payload` and `definition_id` keep their defaults or NULL.
  - `JobCancelled` → `DELETE job`.
  - `IncidentRaised` → `INSERT incident`, with `created_at = commit.Now`; `IncidentResolved` → `DELETE incident`.
  - `HistoryRecorded` and `InstanceEnded` produce no command. Any other effect type throws `NotSupportedException`.
  - After the effects comes one `outbox` row (`kind = 'history'`, `created_at = commit.Now`), only if the commit has history.
  - It also exposes `DeleteJobSql` and `DeleteJob(…)`, which the store reuses for the consumed job and for `ConsumeJobAsync`.
- **`HistoryPayload`** and **`HistoryEntry`** (`src/Engine.Persistence/Outbox/HistoryPayload.cs`)
  - `Write` returns `null` when no effect records history. Otherwise it returns the documented shape `{"instanceId","version","events":[{kind, elementId?, tokenId?, at, data?}]}`.
  - Events follow effect order. Members whose value is null are left out.
  - The four runtime records (`UserTaskCreated`, `UserTaskCompleted`, `IncidentRaised`, `IncidentResolved`) carry the brief's `data` members.
  - `at` is always the UTC round-trip `"O"` form, e.g. `2026-01-01T00:00:00.0000000+00:00`. It is formatted by hand because `Utf8JsonWriter` drops a zero fraction.
  - `Read` checks the structure and throws `JsonException` for any unreadable content:
    - not JSON, or trailing content;
    - a missing or wrong-kind member;
    - a GUID or date that does not parse;
    - text that is not valid UTF-16 (the `InvalidOperationException` from `GetString` is wrapped).
  - It ignores unknown members, so an older node can read what a newer one wrote.
- **`IInstanceStore` / `PostgresInstanceStore`**
  - New `ConsumeJobAsync(tenant, jobId)`: a tenant-scoped DELETE. A job that is already gone is not an error.
  - New `FindAppliedKeyAsync(tenant, key)`: returns `instance_id` or `null`.
  - `CommitAsync` builds the whole batch before it opens a connection, in this order:
    1. the state command;
    2. the effects;
    3. the outbox row;
    4. the consumed-job DELETE;
    5. the idempotency-key INSERT (`created_at = commit.Now`).
  - Because the batch is built first, an unknown effect fails before anything touches the database.
  - Outcomes:
    - **P7:** if the batch throws a `PostgresException` and the state command affected 0 rows, the result is `Conflict`.
    - `23505` on `idempotency_key_pkey` gives `DuplicateKey`.
    - Any other exception, including a failure of the state command itself (the 23505 on a second start), is rethrown.
    - After a clean run, a state row count other than 1 gives `Conflict`.
  - Every non-committed outcome rolls back explicitly.
- **`Pg`**: the positional batch-parameter helpers (`Command`, `Text`, `TextArray`, `Uuid` and `Uuid(Guid?)`, `Integer`, `Bigint`, `Jsonb`, `Timestamp`) moved out of `PostgresInstanceStore` into `Pg`. `Pg` is documented as "how the engine's values go to PostgreSQL", and both the effect writer and later stores (JobStore, timer start) need these helpers. `Timestamp` always sends `Pg.Utc(value)`, which covers Review Focus 2.

## TDD evidence

**RED 1** (compile: the API does not exist yet). Command: `dotnet build tests/Engine.Integration.Tests`
```
EffectApplierTests.cs(6,26): error CS0234: The type or namespace name 'Outbox' does not exist in the namespace 'Engine.Persistence'
EffectApplierTests.cs(38,38): error CS0246: The type or namespace name 'HistoryEntry' could not be found
HistoryPayloadTests.cs(5,26): error CS0234: The type or namespace name 'Outbox' does not exist in the namespace 'Engine.Persistence'
```
**RED 2** (stubs throwing `NotImplementedException`, and `CommitAsync` still writing only the state). Command: `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~EffectApplierTests|FullyQualifiedName~HistoryPayloadTests"`
```
Failed!  - Failed:    32, Passed:     0, Skipped:     0, Total:    32
```
- Every HistoryPayload test failed on `NotImplementedException`.
- Every EffectApplier test failed for one of two reasons: rows were missing (no effects written) or a stub threw.

**Intermediate failures, fixed on the way:**
- `Payload_has_the_documented_shape`: the default encoder wrote `+` as `+`. The writer now uses relaxed escaping; see below.
- `InstanceStoreTests.Second_insert_of_the_same_instance_fails` (Task 4) broke when my first P7 filter relied on `PostgresException.BatchCommand`.
  - A probe showed that `BatchCommand` is **null** in Npgsql 10.0.4 for a batch error.
  - The same probe showed `RecordsAffected` is `-1` for a command the server did not complete, and the actual count (0 or 1) for one it did.
  - The filter is now `stateCommand.RecordsAffected == 0`: the state command ran and found another version.
- `User_task_effects_create_and_delete_the_row`: Dapper cannot map `text[]` into a record constructor. The test now reads `array_to_string(candidate_groups, ',')`.

**GREEN.** The same filter plus `InstanceStoreTests` gave `Passed! - Failed: 0, Passed: 53, Total: 53`.

**Mutation check of P7:** with the `== 0` filter disabled, both `Stale_version_with_a_duplicate_key_is_a_conflict` cases failed (they got `DuplicateKey`). With the filter restored, they pass.

**Final, before the commit:**
- `dotnet build BpmnEngine.slnx -warnaserror` → 0 warnings, 0 errors.
- `dotnet test BpmnEngine.slnx` → Engine.Core.Tests 914/914, Engine.Integration.Tests 115/115.

## Tests

**`EffectApplierTests`.** All the tests in the brief:
- user task, job and incident rows;
- list order;
- the timer `+03:00` date stored as 06:00Z (Review Focus 2);
- one history row per command;
- conflict rollback;
- consumed job (kept on conflict, deleted on commit);
- tenant-scoped `ConsumeJobAsync`;
- idempotency key across instance A, instance B and tenant t2;
- load by task and by incident;
- cancel leaves no rows;
- an unknown effect type is refused and nothing is written.

Added beyond the brief:
- `Stale_version_with_a_duplicate_key_is_a_conflict(ending: false/true)`: the P7 test, for both the update path and the ending-CTE path.
- `Duplicate_key_on_an_update_writes_nothing`: `ExpectedVersion > 0` plus a duplicate key gives `DuplicateKey`; the version, task and summary are unchanged.
- `A_command_without_history_writes_no_outbox_row`.
- `Fixture_processes_store_every_effect_they_produce`: a parallel fork with a cycling non-interrupting boundary.
- The history test also checks that the second commit's payload carries version 2.

**`HistoryPayloadTests`.**
- `Payload_round_trips`: all four runtime records plus `HistoryRecorded` with data that includes a JSON `null`. A non-UTC `at` reads back as UTC.
- `Payload_has_the_documented_shape`: the exact bytes.
- `Effects_without_history_give_no_payload`.
- `Unreadable_payload_is_refused`: 11 cases, including `{"instanceId":"not-a-guid"}` (preflight A27).

## Files changed

- Created: `src/Engine.Persistence/Instances/EffectBatchWriter.cs`, `src/Engine.Persistence/Outbox/HistoryPayload.cs`, `tests/Engine.Integration.Tests/Persistence/EffectApplierTests.cs`, `tests/Engine.Integration.Tests/Persistence/HistoryPayloadTests.cs`
- Modified: `src/Engine.Persistence/Instances/IInstanceStore.cs`, `src/Engine.Persistence/Instances/PostgresInstanceStore.cs`
- Modified outside the brief's list:
  - `src/Engine.Persistence/Pg.cs`: the shared parameter helpers, explained above.
  - `tests/Engine.Integration.Tests/Persistence/InstanceStoreTests.cs`: one comment only. It said "effects are not written yet", which is no longer true.

## Self-review

- Every SQL text is constant, every value is a parameter, and every statement filters by `tenant_id`.
- Every `DateTimeOffset` goes through `Pg.Timestamp`, and so through `Pg.Utc`.
- The row budget holds: 1 state row, plus the effect rows, plus at most 1 outbox row, plus the consumed job, plus at most 1 key. Nothing writes to `history_event`.
- `ExecutionResult.State` and `commit.Effects` are only read.
- Lock order is unchanged: the state row first, so a loser blocks before it touches anything else. Effect rows belong to one instance, so two commits cannot lock them in opposite orders. A key collision between two instances only waits on the key row.
- The state command's `RecordsAffected` is read only after the batch has run (or failed). P7 does not depend on `BatchCommand`, which Npgsql leaves null.
- **Relaxed JSON escaping** (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`) is used for the history payload only. It goes only into a `jsonb` column, never into HTML. It keeps the brief's `+00:00` literal and keeps non-ASCII text unescaped, which means smaller payloads. `jsonb` stores the decoded value either way.
- No analyzer rule was turned off and there is no `[SuppressMessage]`.

## Concerns

1. **P7 relies on the value of `NpgsqlBatchCommand.RecordsAffected`** after a batch error.
   - The value is `-1` for a command the server did not complete and the actual count for one it did.
   - This is observed Npgsql 10.0.4 behaviour (the `StatementType`/`Rows` of the `CommandComplete` that was processed), not a documented guarantee.
   - Both directions are pinned by tests: `Stale_version_with_a_duplicate_key_is_a_conflict` (0 → Conflict) and `Idempotency_key_is_stored_with_the_commit` / `Duplicate_key_on_an_update_writes_nothing` (1 → DuplicateKey). An Npgsql upgrade that changes the behaviour turns those tests red.
   - The alternative is `INSERT … ON CONFLICT DO NOTHING` for the key, with a check on its row count. It needs no exception path, but it departs from the brief's "23505 on `idempotency_key_pkey`" wording, so I did not choose it. It is a controller call if preferred.
2. **The consumed-job DELETE's row count is not checked.** The brief gives no rule for it, and `JobGone` belongs to Task 8's `CommitTimerStartAsync`. A commit whose consumed job has already gone still commits. This is safe: a stale job command re-run on the new version yields `Changed == false`.
3. `HistoryPayload.Read` throws only `JsonException`, never `FormatException`, including for a malformed GUID or date. The brief allows either, and Task 9 catches both.

## Disputed findings

None.

---

# Fix report 1: ruling P9, idempotency key via ON CONFLICT

**Status:** DONE · **Commit:** `d85d184 fix(persistence): idempotency key via ON CONFLICT, no error-path inference`

## What changed

- **Key insert.** It is now `INSERT INTO idempotency_key … ON CONFLICT (tenant_id, key) DO NOTHING`. A key the tenant used before inserts no row instead of raising 23505.
- **No catch clauses.** `CommitAsync` no longer catches anything; the `idempotency_key_pkey` constant is gone. Any `PostgresException` from the batch, including a failure of the state command itself, now propagates. Nothing is inferred from an error path.
- **Outcome, read only from row counts after a clean batch, version guard first:**
  - state command `RecordsAffected != 1` → `Conflict` (P7), even when the key was also a duplicate;
  - otherwise, key command `RecordsAffected == 0` → `DuplicateKey`;
  - otherwise `Committed`.
- **Rollback.** Every outcome except `Committed` rolls the transaction back, so a duplicate key writes nothing, as before.
- **Concurrency.** Under read committed, `ON CONFLICT DO NOTHING` waits for another transaction that is inserting the same key. If that one commits, this insert adds no row (`DuplicateKey`). If it rolls back, this one inserts its own row. This is documented in a code comment and pinned by a new test.
- **XML doc** of `IInstanceStore.CommitAsync`: "`Conflict` whenever the instance was not at the expected version, even if the key was used before as well; otherwise `DuplicateKey` if the tenant used the key before."
- **Brief wording.** The brief's "`idempotency_key_pkey` üzerinde `23505` → `ROLLBACK` + `DuplicateKey`" is superseded by P9. The outcome is unchanged; only the mechanism differs, which is the ON CONFLICT row count.
- **Concern 1 of the first report is resolved:** nothing depends on `RecordsAffected` after a batch error any more. Concerns 2 and 3 were accepted as they stand.

## Tests

- Kept unchanged, all passing:
  - `Stale_version_with_a_duplicate_key_is_a_conflict(ending: false/true)`
  - `Idempotency_key_is_stored_with_the_commit`
  - `Duplicate_key_on_an_update_writes_nothing`
- Added `Concurrent_starts_with_one_key_let_exactly_one_through`. Eight parallel starts of different instances share one key. Exactly one is `Committed` and the rest are `DuplicateKey`. `FindAppliedKeyAsync` names the winner, and there is 1 `process_instance`, 1 `user_task` and 1 `outbox` row.
- `InstanceStoreTests.Second_insert_of_the_same_instance_fails` still gets the `PostgresException` 23505 from the state command.
- **Mutation check:** with the key check placed before the version guard, both `Stale_version_with_a_duplicate_key_is_a_conflict` cases fail (they got `DuplicateKey`). After restoring the order, they pass.

## Verification

- `dotnet build BpmnEngine.slnx -warnaserror` → 0 warnings, 0 errors.
- `dotnet test BpmnEngine.slnx` → Engine.Core.Tests 914/914, Engine.Integration.Tests 116/116.

## Files changed

`src/Engine.Persistence/Instances/PostgresInstanceStore.cs`, `src/Engine.Persistence/Instances/IInstanceStore.cs`, `tests/Engine.Integration.Tests/Persistence/EffectApplierTests.cs`

## Disputed findings

None.
