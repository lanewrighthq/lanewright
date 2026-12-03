### Task 12: Gözlemlenebilirlik

**Files:**
- Create: `src/Engine.Runtime/Telemetry/{EngineTelemetry,EngineMetrics}.cs`
- Create: `src/Engine.Runtime/Health/{HealthOptions,DatabaseHealthCheck,JobLagHealthCheck,OutboxHealthCheck,PartitionHealthCheck,EngineHealthChecksBuilderExtensions}.cs`
- Create: `tests/Engine.Integration.Tests/Infrastructure/MetricRecorder.cs`
- Modify: `src/Engine.Runtime/Commands/CommandProcessor.cs`, `src/Engine.Runtime/Jobs/JobExecutor.cs`, `src/Engine.Runtime/History/OutboxDispatcher.cs`, `src/Engine.Persistence/Jobs/JobStore.cs`, `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `Directory.Packages.props`
- Test: `tests/Engine.Integration.Tests/Runtime/{TelemetryTests,HealthCheckTests}.cs`

**Interfaces:**
- Consumes: `OutboxStore.GetBacklogAsync`, `PartitionMaintenance.GetStatusAsync`, `IncidentRaised.Code`.
- Produces:
  ```csharp
  namespace Engine.Runtime.Telemetry;
  public static class EngineTelemetry {
      public const string MeterName = "Engine.Runtime";
      public const string ActivitySourceName = "Engine.Runtime";
      public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
  }
  public sealed class EngineMetrics(IMeterFactory meterFactory) {       // singleton; CommandProcessor, JobExecutor, OutboxDispatcher kurucularına eklenir
      public Meter Meter { get; }
  }
  // JobStore'a eklenir:
  public Task<DateTimeOffset?> GetOldestDueAsync(DateTimeOffset now, CancellationToken ct = default);   // vadesi gelmiş ve kilitsiz en eski job'ın due_at'i

  namespace Engine.Runtime.Health;
  public sealed class HealthOptions {
      public TimeSpan JobLagDegraded { get; set; } = TimeSpan.FromSeconds(10);
      public TimeSpan JobLagUnhealthy { get; set; } = TimeSpan.FromSeconds(60);
      public TimeSpan OutboxLagDegraded { get; set; } = TimeSpan.FromSeconds(30);
      public TimeSpan OutboxLagUnhealthy { get; set; } = TimeSpan.FromMinutes(5);
  }
  public static class EngineHealthChecksBuilderExtensions {
      public static IHealthChecksBuilder AddEngineChecks(this IHealthChecksBuilder builder);   // "engine-database", "engine-jobs", "engine-outbox", "engine-partitions"
  }
  ```
- Produces (test): `MetricRecorder : IDisposable` — `MeterListener` ile yalnızca verilen `Meter`'ı dinler; `IReadOnlyList<(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags)> Measurements`; `long Sum(string instrument, params (string Key, object Value)[] tags)`; `void RecordObservableInstruments()` (gauge'ları okutur).

**Kurallar:**
- OpenTelemetry SDK'sı ve exporter'lar buraya eklenmez: runtime yalnızca BCL'in `Meter` / `ActivitySource` API'lerini kullanır; `AddMeter(EngineTelemetry.MeterName)` / `AddSource(…)` ve Npgsql izlemesi Plan 3'te host'ta bağlanır. `AddEngineRuntime` `services.AddMetrics()` çağırır.
- Enstrümanlar (spec 5.10):

  | Ad | Tür / birim | Etiketler | Ne zaman |
  |---|---|---|---|
  | `engine.commands` | Counter<long> | `command` (tür adı), `outcome` = `applied` / `unchanged` / `duplicate` / `rejected` (`ExecutionException`, `EngineException`) / `failed` (diğer) | her `ExecuteAsync` / `StartAsync` sonunda |
  | `engine.command.duration` | Histogram<double>, `s` | `command` | aynı |
  | `engine.command.conflicts` | Counter<long> | `command` | her `Conflict` sonucunda |
  | `engine.incidents.raised` | Counter<long> | `code` | commit edilen her `IncidentRaised` için |
  | `engine.jobs.acquired` | Counter<long> | `kind` | alınan her job |
  | `engine.job.delay` | Histogram<double>, `s` | `kind` | alındığı an `now − DueAt` |
  | `engine.jobs.failed` | Counter<long> | `final` = `true` (FailJob gönderildi) / `false` | her başarısız handler denemesi |
  | `engine.outbox.dispatched` | Counter<long> | — | yazılan history olayı sayısı |
  | `engine.outbox.backlog` | ObservableGauge<long> | — | dispatcher'ın her tur sonunda `GetBacklogAsync` ile güncellediği son değer |
  | `engine.outbox.oldest_age` | ObservableGauge<double>, `s` | — | aynı (boşsa 0) |

- İzler: her komut için `engine.command` activity'si — etiketler `engine.tenant`, `engine.command`, `engine.instance_id`, `engine.attempts`, `engine.outcome`; her job için `engine.job` — `engine.tenant`, `engine.job_id`, `engine.job_kind`. İstisnada activity durumu `Error`.
- Sağlık denetimleri istisna fırlatmaz; veritabanına ulaşılamazsa `Unhealthy` döner.
  - `engine-database`: `SELECT 1`.
  - `engine-jobs`: `now − GetOldestDueAsync` ≥ `JobLagUnhealthy` → `Unhealthy`; ≥ `JobLagDegraded` → `Degraded`.
  - `engine-outbox`: `OldestAge` için aynı mantık, `OutboxLag*` eşikleriyle.
  - `engine-partitions`: `!NextMonthExists || DefaultHasRows` → `Degraded`.

- [ ] **Step 1: Failing testler**

```csharp
// TelemetryTests(PostgresFixture fixture) — recorder = new MetricRecorder(h.Services.GetRequiredService<EngineMetrics>().Meter)
[Fact] public async Task Command_outcomes_are_counted() {
    /* TwoTasks: start, t1 tamamla, t1'i tekrar tamamla (TaskNotFound) →
       Sum("engine.commands", ("command","StartInstance"), ("outcome","applied")) == 1;
       ("CompleteUserTask","applied") == 1; ("CompleteUserTask","rejected") == 1; engine.command.duration 3 ölçüm */
}
[Fact] public async Task Conflicts_are_counted() { /* Task 6'daki araya girme düzeniyle → Sum("engine.command.conflicts") == 1 */ }
[Fact] public async Task Job_delay_is_recorded_in_seconds() { /* ServiceThenTask start (due T0); Time.Advance(3s); RunOnce → engine.job.delay tek ölçüm: 3.0, kind "Service" */ }
[Fact] public async Task Failed_attempts_and_incidents_are_counted() {
    /* retries: 2, handler hep fırlatır, sona kadar → Sum("engine.jobs.failed", ("final", false)) == 1; ("final", true) == 1;
       Sum("engine.incidents.raised", ("code","JobFailed")) == 1 */
}
[Fact] public async Task Outbox_gauges_report_the_backlog() { /* 3 start; Time.Advance(40s); bir DispatchOnceAsync (BatchSize 2) → recorder.RecordObservableInstruments(): backlog 1, oldest_age 40.0 */ }
[Fact] public async Task Command_activity_carries_its_tags() {
    /* ActivityListener ("Engine.Runtime"): CompleteTaskAsync → "engine.command" activity'si: engine.tenant "t1", engine.command "CompleteUserTask",
       engine.instance_id == id.ToString(), engine.attempts 1, engine.outcome "applied" */
}

