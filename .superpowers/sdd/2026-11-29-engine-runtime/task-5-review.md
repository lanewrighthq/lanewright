# Task 5 review: effect applier

Base `e93a8bf`, head `d85d184` (two commits: `f74dc5b` and the P9 fix `d85d184`), diff `review-t5-r0.diff` (8 files,
+1042/−62). I read it in one pass.

Outside the diff I read:
- `0001_initial.sql`: the `user_task`, `job`, `incident`, `outbox` and `idempotency_key` columns, for risk 1.
- `src/Engine.Core/Execution/Effects.cs`: the full list of effect types and the nullability of `CompletedBy`, for
  risks 1 and 2.
- The `JobScheduled` call sites in `src/Engine.Core/Execution/Behaviors/*.cs`: whether a re-scheduled timer reuses
  the consumed job's id, for risk 1.
- Plan K18, K20, K26 and K36, for risks 2, 3 and 5.

I re-ran no tests. The controller verified 116/116 with 0 warnings, and nothing in the code raised a doubt that the
run does not answer.

## Spec Compliance

- ✅ **Spec compliant**, with P7, P8 and P9 applied over the brief's text.
  - **Batch order (1)–(5)** matches `PostgresInstanceStore.cs:112-137`: state command, effects in list order plus
    the outbox row (`EffectBatchWriter.Append`, `EffectBatchWriter.cs:21-43`), consumed-job DELETE, then the key
    INSERT.
  - **Effect → command table.** It matches the brief row for row (`EffectBatchWriter.cs:49-102`):
    - `kind = Kind.ToString()` (`:74`).
    - Incident `created_at = commit.Now` (`:93`).
    - `HistoryRecorded` and `InstanceEnded` produce no command (`:100`).
    - Any other type throws `NotSupportedException` (`:101-102`).
  - **History payload.** It has the brief's shape, events in effect order, null members left out, and the four
    runtime records with exactly the brief's `data` members (`HistoryPayload.cs:117-192`). The
    documented-shape test pins the exact bytes (`HistoryPayloadTests.cs:63-77`).
  - **Produced API.** All of it is present:
    - `HistoryEntry`, `HistoryPayload.OutboxKind`, `Write` (null when there is no event) and `Read` (`JsonException`
      for any bad content).
    - `EffectBatchWriter.Append(batch, commit, newVersion)` as an `internal static` member.
    - `IInstanceStore.ConsumeJobAsync` and `FindAppliedKeyAsync` (`IInstanceStore.cs:129, 132`).
  - **P9.** The key INSERT is `ON CONFLICT (tenant_id, key) DO NOTHING` (`PostgresInstanceStore.cs:126-134`). The
    outcome is `Conflict` when the state command's `RecordsAffected != 1`. Otherwise it is `DuplicateKey` when the
    key's `RecordsAffected == 0`, and `Committed` in every other case (`:148-150`). Every result other than
    `Committed` rolls back (`:151-155`). No catch clause remains.
  - **Tests.** All 15 tests the brief lists are present and match their specs (`EffectApplierTests.cs:45, 71, 99,
    122, 140, 169, 212, 227, 246, 267, 348, 374, 391`; `HistoryPayloadTests.cs:14, 80`). The P7 test "stale version
    + duplicate key" is a theory over the update path and the ending path (`EffectApplierTests.cs:329-345`).
- **Extra:**
  - `src/Engine.Persistence/Pg.cs` is modified, though the brief does not list it. The positional parameter helpers
    moved into `Pg` (`Pg.cs:35-68`). This is justified by F27 (Task 8 must reuse the same builder) and by the
    Task 7 job store, but it is a file outside the list (M3).
  - The comment-only change in `InstanceStoreTests.cs` is fine.
