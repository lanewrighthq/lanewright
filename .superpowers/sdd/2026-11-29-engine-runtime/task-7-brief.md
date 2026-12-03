### Task 7: Job executor

**Files:**
- Create: `src/Engine.Persistence/Jobs/{JobStore,AcquiredJob}.cs`
- Create: `src/Engine.Runtime/Jobs/{IServiceTaskHandler,JobExecutor,JobExecutorOptions,JobExecutorService}.cs`, `src/Engine.Runtime/Log.cs`
- Create: `tests/Engine.Integration.Tests/Infrastructure/RecordingHandler.cs`
- Modify: `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `tests/Engine.Integration.Tests/Infrastructure/RuntimeHarness.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/JobStoreTests.cs`, `tests/Engine.Integration.Tests/Runtime/JobExecutorTests.cs`

**Interfaces:**
- Consumes: Task 5–6; `CompleteJob(Guid JobId, JsonObject? Variables)`, `FailJob(Guid JobId, string ErrorMessage)`, `FireTimer(Guid JobId)`; `Token.Wait`, `Token.WaitRefId`, `WaitKind.Job`.
- Produces:
  ```csharp
  namespace Engine.Persistence.Jobs;
  public enum StoredJobKind { Service, Timer, TimerStart }
  public sealed record AcquiredJob(string TenantId, Guid Id, StoredJobKind Kind, Guid? InstanceId, Guid? DefinitionId, string ElementId,
                                   string? HandlerType, DateTimeOffset DueAt, int Retries, int Attempts, DateTimeOffset LockedUntil, string? Payload);
  public sealed class JobStore(NpgsqlDataSource dataSource) {
      public Task<IReadOnlyList<AcquiredJob>> AcquireAsync(string workerId, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken ct = default);   // DueAt sıralı
      public Task<bool> RescheduleAsync(AcquiredJob job, string workerId, DateTimeOffset dueAt, bool consumeRetry, CancellationToken ct = default);          // false: lease artık bizde değil
  }

  namespace Engine.Runtime.Jobs;
  public sealed record ServiceTaskContext(string TenantId, Guid JobId, Guid InstanceId, string ElementId, string HandlerType, JsonObject Variables, int Attempt);
  public interface IServiceTaskHandler {
      Task<JsonObject?> HandleAsync(ServiceTaskContext context, CancellationToken ct);   // dönen değişkenler instance'a sığ birleştirilir; JobId idempotency anahtarıdır
  }
  public sealed class JobExecutorOptions {
      public string? WorkerId { get; set; }                                   // null: "{makine adı}-{guid}"
      public int BatchSize { get; set; } = 32;
      public int MaxConcurrency { get; set; } = 16;
      public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
      public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);
      public TimeSpan HandlerTimeout { get; set; } = TimeSpan.FromSeconds(30);  // LeaseDuration'dan kısa olmalı; değilse kurucuda ArgumentException
      public TimeSpan RetryBackoffBase { get; set; } = TimeSpan.FromSeconds(10);
      public TimeSpan RetryBackoffMax { get; set; } = TimeSpan.FromMinutes(10);
  }
  public sealed class JobExecutor(JobStore jobs, CommandProcessor commands, IInstanceStore instances, IServiceScopeFactory scopes,
                                  TimeProvider time, IOptions<JobExecutorOptions> options, ILogger<JobExecutor> logger) {
      public string WorkerId { get; }
      public Task<int> RunOnceAsync(CancellationToken ct = default);   // bir tur: en çok BatchSize job alır, işler; alınan job sayısını döner
  }
  public sealed class JobExecutorService(JobExecutor executor, TimeProvider time, IOptions<JobExecutorOptions> options, ILogger<JobExecutorService> logger) : BackgroundService;
  // EngineServiceCollectionExtensions'a eklenir:
  public static IServiceCollection AddServiceTaskHandler<THandler>(this IServiceCollection services, string type) where THandler : class, IServiceTaskHandler;   // keyed scoped
  ```
- Produces (test): `RecordingHandler : IServiceTaskHandler` — `IReadOnlyList<ServiceTaskContext> Calls` (thread-safe; çağrı `Behavior`'dan **önce** eklenir), `Func<ServiceTaskContext, CancellationToken, Task<JsonObject?>> Behavior` (varsayılan `null` döner). Harness'e eklenir: `JobExecutor Jobs`, `RecordingHandler Handler` (`"send-email"` anahtarıyla kayıtlı), `Task<int> RunJobsAsync()` (`RunOnceAsync` 0 dönene kadar; toplam), `Task AdvanceAsync(TimeSpan by)` (`Time.Advance(by)` + `RunJobsAsync`), `JobExecutor NewExecutor(string workerId)` (aynı servislerle ikinci worker).

**Kurallar:**
- `AcquireAsync` (tek ifade, tenant'lar arası):
  ```sql
  WITH due AS (
      SELECT tenant_id, id FROM job
      WHERE due_at <= @now AND (locked_until IS NULL OR locked_until <= @now)
      ORDER BY due_at LIMIT @limit
      FOR UPDATE SKIP LOCKED)
  UPDATE job j SET locked_by = @worker, locked_until = @now + @lease
  FROM due WHERE j.tenant_id = due.tenant_id AND j.id = due.id
  RETURNING j.tenant_id AS TenantId, j.id AS Id, …   -- AcquiredJob'ın tüm alanları
  ```
- `RescheduleAsync` lease ile çitlenir: `UPDATE job SET due_at = @due, attempts = attempts + 1, retries = retries - @dec, locked_by = NULL, locked_until = NULL WHERE tenant_id = @t AND id = @id AND locked_by = @worker AND locked_until = @lockedUntil` (`@lockedUntil` = `AcquiredJob.LockedUntil`, DB'den dönen değer).
- `RunOnceAsync`: `AcquireAsync(WorkerId, now, LeaseDuration, BatchSize)`, sonra `Parallel.ForEachAsync` ile en çok `MaxConcurrency` eşzamanlı işleme. Tek job'ın hatası turu düşürmez.
- **`Timer`:** `commands.ExecuteAsync(new(tenant, InstanceTarget.Instance(instanceId), new FireTimer(id)) { ConsumedJobId = id })`.
- **`Service`:**
  1. `instances.LoadAsync` + `Deserialize`. Satır yoksa ya da hiçbir token `Wait == Job && WaitRefId == job.Id` değilse: `ConsumeJobAsync`, handler çalışmaz.
  2. Handler'ı yeni bir DI scope'undan `GetKeyedService<IServiceTaskHandler>(job.HandlerType)` ile al; yoksa başarısız deneme: `"No handler is registered for '{type}'."`
  3. Handler'ı transaction dışında, `HandlerTimeout` ile (`new CancellationTokenSource(timeout, time)`, `ct` ile bağlı) çalıştır: `Variables` = durumdaki değişkenlerin derin kopyası, `Attempt` = `job.Attempts + 1`.
  4. Sonucu `JsonNode.Parse(result.ToJsonString())` ile yeniden kur (CONTRACT 9), `CompleteJob(id, vars)` komutunu `ConsumedJobId = id` ile gönder.
  5. **Başarısız deneme** sayılanlar: handler istisnası, zaman aşımı, eksik handler, sonucun JSON'a çevrilememesi, komuttan dönen `ExecutionException(InvalidVariables)` (CONTRACT 7) ve `EngineException(StateTooLarge)`. Mesaj `StorableText.Sanitize` edilir. `job.Retries > 1` → `RescheduleAsync(job, WorkerId, now + Backoff(job.Attempts + 1), consumeRetry: true)`; `job.Retries <= 1` (son deneme) → `FailJob(id, mesaj)` komutu `ConsumedJobId = id` ile (CONTRACT 6).
- **Motor/altyapı hatası** (yukarıdakiler dışındaki her istisna: veritabanı, `TooManyConflicts`, beklenmeyen hata): hata loglanır, `RescheduleAsync(…, consumeRetry: false)` denenir (o da hata verirse yutulur; lease dolunca job yeniden alınır). Deneme hakkı tüketilmez, incident açılmaz — "körü körüne tekrar yok" kuralı backoff ile sağlanır.
- `Backoff(n) = min(RetryBackoffBase × 2^(n−1), RetryBackoffMax)`: 10 sn, 20 sn, 40 sn, …
- Host kapanırken (`ct` iptal) gelen `OperationCanceledException` başarısız deneme değildir; job'a dokunulmaz.
- `JobExecutorService`: `RunOnceAsync` `BatchSize`'tan az döndüyse `PollInterval` bekler; tur istisnası loglanır ve döngü sürer.
- `StoredJobKind.TimerStart` bu görevde `NotSupportedException` fırlatır (Task 8'de dolar).

- [ ] **Step 1: Failing testler**

```csharp
// JobStoreTests : DatabaseTest — job satırları SQL ile eklenir; now = T0 = 2026-01-01T00:00:00Z, lease = 60 sn
[Fact] public async Task Acquire_takes_due_unlocked_jobs_oldest_first_and_leases_them() {
    /* due_at: T0-2s (a), T0-1s (b), T0+1h (c) → AcquireAsync("w1", T0, 60s, 10) == [a, b]; satırlarda locked_by "w1", locked_until T0+60s; c kilitsiz */
}
[Fact] public async Task Leased_job_is_not_acquired_again_until_the_lease_expires() { /* ikinci Acquire(T0+59s) boş; Acquire(T0+60s) job'ı yeniden verir */ }
[Fact] public async Task Concurrent_acquires_never_return_the_same_job() { /* 100 vadesi gelmiş job; 8 paralel Acquire(limit 20) → birleşimde 100 farklı id, toplam 100 */ }
[Fact] public async Task Reschedule_is_fenced_by_the_lease() {
    /* w1 alır; T0+61s'de w2 alır. w1.Reschedule → false, satır değişmez (locked_by "w2").
       w2.Reschedule(due T0+5m, consumeRetry: true) → true: retries 2, attempts 1, due_at T0+5m, locked_by NULL */
}
[Fact] public async Task Reschedule_without_consuming_keeps_the_retries() { /* consumeRetry: false → retries 3, attempts 1 */ }
[Fact] public async Task Acquire_is_cross_tenant() { /* t1 ve t2'de birer job → ikisi de döner, TenantId doğru */ }

