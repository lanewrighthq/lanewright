# Task 4: instance store (optimistic locking, summary table)

Commit: `e93a8bf feat(persistence): instance store with optimistic locking and summary`

All runs used plain `dotnet` commands; no `DOCKER_*` variable was set.

## Built
- `Instances/IInstanceStore.cs`: the records, enums and interface of the brief, with XML docs.
- `Instances/PostgresInstanceStore.cs`:
  - `LoadAsync`: one lock-free query per target kind; task and incident targets join `process_instance` on tenant and
    instance id. Npgsql 10.0.4 reads `jsonb` with `GetFieldValue<byte[]>` and writes it from `ReadOnlyMemory<byte>`,
    so the `state::text` fallback was not needed.
  - `FindAsync`: one `UNION ALL` statement over `process_instance` and `instance_summary`. One statement sees one
    snapshot, so an instance that is ending cannot be missed or seen twice.
  - `CommitAsync`: an explicit transaction and an `NpgsqlBatch` whose first command is the state command (the four
    cases of the brief's table, positional parameters). `RecordsAffected != 1` rolls back and returns `Conflict`.
    - The isolation level is passed explicitly as read committed: "0 rows means conflict" depends on it. Under a
      stricter database default, a waiting writer would get an error instead.
    - An ended state without an `InstanceEnded` effect is refused with `ArgumentException`, before a connection opens.
- As the brief says, other effects, `ConsumedJobId` and `IdempotencyKey` are not written yet (Task 5). Until then they
  are ignored without a word.
- Tests: `Infrastructure/{Processes, CoreRun}.cs`, `Persistence/InstanceStoreTests.cs`.

## TDD evidence
RED, `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~InstanceStoreTests"`, before any
production code (compile errors):

    CS0234: 'Instances' does not exist in the namespace 'Engine.Persistence'
    CS0246: 'InstanceCommit' / 'PostgresInstanceStore' / 'CommitOutcome' / 'StoredInstance' / 'InstanceView' not found

GREEN: the first build with the implementation failed on four CA1859 errors (return the concrete
`NpgsqlParameter<T>`); fixed by narrowing the return types, nothing suppressed. Then, with the filter
`InstanceStoreTests|ProcessesTests`: 31/31 passed.

Mutation checks (each reverted, verified with `cmp`). The first round found two weak tests:
- UPDATE ignoring the version: the concurrent test (half ending, half updating) still passed, because the first
  commit to run ended the instance. It is now a theory: 8 updates, 8 endings, 4 + 4.
- The task join forgetting the tenant: the test still passed, because only the first row is read and it happened to be
  the right one. The test now adds a deterministic trap: a row of t1 that names an instance only t2 has.

After strengthening (21 InstanceStore tests):

| Mutation | Failing tests |
|---|---|
| UPDATE ignores the version | 3 (stale update; concurrent 8+0 and 4+4) |
| ending DELETE ignores the version (first round) | 1 (stale ending) |
| task join forgets the tenant | 1 (`user_task` case) |
| incident join forgets the tenant | 1 (`incident` case) |
| row count not checked | 7 (stale, concurrent and other-tenant cases) |

My own mistake while checking stability: a first 5-run loop used `--no-build` right after the last mutation, so it
ran the stale mutated binary and showed that mutation's 7 failures. The source was already restored. After a clean
rebuild, 10 consecutive runs of the integration suite passed 83/83.

Final, before the commit:

    dotnet build BpmnEngine.slnx -warnaserror   -> 0 Warning(s), 0 Error(s)
    dotnet test BpmnEngine.slnx
      Passed! - Failed: 0, Passed: 914 - Engine.Core.Tests.dll
      Passed! - Failed: 0, Passed:  83 - Engine.Integration.Tests.dll

## Files (all new)
`src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`;
`tests/Engine.Integration.Tests/{Infrastructure/{CoreRun,Processes,ProcessesTests}.cs, Persistence/InstanceStoreTests.cs}`.

## Beyond the brief
- Tests added: concurrent commits of one version; another tenant cannot commit (update and ending); a cancelled
  instance keeps its status; load by task and by incident with rows inserted by SQL (pre-flight A16 says Task 5 tests
  this through real effects; this SQL would otherwise ship untested); boundary cycle and join arrivals survive
  jsonb's member reordering and the stored state runs on; an ended state without `InstanceEnded` is refused.
- `ProcessesTests` (not in the file list) parses every `Processes` body, including the ones only later tasks use.

## Self-review and concerns
1. Straight-through instances: as the brief's table says, `started_at = commit.Now` and `ended_at =
   InstanceEnded.At`. A runtime that reads the clock after `Execute` will store `started_at` a little later than
   `ended_at`. Task 6 can avoid it by taking `Now` from the effects or from before the run. The tests use a fake
   clock, so they cannot show it.
2. The database does not stop an instance id from being in the summary twice (the primary key includes `ended_at`,
   the partition key), or from being active and ended at once, if a caller reuses an id in a second
   `ExpectedVersion = 0` commit that ends at once. Only the active-to-active repeat fails with 23505. It relies on
   unique ids (`IIdGenerator`). If it did happen, `FindAsync` would throw rather than pick a row.
3. `CommitAsync` does not check that `commit.InstanceId` equals `State.InstanceId`, or that `StateJson` is the
   serialization of `State`; the caller is trusted, as the record's docs say.
4. Analyzer rules turned off: none.