- ⚠️ **Cannot verify from this diff (forward checks for the controller):**
  - **Task 6.** A commit must never be resubmitted unchanged after an ambiguous failure, such as an error during
    `COMMIT`. It has to be rebuilt by loading again and running again. Resubmitting the same `InstanceCommit` whose
    first attempt did commit makes the state command stale. Its effect INSERTs then hit the rows already written
    (23505), and the caller gets a `PostgresException` instead of `Conflict` (see M1).
  - **Task 6.** The unchanged-command path must call `ConsumeJobAsync` (CONTRACT 5 / R15). This task provides the
    method and its tenant test, but the call itself belongs to Task 6.
  - **Task 9.** `DispatchHistoryAsync` must use `HistoryEntry.Ordinal` and `InstanceVersion` as written, and catch
    `JsonException` for set-aside. `Read` never throws `FormatException`, which the brief allows.

## Strengths

- **The outcome is decided from row counts only, after a batch that ran cleanly.** The version guard comes before
  the key check (`PostgresInstanceStore.cs:148-150`). Nothing relies on Npgsql's error-path state any more. Both
  orderings were mutation-checked, per the report.
- **The batch is built whole before a connection is opened** (`:111-137`). An unknown effect, or an ended state
  without `InstanceEnded`, fails with no I/O. The connection is also held for less time.
- **Key concurrency is pinned.** Eight parallel starts share one key (`EffectApplierTests.cs:313-326`): exactly
  one is `Committed`, the rest are `DuplicateKey`, and the counts are 1/1/1. This exercises the
  `ON CONFLICT DO NOTHING` wait-for-the-other-transaction behaviour that the code comment describes (`:120-122`).
- **`HistoryPayload.Read` is strict about structure but tolerant of members it does not know** (`HistoryPayload.cs:77-112`):
  - it rejects trailing content;
  - it requires the members it reads, with the right kinds;
  - it wraps invalid UTF-16 from `GetString` in `JsonException`;
  - it ignores unknown members, so a node can read a newer node's payload.

  The 11-case theory includes A27's `not-a-guid` (`HistoryPayloadTests.cs:83-100`).
- **`at` is always written in the round-trip "O" form at offset zero** (`HistoryPayload.cs:188-191`), whatever
  offset the effect carries. The round-trip test feeds a `+03:00` `ElementActivated` and checks that it reads back
  as the same UTC instant (`HistoryPayloadTests.cs:18, 48`).
- **The Review Focus 2 test checks its precondition first.** It confirms that the effect really carries offset +3
  before it asserts 06:00Z in the database (`EffectApplierTests.cs:130, 134-136`), so the test cannot pass
  vacuously.
- **The tests check exact rows, not counts.** `JobRow` and `IncidentRow` are whole-record equalities that include
  the defaulted and NULL columns (`EffectApplierTests.cs:90-95, 155`).

## Task-specific risks (one focused check each)

1. **CONTRACT.md duties.** Checked `EffectBatchWriter.cs:21-102` and `PostgresInstanceStore.cs:111-157` against
   `Effects.cs` and CONTRACT 2/3/5.
   - **Order, transaction and batch.** Effects are added in `commit.Effects` order (`EffectBatchWriter.cs:26-32`).
     They go into the same `NpgsqlBatch` as the state command, and that batch runs inside the explicit read
     committed transaction (`PostgresInstanceStore.cs:142-145`).
   - **Effect kinds.** `Effects.cs` declares 9 effect types, and every one is mapped:
     - `UserTaskCreated` → INSERT; `UserTaskCompleted` and `UserTaskCancelled` → DELETE.
     - `JobScheduled` → INSERT; `JobCancelled` → DELETE.
     - `IncidentRaised` → INSERT; `IncidentResolved` → DELETE.
     - `HistoryRecorded` and `InstanceEnded` → no command.
   - **Columns.** Every column matches `0001_initial.sql`:
     - `text[]` for `candidate_groups` (`Pg.cs:50-51`);
     - `job.definition_id` left NULL, which satisfies `job_owner`;
     - `attempts` takes its default.
   - **Consumed job.** It is deleted inside the commit (`PostgresInstanceStore.cs:115-118`) and is kept on
     `Conflict`, which the test checks (`EffectApplierTests.cs:227-243`).
   - **R15 when `Changed == false`.** `ConsumeJobAsync` (`PostgresInstanceStore.cs:82-90`) provides it; Task 6
     calls it (⚠️ above).
   - **Id reuse.** Timer re-scheduling always takes a fresh `ctx.NewId()` (`BoundaryTimerSupport.cs:130`,
     `IntermediateTimerBehavior.cs:19`, `ServiceTaskBehavior.cs:20`). So a `JobScheduled` cannot collide with the
     consumed job, which is deleted later, at step (4).
   - **Double delete.** When the core also emits `JobCancelled` for the consumed job, the job is deleted twice. The
     second DELETE affects 0 rows and is harmless.
   - **Pass.**
