### Task 11: Eşzamanlılık ve çökme testleri

**Files:**
- Create: `tests/Engine.Integration.Tests/Infrastructure/ConsistencyChecker.cs`
- Test: `tests/Engine.Integration.Tests/Concurrency/{InstanceContentionTests,JobRaceTests,CrashRecoveryTests}.cs`
- Modify: yalnızca bir test üretim kodunda hata bulursa ilgili dosya (bulgu ve düzeltme görev raporunda ayrı ayrı yazılır)

**Interfaces:**
- Consumes: Task 2–10'un tamamı, `RuntimeHarness`, `InterceptingInstanceStore`.
- Produces (test):
  ```csharp
  public static class ConsistencyChecker { public static Task AssertAsync(RuntimeHarness harness); }
  ```
  Denetlediği değişmezler (ihlalde hangi instance ve hangi satır olduğunu söyleyen mesajla `Assert.Fail`):
  1. Her `process_instance` satırı için durum `Deserialize` edilir: `Wait == UserTask` token'larının `WaitRefId` kümesi == o instance'ın `user_task` id'leri; (`Wait ∈ {Job, Timer}` `WaitRefId`'leri ∪ tüm `Boundaries[].JobId`) == o instance'ın `job` id'leri; `Incidents[].Id` kümesi == `incident` id'leri.
  2. `instance_id`'si `process_instance`'ta olmayan `user_task` / `job` / `incident` satırı yoktur (`TimerStart` job'ları hariç).
  3. Hiçbir instance hem `process_instance`'ta hem `instance_summary`'de değildir.
  4. Outbox boşaltıldıktan sonra her instance'ın history'sinde `instance_version` değerleri 1'den başlayıp boşluksuz artar ve her sürümde `ordinal` 0'dan boşluksuzdur; `(instance_id, instance_version, ordinal)` tekrar etmez.

**Kurallar:**
- Bu testler gerçek eşzamanlılık kullanır: `realTime: true`, gerçek `ConflictBackoffBase` (5 ms). Paralellik `Task.WhenAll` ile; sonuç zamanlamaya değil değişmezlere dayanır. Her test `ConsistencyChecker.AssertAsync` ile biter.
- "Çökme", sürecin o noktada öldüğü varsayımıdır: `InterceptingInstanceStore.BeforeCommit`'in istisna fırlatması (handler çalıştı, commit olmadı) ya da job'ın `AcquireAsync` ile alınıp bırakılması (worker öldü).

- [ ] **Step 1: Testler** (üretim kodu hazır olduğu için çoğu ilk koşuda geçmelidir; geçmeyen her biri gerçek bir hatadır)

```csharp
// InstanceContentionTests
[Fact] public async Task Ten_parallel_completions_on_one_instance_all_apply() {
    /* Processes.Parallel(10): start → 10 görev. 10 CompleteTaskAsync aynı anda → hepsi Applied (TooManyConflicts yok);
       version == 11; tasks == [after] (tam 1 satır) */
}
[Fact] public async Task Completion_racing_with_its_boundary_timer_has_exactly_one_winner() {
    /* BoundaryTask × 50 instance; her biri için CompleteTaskAsync(t) ile Commands.ExecuteAsync(FireTimer(boundary job) { ConsumedJobId }) paralel.
       Her instance'ta ya (Completed, görev yok) ya da (tasks == [escalate]); ikisi birden ya da hiçbiri olamaz. job tablosunda bu instance'lara ait satır yok.
       Kaybeden tamamlama yalnızca ExecutionException(TaskNotFound) ile sonuçlanabilir */
}
[Fact] public async Task Duplicate_timer_fire_moves_the_token_once() { /* Timer × 50: aynı FireTimer iki kez paralel → sonuçlar {Applied, Unchanged}; hepsi Completed; history'de wait için tek ElementCompleted */ }
[Fact] public async Task Cancel_racing_with_completion_leaves_no_rows() {
    /* TwoTasks × 50: CancelAsync ile CompleteTaskAsync(t1) paralel → CancelAsync hep Applied; tamamlama ya Applied ya da ExecutionException(TaskNotFound);
       50 instance'ın hepsi Cancelled; user_task, job, incident boş */
}
[Fact] public async Task Instances_do_not_interfere() { /* 200 UserTask instance'ı, 16 paralel işçiyle start + complete → 200 özet satırı Completed; process_instance boş; conflict sayısı 0 (CommitCalls == 400) */ }

// JobRaceTests
[Fact] public async Task Four_executors_run_every_job_exactly_once() {
    /* 200 ServiceThenTask instance'ı; 4 JobExecutor (NewExecutor("w1".."w4")) RunOnceAsync döngüsünü job kalmayana dek paralel çalıştırır →
       Handler.Calls 200 ve JobId'ler farklı; 200 "after" görevi; job tablosu boş */
}
[Fact] public async Task Timer_storm_fires_every_timer_once() { /* 300 Timer instance'ı; FakeTimeProvider yerine SQL ile due_at geçmişe çekilir; 4 executor paralel → 300 Completed */ }
[Fact] public async Task Two_dispatchers_and_two_executors_keep_history_consistent() {
    /* 100 ServiceThenTask instance'ı uçtan uca (job + after görevi tamamlanır) iken 2 OutboxDispatcher döngüsü paralel →
       sonunda outbox boş; ConsistencyChecker değişmez 4 */
}

// CrashRecoveryTests
[Fact] public async Task Worker_that_dies_holding_a_lease_is_replaced_after_the_lease() {
    /* FakeTimeProvider. JobStore.AcquireAsync("dead", …) ile job alınır ve bırakılır. RunOnce (canlı worker) → 0.
       AdvanceAsync(60s) → handler bir kez çalışır, tasks == [after] */
}
[Fact] public async Task Crash_between_handler_and_commit_reruns_the_handler_with_the_same_job_id() {
    /* BeforeCommit ilk çağrıda fırlatır (commit olmadan öldü). İlk RunOnce: handler 1 kez, durum değişmedi (version 1).
       AdvanceAsync(10s): handler 2. kez aynı JobId ile (idempotency anahtarı), version 2, tasks == [after] */
}
[Fact] public async Task Crash_before_commit_loses_nothing_and_writes_nothing() {
    /* CompleteTaskAsync sırasında BeforeCommit fırlatır → istisna çağırana ulaşır; version 1; görev açık; outbox'ta yeni satır yok.
       Tekrar denenir → Applied */
}
[Fact] public async Task Dispatcher_crash_mid_batch_neither_loses_nor_duplicates_history() {
    /* 20 start; DispatchOnceAsync'e önceden iptal edilmiş bir CancellationToken verilir → OperationCanceledException; outbox 20 satır, history 0.
       Normal DispatchAsync → 100 olay, tekrar yok */
}
[Fact] public async Task Timer_start_job_of_a_dead_worker_fires_once_later() { /* R/PT1H; job "dead" worker'a kilitli; AdvanceAsync(1h) → 0 instance; AdvanceAsync(60s) → 1 instance, sıradaki job T0+2h */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Engine.Integration.Tests.Concurrency."` — üç kez arka arkaya çalıştır. Kırmızı çıkan her test için: kök neden bulunur, üretim kodu düzeltilir, düzeltmeyi sabitleyen dar bir test ilgili görevin test dosyasına eklenir.
- [ ] **Step 3:** Üç ardışık koşu da PASS; `dotnet test` tümü PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 4:** Commit: `test(runtime): concurrency and crash-recovery suite with consistency checker`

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
- **P15** History/maintenance robustness: `PollingLoop` backs off after consecutive failures (cap 60 s); a failing dispatch batch is retried row by row and only the failing rows are set aside (`history_failed`); a `DROP` lock timeout does not skip the key cleanup; `EnsureAsync` uses a 500 ms `lock_timeout` per `CREATE` (Task 10 first commit).
- **P16** (amends F10) The Task 11 mid-batch dispatcher crash uses a trigger that raises a non-data error (`RAISE EXCEPTION`, SQLSTATE P0001) on the last row: expect the whole batch to fail (outbox 20, history 0), then after dropping the trigger 100 events, unique.

## Task 11 notes from the controller
- Pre-flight rulings naming Task 11: F6 (`realTime: true` only for InstanceContentionTests and JobRaceTests; CrashRecoveryTests use the fake clock), F10 **as amended by P16** (trigger raising P0001 on the last row, not a CHECK), F19 (the crash-on-last-attempt variant), F26 (a Core defect found here: report it with the failing test and stop — no Core edits).
- Every test ends with `ConsistencyChecker.AssertAsync`.
- Rulings that this suite should exercise end to end: P10 (no resubmission after an ambiguous commit), P12/P13 (continuous acquisition, lease-fenced consumed-job delete, JobGone), P15 (poison rows set aside, backoff).
- **First, in a separate commit (`fix(runtime): Task 10 review follow-ups`):** Task 10 review M1 (job-acquisition failures back off through the shared `PollingLoop` backoff, like P15), M3 (validate `MaintenanceOptions` in every role, including `MonthsAhead`), M4 (hosting tests take the month from the injected `TimeProvider`, not the wall clock). M2 (up to 500 savepoints in the row-by-row fallback) is accepted as is.
