### Task 9: Outbox dispatcher, history yazıcısı ve partition bakımı

**Files:**
- Create: `src/Engine.Persistence/Outbox/OutboxStore.cs`, `src/Engine.Persistence/History/HistoryStore.cs`, `src/Engine.Persistence/Partitions/PartitionMaintenance.cs`, `src/Engine.Persistence/Instances/IdempotencyKeyStore.cs`
- Create: `src/Engine.Runtime/History/{OutboxDispatcher,OutboxOptions,OutboxDispatcherService}.cs`, `src/Engine.Runtime/Maintenance/{EngineMaintenance,MaintenanceOptions,MaintenanceService}.cs`
- Modify: `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `tests/…/Infrastructure/RuntimeHarness.cs`
- Test: `tests/Engine.Integration.Tests/Runtime/{HistoryTests,MaintenanceTests}.cs`, `tests/Engine.Integration.Tests/Persistence/PartitionTests.cs`

**Interfaces:**
- Consumes: `HistoryPayload.Read`, `HistoryEntry` (Task 5).
- Produces:
  ```csharp
  namespace Engine.Persistence.Outbox;
  public sealed record OutboxBacklog(long Rows, TimeSpan? OldestAge);     // Rows en çok 10_000 sayılır; boşsa OldestAge null
  public sealed record DispatchResult(int Rows, int Events, int SetAside);
  public sealed class OutboxStore(NpgsqlDataSource dataSource) {
      public const string SetAsideKind = "history_unreadable";
      public Task<DispatchResult> DispatchHistoryAsync(int batchSize, CancellationToken ct = default);
      public Task<OutboxBacklog> GetBacklogAsync(DateTimeOffset now, CancellationToken ct = default);
  }
  namespace Engine.Persistence.History;
  public sealed class HistoryStore(NpgsqlDataSource dataSource) {
      public Task<IReadOnlyList<HistoryEntry>> ReadAsync(string tenantId, Guid instanceId, CancellationToken ct = default);   // (instance_version, ordinal) sıralı
  }
  namespace Engine.Persistence.Partitions;
  public sealed record PartitionStatus(bool NextMonthExists, bool DefaultHasRows);
  public sealed class PartitionMaintenance(NpgsqlDataSource dataSource) {
      public const long AdvisoryLockKey = 724_002;
      public static readonly IReadOnlyList<string> Tables = ["history_event", "instance_summary"];
      public static string PartitionName(string table, int year, int month);        // "history_event_y2026m11"
      public Task EnsureAsync(DateTimeOffset now, int monthsAhead, CancellationToken ct = default);                           // içinde bulunulan ay + monthsAhead ay
      public Task<IReadOnlyList<string>> DropExpiredAsync(DateTimeOffset now, int retentionMonths, CancellationToken ct = default);   // düşürülen tablo adları
      public Task<PartitionStatus> GetStatusAsync(DateTimeOffset now, CancellationToken ct = default);
  }
  namespace Engine.Persistence.Instances;
  public sealed class IdempotencyKeyStore(NpgsqlDataSource dataSource) {
      public Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct = default);   // bir tur; silinen satır sayısı
  }

  namespace Engine.Runtime.History;
  public sealed class OutboxOptions { public int BatchSize { get; set; } = 500; public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250); }
  public sealed class OutboxDispatcher(OutboxStore outbox, IOptions<OutboxOptions> options, ILogger<OutboxDispatcher> logger) {
      public Task<DispatchResult> DispatchOnceAsync(CancellationToken ct = default);
  }
  public sealed class OutboxDispatcherService(…) : BackgroundService;     // tur BatchSize'tan az satır taşıdıysa PollInterval bekler
  namespace Engine.Runtime.Maintenance;
  public sealed class MaintenanceOptions {
      public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);
      public int MonthsAhead { get; set; } = 2;
      public int RetentionMonths { get; set; } = 12;
      public TimeSpan IdempotencyRetention { get; set; } = TimeSpan.FromHours(24);
      public int DeleteBatchSize { get; set; } = 10_000;
  }
  public sealed class EngineMaintenance(PartitionMaintenance partitions, IdempotencyKeyStore keys, TimeProvider time, IOptions<MaintenanceOptions> options) {
      public Task RunOnceAsync(CancellationToken ct = default);   // EnsureAsync, DropExpiredAsync, anahtar silme (0 dönene kadar)
  }
  public sealed class MaintenanceService(…) : BackgroundService;          // açılışta bir kez, sonra her Interval'da
  ```
  Harness'e eklenir: `Task<DispatchResult> DispatchAsync()` (0 satır dönene kadar; toplam), `Task<IReadOnlyList<HistoryEntry>> HistoryAsync(Guid instanceId)` (önce `DispatchAsync`).

**Kurallar:**
- `DispatchHistoryAsync` tek transaction'dır — outbox'tan silme ve history'ye yazma birlikte commit olur, bu yüzden her olay **tam bir kez** yazılır:
  1. `DELETE FROM outbox WHERE id IN (SELECT id FROM outbox WHERE kind = 'history' ORDER BY id LIMIT @n FOR UPDATE SKIP LOCKED) RETURNING id, tenant_id, payload` (okuyucu `COPY`'den önce kapatılır).
  2. Her satır `HistoryPayload.Read` ile açılır. Okunamayan satır (`JsonException` / `FormatException`) kaybolmaz: aynı transaction'da `kind = 'history_unreadable'` ile yeniden eklenir (`SetAside` sayılır, hata loglanır) ve kalanlar dağıtılır.
  3. `COPY history_event (tenant_id, instance_id, instance_version, ordinal, kind, element_id, token_id, at, data) FROM STDIN (FORMAT BINARY)`.
  
  `COPY` ya da commit hata verirse transaction geri alınır, outbox aynen kalır.
- Partition'lar UTC ay sınırlıdır: `[ayın 1'i 00:00Z, sonraki ayın 1'i 00:00Z)`. `EnsureAsync`: `pg_advisory_xact_lock(AdvisoryLockKey)` altında her tablo ve ay için `CREATE TABLE IF NOT EXISTS {ad} PARTITION OF {tablo} FOR VALUES FROM (…) TO (…)`.
- `DropExpiredAsync`: aynı kilit ve `SET LOCAL lock_timeout = '500ms'` altında, adı `{tablo}_yYYYYmMM` kalıbına uyan ve ayı `(now'ın ayı − retentionMonths)`'tan **eski** olan partition'ları `DROP TABLE` eder. Örnek: now = 2027-01-15, 12 ay → 2026-01 … 2027-01 kalır; 2025-12 ve öncesi düşer. Default partition'lar asla düşürülmez.
- `GetStatusAsync`: `NextMonthExists` = her iki tablo için gelecek ayın partition'ı var; `DefaultHasRows` = iki default partition'dan biri boş değil.
- `IdempotencyKeyStore.DeleteOlderThanAsync`: `DELETE FROM idempotency_key WHERE ctid IN (SELECT ctid FROM idempotency_key WHERE created_at < @cutoff LIMIT @n)`.
- `AddEngineRuntime`'a `OutboxStore`, `HistoryStore`, `PartitionMaintenance`, `IdempotencyKeyStore`, `OutboxDispatcher`, `EngineMaintenance` eklenir.

- [ ] **Step 1: Failing testler**

```csharp
// HistoryTests(PostgresFixture fixture)
[Fact] public async Task History_is_written_in_effect_order() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.UserTask);
    var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
    await h.CompleteTaskAsync(id, "t", new() { ["approved"] = true }, by: "ali");
    var history = await h.HistoryAsync(id);
    Assert.Equal(
        [(1L, 0, "InstanceStarted", null), (1L, 1, "ElementActivated", "s"), (1L, 2, "ElementCompleted", "s"),
         (1L, 3, "ElementActivated", "t"), (1L, 4, "UserTaskCreated", "t"),
         (2L, 0, "VariablesChanged", "t"), (2L, 1, "UserTaskCompleted", null), (2L, 2, "ElementCompleted", "t"),
         (2L, 3, "ElementActivated", "e"), (2L, 4, "ElementCompleted", "e"), (2L, 5, "InstanceEnded", null)],
        history.Select(e => (e.InstanceVersion, e.Ordinal, e.Kind, e.ElementId)));
    Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM outbox"));
}
[Fact] public async Task Who_completed_a_task_is_kept() { /* UserTaskCompleted kaydının DataJson'ı: completedBy "ali", taskId == görevin id'si */ }
[Fact] public async Task Instance_started_entry_keeps_business_key_and_variables() { /* InstanceStarted DataJson: businessKey, startEventId "s", variables.initiator "ali" */ }
[Fact] public async Task History_is_tenant_scoped() { /* HistoryStore.ReadAsync("t2", id) boş */ }
[Fact] public async Task Two_dispatchers_write_every_event_exactly_once() {
    /* 50 UserTask instance'ı: start(initiator) 5 olay + complete({approved: true}) 6 olay = 100 outbox satırı, 550 olay; BatchSize 10 ile iki DispatchOnceAsync döngüsü paralel, ikisi de 0 satır dönene kadar →
       history_event 550 satır; count(DISTINCT (instance_id, instance_version, ordinal)) == 550; outbox boş */
}
[Fact] public async Task Unreadable_outbox_row_is_set_aside_and_the_rest_is_dispatched() {
    /* SQL ile payload '{"instanceId":"not-a-guid"}' olan 'history' satırı + bir UserTask start'ı →
       DispatchOnceAsync: SetAside 1, Events 5; outbox'ta tek satır, kind 'history_unreadable'; ikinci tur Rows 0 */
}
[Fact] public async Task Failed_write_leaves_the_outbox_untouched() {
    /* SQL: ALTER TABLE history_event ADD CONSTRAINT boom CHECK (kind <> 'InstanceStarted'); bir UserTask start'ı →
       DispatchOnceAsync PostgresException fırlatır; outbox 1 satır, history_event 0 satır.
       Constraint kaldırılır → DispatchOnceAsync Events 5 */
}
[Fact] public async Task Event_in_a_month_without_partition_lands_in_default() {               // Review Focus 5
    /* Time 2031-05-10'a alınır (partition yok); StraightThrough start → DispatchOnceAsync başarılı;
       SELECT DISTINCT tableoid::regclass::text FROM history_event → "history_event_default" */
}
[Fact] public async Task Backlog_reports_rows_and_oldest_age() { /* boş: (0, null). İki start, Time.Advance(40s), bir start → GetBacklogAsync(now) == (3, 40 sn) */ }
[Fact] public async Task Dispatcher_loop_drains_the_outbox() { /* realTime: true; OutboxDispatcherService (ActivatorUtilities ile) başlat; UserTask start'ı → Eventually(outbox boş ve history_event 5 satır); StopAsync */ }

// PartitionTests : DatabaseTest
[Fact] public async Task Ensure_creates_the_current_month_and_the_months_ahead() {
    /* EnsureAsync(2026-11-29T12:00Z, 2) → history_event_y2026m11, _y2026m12, _y2027m01 ve instance_summary için aynı üçü var; ikinci çağrı istisnasız.
       history_event'e at = 2026-11-30T23:59:59Z ve 2026-12-01T00:00:00Z satırları → tableoid'leri _y2026m11 ve _y2026m12 */
}
[Fact] public async Task Drop_expired_keeps_twelve_full_months() {
    /* EnsureAsync 2025-10-15, 2025-12-15, 2026-02-15 için (monthsAhead 2 → 2025-10 … 2026-04).
       DropExpiredAsync(2027-01-15T00:00Z, 12) dönüşü (sıralı): history_event_y2025m10, _y2025m11, _y2025m12, instance_summary_y2025m10, _y2025m11, _y2025m12.
       history_event_y2026m01 ve iki default partition duruyor */
}
[Fact] public async Task Concurrent_maintenance_runs_do_not_fail() { /* 4 paralel EnsureAsync + DropExpiredAsync → istisna yok */ }
[Fact] public async Task Status_reports_missing_next_month_and_rows_in_default() {
    /* boş şema: GetStatusAsync(2026-11-29) == (false, false). EnsureAsync(…, 2) → (true, false).
       at = 2031-05-10 history satırı (default'a düşer) → (true, true) */
}

// MaintenanceTests(PostgresFixture fixture)
[Fact] public async Task RunOnce_ensures_partitions_and_deletes_old_keys() {
    /* SQL ile created_at T0-25h ve T0-23h olan iki idempotency_key; EngineMaintenance.RunOnceAsync →
       yalnızca 23 saatlik kalır; history_event_y2026m01, _y2026m02, _y2026m03 var */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~HistoryTests|FullyQualifiedName~PartitionTests|FullyQualifiedName~MaintenanceTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): outbox dispatcher, history writer and partition maintenance`

---


---

## Controller rulings (binding; they override the plan text wherever they differ)

- **P0** Plan 1's rulings R1–R52 still hold where they apply (see `docs/superpowers/plans/2026-11-29-plan1-kararlar.md`); in particular R15 (the runtime deletes the consumed job row), R19 (net9.0 until the .NET 10 SDK exists), R36/R39 (stale commands are effect-free), R47 (timer misfire policy via `Engine.Core.Timers.TimerCycle`), R48–R50 (token cap, `InvalidVariables`, history token ids) and R52 (`src/Engine.Core/CONTRACT.md` is the runtime's contract).
- **P1** Work happens on branch `feat/engine-runtime` (already checked out). Never switch branches, never push.
- **P2** Pre-flight rulings F1–F27: every ruling in the "Findings and proposed rulings" section of `.superpowers/sdd/2026-11-29-engine-runtime/preflight.md` is accepted by the controller **as written** and is binding. Read the ones that name your task before you start (search the section for "Task N").
- **P3** The integration-test fixture negotiates the Docker API version itself (sets `DOCKER_API_VERSION` to the daemon's `ApiVersion` when it is below 1.44 and the variable is unset). Plain `dotnet test` must pass.
- **P4** `.gitattributes`: `*.sql text eol=lf`.
- **P5** `SchemaMigrator` accepts databases holding newer unknown migrations (rolling deploys); documented.
- **P7** If the version-guarded state write affects 0 rows, the commit reports `Conflict` even when a later command in the same batch would fail (e.g. a duplicate idempotency key); test "stale version + duplicate key" (Task 5).
- **P8** The runtime reads `Now` before `Execute` (so `started_at <= ended_at`), and a duplicate `ExpectedVersion = 0` start never reaches Runtime callers as an Npgsql exception type (Task 6).
- **P9** The idempotency-key insert uses `ON CONFLICT DO NOTHING`; `DuplicateKey` comes from its `RecordsAffected == 0` (only after the state write affected 1 row); the transaction is rolled back on a duplicate (Task 5).
- **P10** After an ambiguous commit failure (e.g. an error during `COMMIT`) the runtime never resubmits the same `InstanceCommit`: it reloads and re-executes. The unchanged-command path calls `ConsumeJobAsync` (CONTRACT 5 / R15). The input check rejects an empty idempotency key (Task 6).
- **P11** Job executor (Task 7): `EngineException(StateTooLarge)` on `CompleteJob` is a failed handler attempt (retries, then an incident), not a K30 infrastructure retry; handler error text passes `StorableText.Sanitize` before `FailJob`; after any `ExecuteAsync` exception the executor re-runs the whole job (P10). Timer starts (Task 8): `TimerStartRunner` builds a new `StartInstance` with a new id for every attempt.
- **P12** The job executor acquires continuously, with at most `MaxConcurrency` handlers in flight (no round waits for its slowest handler); `RunOnceAsync` remains the test entry (Task 7).
- **P13** Executor job commands fence the consumed-job DELETE by the lease (`locked_by`, `locked_until`); 0 rows → rollback with `JobGone`, which the executor treats as stale (Task 7; Task 8 reuses `JobGone`).
- **P14** A one-off timer start due exactly at deploy time is scheduled (`DueAt < now` is the only "past" case) (Task 8 follow-up, done in Task 9).

## Task 9 notes from the controller
- **First, in a separate commit (`fix(runtime): schedule due-now timer starts; no now() in tests`):** Task 8 review M1 → P14 (`DefinitionStore.cs:171` `<=` → `<`; turn the `DueAt == now` case of `Past_date_timer_start_is_not_scheduled` into a "scheduled and fires once" test) and M2 (replace `now()` in `TimerStartTests.Deploy_waits_for_a_firing_and_removes_the_job_it_inserted` with a parameter).
- Pre-flight rulings naming Task 9: F4 (no exception escapes a BackgroundService), F5 (per-partition SAVEPOINT; skipped partitions reported; startup not blocked), F9 (c) (assert partitions exist exactly once), F12 (OutboxStore does not log; dispatcher logs SetAside count; Log.cs), F16 (backlog counts only kind = 'history'), F20 (monitoring scans count as maintenance), F27 (extract one poll-loop helper shared with JobExecutorService).