2. **History outbox.** Checked `EffectBatchWriter.cs:34-42` and `HistoryPayload.cs:48-192`.
   - **One row per command (K36).** There is at most one outbox row per commit, with `kind = 'history'` and
     `created_at = commit.Now`. A commit without history writes no row (`EffectApplierTests.cs:195-209`).
   - **Contents.** Every `HistoryRecorded` is written, with its kind, element, `TokenId`, `at` and data, in effect
     order. The four K26 records are interleaved at their positions in that order.
   - **Version.** The payload's `version` is `ExpectedVersion + 1`. The second commit is checked to carry 2
     (`EffectApplierTests.cs:187-191`).
   - **Read-back (Task 9).** `HistoryPayload.Read` assigns `Ordinal` 0…n−1. It is tested against the real database
     row in the brief's five-kind start sequence (`:180-185`), and in a nine-effect round trip
     (`HistoryPayloadTests.cs:14-60`).
   - **Null fields.** `CompletedBy` is non-nullable (`Effects.cs:17`), so the "null fields are not written" rule
     holds for every runtime record.
   - **Pass.**
3. **Time values.** Checked every `DateTimeOffset` parameter and every SQL text in the diff.
   - **UTC parameters.** Every value goes through `Pg.Timestamp`, and so through `Pg.Utc` (`Pg.cs:67-68`): user-task
     `created_at`, job `due_at`, incident and outbox `created_at`, and key `created_at`. The history `at` goes
     through `Pg.Utc` before it is formatted.
   - **Review Focus 2.** The test (`EffectApplierTests.cs:122-137`) pins `+03:00` → `06:00Z`.
   - **No server clock (K20).** No SQL text contains `now()` or `CURRENT_TIMESTAMP`. Every time value comes from
     the commit (`commit.Now`) or from an effect.
   - **Pass.**
4. **P7 and P9 together.** Checked `PostgresInstanceStore.cs:120-157`, and the tests at
   `EffectApplierTests.cs:267-345`.
   - **A duplicate key never errors.** The key INSERT uses `ON CONFLICT DO NOTHING`, so a duplicate does not raise
     an error and the batch completes.
   - **Order of the checks.** The outcome is computed from `stateCommand.RecordsAffected` first, then from
     `keyCommand.RecordsAffected`.
   - **Stale + duplicate gives `Conflict`.** Both the UPDATE and the ending CTE are tested; the version and the
     outbox are unchanged.
   - **Current + duplicate gives `DuplicateKey` and writes nothing.** This holds for a start (no instance, task or
     outbox row for B) and for an update (version 1 kept, the task kept, no summary).
   - **No dependence on error-path behaviour.** No catch clause remains, and the outcome is read only after a
     batch that succeeded.
   - **Residual case.** A stale batch can still error in a later command for some other reason. Only a resubmitted
     commit can cause that, because a fresh `Execute` makes new ids (M1).
   - **Pass.**