// HealthCheckTests(PostgresFixture fixture)
[Fact] public async Task Database_check_is_healthy_and_unreachable_database_is_unhealthy() { /* kapalı bir porta bağlanan (`Timeout=1`) NpgsqlDataSource ile → Unhealthy, istisna yok */ }
[Fact] public async Task Job_lag_degrades_then_fails() {
    /* job due T0: T0+9s Healthy; T0+10s Degraded; T0+60s Unhealthy. Job kilitliyken (locked_until gelecekte) → Healthy */
}
[Fact] public async Task Outbox_lag_degrades_then_fails() { /* bir start (outbox satırı T0): +29s Healthy; +30s Degraded; +5m Unhealthy; dağıtılınca Healthy */ }
[Fact] public async Task Missing_next_month_partition_is_degraded() { /* EnsureAsync yokken Degraded; EnsureAsync(now, 2) sonrası Healthy */ }
[Fact] public async Task Rows_in_default_partition_are_degraded() {                              // Review Focus 5
    /* EnsureAsync(T0, 2) → Healthy. SQL ile instance_summary'ye ended_at = 2031-05-10 olan bir satır eklenir (default partition'a düşer)
       → PartitionHealthCheck Degraded; açıklamasında "default" geçer */
}
[Fact] public void AddEngineChecks_registers_four_named_checks() { /* HealthCheckServiceOptions.Registrations adları == ["engine-database", "engine-jobs", "engine-outbox", "engine-partitions"] */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~TelemetryTests|FullyQualifiedName~HealthCheckTests"` → FAIL.
- [ ] **Step 3:** Implement (`Microsoft.Extensions.Diagnostics` ve `Microsoft.Extensions.Diagnostics.HealthChecks` paketleri `Engine.Runtime`'a eklenir).
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 uyarı, tüm testler PASS.
- [ ] **Step 5:** Commit: `feat(runtime): metrics, traces and health checks`

---

## Plan yazarının kararları

Spec'in, yol haritasının ve Plan 1 kararlarının açık bıraktığı yerlerde verdiğim kararlar. Her biri sonraki planlarda geri alınabilir; maliyeti yanında.

**Kapsam ve görev düzeni**

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| K1 | 12 görev: yol haritasının 11'i aynen, başa "Plan 1 devir işleri" | Devir işleri çekirdeğe dokunur ve diğerlerinden bağımsız incelenir | Yok |
| K2 | `TimerOccurrence`'tan konumsal `Interval` kaldırılır | Devir notu "gereksiz" diyor; iki kaynaktan aralık okunması hata davetiyesi | Çekirdekte 3 test satırı |
| K3 | Erişilemeyen düğüm denetimi, uzun parse mesajları ve O(G×M) default-flow kontrolü bu planda **yok** | Runtime davranışını etkilemiyor; ilki Plan 4 öncesi, diğerleri Plan 3'ün API sınırlarıyla çözülür | Ertelenmiş kalır |
| K4 | `Runtime → Persistence` bağımlılığı; tek arayüz `IInstanceStore` | Spec yalnızca `Persistence → Core` diyor; arayüz, çakışma ve çökme testlerinin araya girebilmesi için gerekli tek dikiş | Küçük refactor |

**Şema**

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| K5 | Migration runner kendimiz (≈80 satır), DbUp değil | Yatay ölçekte düğümler aynı anda açılır: advisory lock şart, DbUp'ta varsayılan değil; ayrıca DbUp kendi Npgsql sürümünü sabitliyor | Sonradan DbUp'a geçiş kolay |
| K6 | PK her tabloda `(tenant_id, id)` | "Her unique key'de tenant_id" kuralının harfiyen karşılığı; yanlış tenant'la satıra ulaşmak imkânsız | Index başına birkaç bayt |
| K7 | `process_instance`'ta `status` sütunu yok | Satır yalnızca aktifken var; değer hep `Active` olurdu | Bir `ALTER TABLE` |
| K8 | `instance_summary` yalnızca **biten** instance'ları tutar ve o da aylık partition'lıdır (`ended_at`), history ile aynı saklama süresi | Başlangıçta da yazmak komut başına bir satır daha demek; partition'sız özet tablo sonsuza dek büyür ve sonradan partition'lamak tabloyu yeniden yazmak demek | Id ile okuma ~13 index yoklaması |
| K9 | Her iki partition'lı tabloda default partition | Eksik partition yüzünden komut asla başarısız olmasın; bedeli: default'a düşen satır o ayın partition'ını engeller, bu yüzden açılışta hazırlık servisi ve sağlık denetimi var | Elle onarım gerekebilir |
| K10 | `outbox`'ta unique key yok, yalnızca `id` üzerinde düz index | Dağıtıcı tenant'lar arası `ORDER BY id` tarar; `(tenant_id, id)` buna hizmet etmez, kimlik sütunu zaten tekil | Yok |
| K11 | `history_event` sırası `(instance_version, ordinal)`; unique index yok | Sürüm her commit'te bir artar, sıra numarası bedava gelir; tam-bir-kez yazımı transaction sağlıyor, unique ihlali bütün `COPY` batch'ini zehirlerdi | Çift kayıt olursa DB yakalamaz (Task 11 testi yakalar) |
| K12 | Yeni tablo `idempotency_key`; anahtar yalnızca istemci verdiyse yazılır, 24 saat saklanır | Görev tamamlanınca satırı silindiği için tekrarı instance üzerinden tanımak mümkün değil; start'ta tekillik için gerçek bir unique key gerekli | Anahtarlı komutta +1 satır |
| K13 | Sıcak tablolarda FK yok | FK her eklemede tanım satırına kilit ve ek okuma; bütünlük tek transaction + tutarlılık denetçisiyle | Bozulmayı DB değil test yakalar |
| K14 | `user_task.due_at` sütunu var ama 1. aşamada hep `NULL` | Spec tablosunda var, `ext:` özniteliği yok | Boş sütun |
| K15 | `user_task` index'leri: `(tenant_id, assignee, created_at, id)` ve `candidate_groups` üzerinde GIN; `instance_id` ve `business_key` index'i yok | "Bana atanan işler" için spec'in istediği; sıcak yol PK ile siler; fazladan her index yazma maliyeti | Plan 3 gerekirse `0002` ile ekler |
| K16 | `instance_search` projeksiyonu (değişkene göre arama) yapılmaz | Spec "1. aşamada gerekmeyebilir" diyor; API'de karşılığı yok | Gerekirse outbox'tan beslenen yeni bir tablo |
| K17 | Test ve referans sürüm PostgreSQL 17 (`postgres:17-alpine`) | Kullanılan her özellik 12+'da var; 17 yaygın ve güncel | İmaj etiketi değişir |

**Komut yolu**

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| K18 | Commit: açık transaction + tek `NpgsqlBatch`; ilk komut sürüm korumalı durum yazımı, satır sayısı 1 değilse rollback | Basit ve doğru; çakışma nadir olduğu için boşa giden iş önemsiz | Komut başına 3 round trip; tek round trip'e indirmek Plan 5 adayı |
| K19 | Çakışma: en çok 10 yeniden deneme, tam jitter'lı üstel bekleme (5 ms taban, 200 ms tavan) | Spec ≤ 10 paralel dal varsayıyor; sayılar yük testiyle ayarlanır | Ayar değişikliği |
| K20 | Zaman uygulamadan (`TimeProvider`) gelir, SQL'de `now()` yok | Lease, timer ve backoff testleri beklemeden, belirlenimli çalışır | Düğüm saatleri arası fark kadar erken/geç tetikleme (NTP varsayımı) |
| K21 | 256 KB kuralı: yalnızca değişken getiren komutlar ve yalnızca durumu büyütüyorlarsa reddedilir | `FireTimer` / `FailJob`'ı boyut yüzünden reddetmek job'ı zehirler; küçültmeyi reddetmek instance'ı kilitler | Durum sınırı biraz aşabilir (token sınırı 1000 ile sınırlı) |
| K22 | Satırı olmayan instance: kullanıcı komutu → özet varsa `InstanceNotActive`, yoksa `InstanceNotFound`; job/timer komutu → hatasız no-op, job satırı silinir | R39'un doğal uzantısı; son incelemenin Plan 2'ye bıraktığı soru | Yok |
| K23 | PostgreSQL'in saklayamadığı metin (U+0000, eşsiz surrogate): değişkende `InvalidVariables`, düz metin girdide `InvalidInput`, handler hata mesajında U+FFFD ile temizlenir | jsonb ve `text` bunları reddeder; aksi halde 500 ya da zehirli job | Çok nadir meşru veri reddedilir |
| K24 | Runtime hataları `EngineException` (`DefinitionNotFound`, `InstanceNotFound`, `StateTooLarge`, `TooManyConflicts`, `InvalidInput`); çekirdeğin `ExecutionException`'ı aynen geçer | Plan 3'ün HTTP eşlemesi iki kapalı kümeden yapılır | İsim değişikliği |
| K25 | "Son sürüm" önbelleğe alınmaz; tanım id ile süresiz önbelleklenir | Deploy'dan hemen sonraki start başka düğümde eski sürümü başlatmasın | Start başına bir index sorgusu (Plan 5 ölçer) |
| K26 | History'ye dört runtime kaydı eklenir: `UserTaskCreated`, `UserTaskCompleted`, `IncidentRaised`, `IncidentResolved` | Yoksa görevi kimin tamamladığı ve incident metni silinen satırla birlikte kaybolur; ek satır maliyeti yok (aynı outbox satırı) | History biraz büyür |

**Job'lar ve timer'lar**

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| K27 | Lease 60 sn, handler zaman aşımı 30 sn, lease yenileme yok | Zaman aşımı lease'ten kısa olunca "handler çalışırken lease doldu" olağan dışı kalır; yine de olursa Review Focus 1 korur | Uzun handler'lar için ayar gerekir |
| K28 | Poll 500 ms, batch 32, eşzamanlılık 16 | Timer sapması p99 < 2 sn hedefi; sayılar yük testine | Ayar değişikliği |
| K29 | Handler hatasında backoff 10 sn × 2ⁿ, tavan 10 dk, jitter yok | Spec "backoff" diyor; jitter'sız olması testleri belirlenimli tutar | Ayar değişikliği |
| K30 | Motor/altyapı hatası deneme hakkı tüketmez ve incident açmaz; aynı backoff ile ertelenir | `CONTRACT.md`: "başka her istisna hatadır, körü körüne tekrar etme" — veritabanı kesintisi iş hatası sayılmamalı | Kalıcı bir hata sonsuza dek 10 dk'da bir denenir (metrik ve log görünür kılar) |
| K31 | Eksik handler başarısız denemedir (hemen incident değil) | Kademeli dağıtımda handler'ı olan düğüm job'ı sonraki denemede alabilir | Gerçekten eksikse incident backoff kadar gecikir |
| K32 | Handler, değişkenlerin çalıştırma anındaki kopyasını alır; sonucu `JsonNode.Parse` ile yeniden kurulur | Handler'ın girdiye ihtiyacı var; `CONTRACT.md` madde 9 | Service job başına bir ek okuma |
| K33 | Timer-start job'ı `job` tablosunda `kind = 'TimerStart'`, `instance_id NULL`, `definition_id` dolu; cycle `payload`'da | Aynı executor, aynı lease; ızgara başlangıcı saklanmazsa her ateşlemede kayar | `job` tablosunda iki nullable sütun |
| K34 | Çift başlatmayı tüketilen job satırının silinmesi engeller (silinemediyse rollback); deploy ile ateşleme `(tenant, key)` advisory lock'unu özel/paylaşımlı alır | İkinci bir tablo ya da benzersizlik anahtarı gerekmeden tam-bir-kez; eski sürümün timer'ının yeni sürümden sonra yaşaması yarışını kapatır | Yok |
| K35 | Geçmiş tarihli `timeDate` start timer'ı planlanmaz; ilk tetiklemesi hesaplanamayan start timer deploy'u reddeder | R47 ile aynı ilke (kaçırılan çalıştırılmaz); eski bir modeli yeniden deploy etmek beklenmedik instance başlatmasın; sessiz kabul yok | Kullanıcı "hemen başlat" bekliyorsa şaşırır (`TimerStarts` listesi boş gelir) |

**History, bakım, gözlemlenebilirlik**

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| K36 | Komut başına tek outbox satırı (olaylar JSON dizisi); dağıtıcı silme + `COPY`'yi tek transaction'da yapar | Komut yolunda tek satır; aynı veritabanı olduğu için tam-bir-kez bedava | Dağıtıcı JSON ayrıştırır |
| K37 | Okunamayan outbox satırı `history_unreadable` türüyle kenara alınır | Tek bozuk satır dağıtımı sonsuza dek durdurmasın, veri de kaybolmasın | Elle inceleme gerekir |
| K38 | Saklama: içinde bulunulan ay + 12 tam ay; bakım saatte bir, 2 ay ileriyi hazırlar; `DROP` 500 ms `lock_timeout` ile | "Varsayılan 12 ay" spec'te; `DROP` kısa bir özel kilit ister, süre aşılırsa bir sonraki saatte denenir | Ayda bir, en çok 0,5 sn'lik duraksama |
| K39 | Açılışta migration + partition hazırlığı ilk hosted service olarak çalışır (`MigrateOnStartup` ile kapatılabilir) | Hiçbir komut partition'lar oluşmadan çalışmasın | Açılış birkaç yüz ms uzar |
| K40 | Runtime'da OpenTelemetry paketi yok; yalnızca `Meter` / `ActivitySource` | .NET'in yerel API'leri OTel ile birebir; SDK ve exporter seçimi host'un (Plan 3) işi | Yok |
| K41 | Sağlık eşikleri: job gecikmesi 10 sn / 60 sn, outbox 30 sn / 5 dk | Timer hedefi 2 sn, history "birkaç saniye gecikmeli"; eşikler bunların birkaç katı | Ayar değişikliği |
| K42 | Enum'lar veritabanında C# adıyla metin | Durum JSON'uyla aynı yazım (R17), sorgularda okunur | Yeniden adlandırma migration ister |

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

## Task 12 notes from the controller
- Pre-flight rulings naming Task 12: F11 (a health check catches only to return Unhealthy with the exception; no empty catch), F13 (OutboxDispatcher gets TimeProvider + EngineMetrics), F14 (no direct constructor calls — DI/ActivatorUtilities), F16 (backlog counts only kind = 'history'), F20, F23 (AddEngineRuntime never calls AddHealthChecks; host/tests call AddHealthChecks().AddEngineChecks()), F24 (TimerStartRunner records the same command/duration/incident metrics through EngineMetrics).
- K40: only `Meter` / `ActivitySource` in Runtime (no OpenTelemetry packages); K41 thresholds.
- History set-aside kinds `history_unreadable` and `history_failed` (P15) are not part of the backlog gauges; log them instead.
- **First, in a separate commit (`test(runtime): Task 11 review follow-ups`):** Task 11 review M1 — bound `RunUntilNoJobsAsync` well under the lease (`.WaitAsync(30 s, Ct)`) and add one race with a short lease (`LeaseDuration = 2 s`, `HandlerTimeout = 1 s`) and handlers that sometimes stall past the timeout, asserting exactly one outcome per job and the ConsistencyChecker; M2 — read the month after `host.StartAsync` in `Host_prepares_an_empty_database_and_runs_the_workers` (fix the comment).