// JobExecutorTests(PostgresFixture fixture)
[Fact] public async Task Service_job_runs_the_handler_and_completes_the_task() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.ServiceThenTask());
    h.Handler.Behavior = (_, _) => Task.FromResult<JsonObject?>(new() { ["sent"] = true });
    var id = await h.StartAsync(vars: new() { ["to"] = "ali" });
    var job = Assert.Single(await h.JobsAsync(id));
    Assert.Equal(1, await h.Jobs.RunOnceAsync(Ct));
    var call = Assert.Single(h.Handler.Calls);
    Assert.Equal((job.Id, id, "svc", "send-email", 1), (call.JobId, call.InstanceId, call.ElementId, call.HandlerType, call.Attempt));
    Assert.Equal("ali", call.Variables["to"]!.GetValue<string>());
    Assert.Empty(await h.JobsAsync(id));
    Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
    Assert.True((await h.StateAsync(id))!.Variables["sent"]!.GetValue<bool>());
}
[Fact] public async Task Handler_failure_consumes_a_retry_and_backs_off() {
    /* handler fırlatır → job: retries 2, attempts 1, due_at T0+10s, locked_by NULL; incident yok. Hemen RunOnce → 0.
       AdvanceAsync(10s) → ikinci çağrı (Attempt 2) → retries 1, due_at T0+10s+20s */
}
[Fact] public async Task Last_failure_raises_a_JobFailed_incident() {
    /* ServiceThenTask(retries: 2), handler hep "smtp down" fırlatır: RunOnce, AdvanceAsync(10s) →
       Handler.Calls.Count == 2; job 0 satır; incident: Code "JobFailed", ElementId "svc", JobId == job id, Message "smtp down" içerir */
}
[Fact] public async Task Missing_handler_is_a_failed_attempt() { /* ServiceThenTask(retries: 1, type: "nope") → incident mesajı "No handler is registered for 'nope'." */ }
[Fact] public async Task Handler_timeout_is_a_failed_attempt() {
    /* handler ct iptal edilene dek bekler; var run = h.Jobs.RunOnceAsync(Ct); handler başlayınca Time.Advance(30s); await run → job retries 2, attempts 1 */
}
[Fact] public async Task Handler_result_that_is_not_json_counts_as_failed_attempt() { /* new JsonObject { ["x"] = JsonValue.Create(double.NaN) } → retries 2; instance version 1 */ }
[Fact] public async Task Handler_result_with_nul_character_counts_as_failed_attempt() {        // Review Focus 4
    /* handler new JsonObject { ["x"] = "a\0b" } döner → retries 2, attempts 1; version 1; istisna yok.
       ServiceThenTask(retries: 1) ile aynısı → JobFailed incident'i, job 0 satır */
}
[Fact] public async Task Failure_message_with_nul_is_sanitized() { /* retries: 1, handler new InvalidOperationException("a\0b") fırlatır → incident Message "a�b" içerir */ }
[Fact] public async Task Oversized_handler_result_counts_as_failed_attempt() { /* MaxStateBytes = 4096; handler 5000 karakter döner → retries 2 */ }
[Fact] public async Task Timer_job_fires_when_due() { /* Timer: AdvanceAsync(4m) → instance Active, job duruyor; AdvanceAsync(1m) → Completed, job 0 satır */ }
[Fact] public async Task Job_nobody_waits_for_is_deleted_without_running_the_handler() { /* aktif instance için başıboş 'Service' satırı → RunOnce 1 döner; Handler.Calls boş; satır silinmiş */ }
[Fact] public async Task Late_completion_after_lease_expiry_is_a_noop() {                      // Review Focus 1
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.ServiceThenTask());
    var id = await h.StartAsync();
    var entered = new TaskCompletionSource(); var release = new TaskCompletionSource();
    h.Handler.Behavior = async (ctx, _) => {
        if (h.Handler.Calls.Count == 1) { entered.SetResult(); await release.Task; }    // yalnızca ilk çağrı takılır
        return null;
    };
    var slow = h.Jobs.RunOnceAsync(Ct);                    // worker A handler'da bekliyor
    await entered.Task;
    // A'nın lease'i dolmuş olsun. Saat ilerletilmez (30 sn'lik handler zaman aşımı tetiklenmesin); lease SQL ile bitirilir.
    await h.ScalarAsync<int>("UPDATE job SET locked_until = @at RETURNING 1", new { at = h.Time.GetUtcNow() });
    Assert.Equal(1, await h.NewExecutor("b").RunOnceAsync(Ct));   // worker B aynı job'ı alır ve tamamlar
    release.SetResult();
    await slow;                                             // A'nın geç tamamlaması: istisna yok
    Assert.Equal(2, h.Handler.Calls.Count);
    Assert.Single(h.Handler.Calls.Select(c => c.JobId).Distinct());
    Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));   // tek görev, ikinci kez oluşmadı
    Assert.Equal(2, await h.VersionAsync(id));
    Assert.Empty(await h.JobsAsync(id));
}
[Fact] public async Task Engine_failure_backs_off_without_consuming_retries() {
    /* Store.BeforeCommit ilk çağrıda InvalidOperationException fırlatır → RunOnce fırlatmaz; job: retries 3, attempts 1, due_at T0+10s, locked_by NULL; incident yok.
       AdvanceAsync(10s) → tasks == [after]; Handler.Calls.Count == 2, aynı JobId */
}
[Fact] public void Handler_timeout_must_be_shorter_than_the_lease() { /* HandlerTimeout = LeaseDuration → JobExecutor kurulurken ArgumentException */ }
[Fact] public async Task Service_loop_processes_jobs_until_stopped() {
    /* realTime: true; servis ActivatorUtilities.CreateInstance<JobExecutorService>(h.Services) ile kurulur; StartAsync; start → Eventually(tasks == [after]); StopAsync istisnasız döner */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~JobStoreTests|FullyQualifiedName~JobExecutorTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet test` tümü PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): job executor with leases, handler retries and backoff`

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