5. **Round trips and size.** Checked `PostgresInstanceStore.cs:138-157`.
   - **Round trips.** Npgsql's `BeginTransactionAsync` is lazy: it sends `BEGIN` together with the next statement.
     A commit is therefore one batch round trip plus one `COMMIT` round trip (or `ROLLBACK`), within K18's budget of
     3.
   - **No per-effect queries.** No effect causes a query of its own, and every statement goes into the single
     batch.
   - **Row budget.** It matches the Global Constraints: 1 state row, plus the effect rows, plus at most 1 outbox
     row, plus the consumed-job DELETE, plus at most 1 key row.
   - **`ConsumeJobAsync`** is a separate single-statement call by design. It is used only on the unchanged path,
     where there is no commit.
   - **Pass.**

## Issues

### Critical (Must Fix)

None.

### Important (Should Fix)

None.

### Minor (Nice to Have)

- **M1 — `PostgresInstanceStore.cs:145-150` and `IInstanceStore.cs:114-118`: P7 holds only while the stale batch
  runs cleanly.**
  - **What happens.** When the state command affects 0 rows, the later commands still run. If one of them errors,
    the `PostgresException` propagates and the caller gets no `Conflict`.
  - **When.** A fresh `Execute` creates new task, job and incident ids, so its commit cannot error this way. The
    one realistic path is resubmitting the same `InstanceCommit` after an ambiguous failure whose first attempt
    actually committed: its INSERTs then fail with 23505.
  - **Fix.** Add one sentence to the `CommitAsync` docs: "A commit is built from a fresh run; never resubmit one,
    load and run again instead." Task 6 then has the rule in writing (⚠️ above).
- **M2 — `HistoryPayload.cs:114-115` against `:117-176`: the list of history-producing effect types is written
  twice.**
  - **What can go wrong.** `IsEvent` and `WriteEvent`'s `switch` must stay in step. A new case added to
    `WriteEvent` but not to `IsEvent` silently returns a `null` payload for a command whose only event is the new
    one.
  - **Fix.** Write the events into the buffer, count how many were written, and return `null` when the count is
    zero. Alternatively, derive `IsEvent` from the same switch.
- **M3 — `src/Engine.Persistence/Pg.cs:35-68`: a file outside the brief's file list.**
  - It is justified: the builder must be shared (F27, Tasks 7 and 8), and the helpers are small and documented.
  - It is flagged only because the file list was exact. The controller should note it for Task 8's brief, whose
    builder reuse depends on it.
- **M4 — `PostgresInstanceStore.cs:94-95` and `:126-134`: an empty idempotency key is accepted.**
  - The tenant is checked with `ThrowIfNullOrEmpty`. The key is only null-checked in `FindAppliedKeyAsync`, and not
    checked at all in `CommitAsync`.
  - So `""` would be stored as a real key that every later keyless-but-empty caller collides with.
  - **Fix.** Use `ArgumentException.ThrowIfNullOrEmpty` in both places, or make sure Task 6 rejects it at the API.
- **M5 — `EffectApplierTests.cs:99-120`: the brief's list-order test cannot catch every misordering.**
  - The list `[Schedule j, Cancel j, Schedule k]` catches a reversed writer and a deletes-first writer. A writer
    that puts all INSERTs before all DELETEs still leaves only `k` and passes.
  - **Fix.** Add a second case, `[JobCancelled(x), JobScheduled(x)]` where `x` already exists. In order, that keeps
    `x`; inserts-first raises 23505.

## Assessment

**Task quality:** Approved

**Reasoning:** The batch matches the brief's order and the CONTRACT duties, and every effect kind maps to the
right row. History is one outbox row per command and reads back for Task 9. P7 and P9 are implemented from row
counts alone, with no error-path inference, and are pinned by stale, duplicate and concurrent tests. What remains
is documentation and test-strength polish.

Counts: Critical 0 / Important 0 / Minor 5.
