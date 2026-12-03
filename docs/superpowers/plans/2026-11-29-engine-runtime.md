# BPMN Engine — Plan 2: Engine.Persistence + Engine.Runtime Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Plan 1'in saf çekirdeğini (`Engine.Core`) PostgreSQL üzerinde çalıştıran katman: tanım ve instance depoları, optimistic locking'li komut döngüsü, lease'li job executor, timer start event'leri, outbox → history yazıcısı, partition bakımı ve gözlemlenebilirlik.

**Architecture:** `Engine.Persistence` tüm SQL'in sahibidir: bir komutun sonucu (`ExecutionResult`) tek transaction'da tek `NpgsqlBatch` olarak yazılır (durum satırı `version` korumasıyla, efekt satırları, bir outbox satırı). `Engine.Runtime` orkestrasyondur: `CommandProcessor` yükle → `ProcessExecutor.Execute` → kaydet döngüsünü çakışmada baştan çalıştırır; `JobExecutor` vadesi gelen job'ları `FOR UPDATE SKIP LOCKED` + lease ile alıp handler'ı transaction dışında çalıştırır; `OutboxDispatcher` history'yi `COPY` ile aylık partition'lara taşır. Arka plan servisleri, testlerin doğrudan çağırdığı `RunOnceAsync` tarzı metotların üzerinde ince döngülerdir.

**Tech Stack:** .NET 9 (`net9.0`, R19), C# 13, Npgsql 10.0.4, Dapper 2.1.100, Microsoft.Extensions.* 10.0.15, `System.Diagnostics.Metrics` / `ActivitySource`, xUnit v3, Testcontainers.PostgreSql 4.17.0 (`postgres:17-alpine`), Microsoft.Extensions.TimeProvider.Testing.

**Spec:** `docs/superpowers/specs/2026-11-28-bpmn-engine-design.md` (bölüm 5.1, 5.3–5.12 bağlayıcı)

**Çekirdek sözleşmesi:** `src/Engine.Core/CONTRACT.md` — runtime bu dosyadaki her yükümlülüğe uyar. Uygulayıcı her görevden önce okur.

**Yol haritası ve Plan 1 kararları:** `docs/superpowers/plans/2026-11-28-roadmap.md`, `docs/superpowers/plans/2026-11-29-plan1-kararlar.md` (R1–R52)

**Plan serisi (bu plan 2/5):** 1. Engine.Core ✔ · **2. Persistence + Runtime ← bu plan** · 3. Api + Host · 4. Modeler · 5. Yük testi

### Görev listesi, yol haritası eşlemesi ve model/efor

Yol haritasındaki 11 görev korunur ve bir kaydırılır; başa Plan 1'in devrettiği işler için bir görev eklenir (çekirdeğe dokunan tek görev, ayrı incelenebilir). Toplam **12 görev**.

| # | Görev | Yol haritası # | Uygulayıcı | İnceleyici |
|---|---|---|---|---|
| 1 | Plan 1 devir işleri (çekirdek) | — (yeni) | Sonnet / medium | Sonnet / medium |
| 2 | Şema, migration runner, Testcontainers altyapısı | 1 | Sonnet / high | Opus / high |
| 3 | Tanım deposu | 2 | Sonnet / medium | Sonnet / medium |
| 4 | Instance deposu (optimistic locking, özet tablo) | 3 | Sonnet / high | Opus / high |
| 5 | Efekt uygulayıcı | 4 | Opus / high | Opus / high |
| 6 | Komut işleyici | 5 | Opus / high | Opus / xhigh |
| 7 | Job executor | 6 | Opus / high | Opus / xhigh |
| 8 | Timer start event'leri | 7 | Sonnet / high | Opus / medium |
| 9 | Outbox dispatcher, history, partition'lar | 8 | Sonnet / high | Opus / medium |
| 10 | Incident ve yönetim işlemleri, host bağlantıları | 9 | Sonnet / medium | Sonnet / medium |
| 11 | Eşzamanlılık ve çökme testleri | 10 | Opus / high | Opus / high |
| 12 | Gözlemlenebilirlik | 11 | Sonnet / medium | Sonnet / low |

## Global Constraints

- **Framework:** `net9.0` (R19). .NET 10 / C# 14'e özgü API kullanılmaz; `net10.0` ayrı bir retarget commit'idir, bu planın işi değildir.
- **Bağımlılık yönü:** `Engine.Persistence → Engine.Core`; `Engine.Runtime → Engine.Core, Engine.Expressions, Engine.Persistence`. `Engine.Core` paketsiz kalır; ona yalnızca Task 1 dokunur.
- **Veri erişimi:** Npgsql + Dapper; EF Core yok. Satır → kayıt eşlemesi olan okumalarda Dapper; bayt, batch ve `COPY` gereken yerde ham Npgsql. Migration'lar gömülü düz SQL dosyalarıdır.
- **Paket sürümleri (2026-11-29'da NuGet'te `net9.0` hedefiyle doğrulandı):** Npgsql `10.0.4`, Dapper `2.1.100`, Testcontainers.PostgreSql `4.17.0`, Microsoft.Extensions.{Hosting.Abstractions, Hosting, Options, DependencyInjection, Logging, Diagnostics} `10.0.15`, Microsoft.Extensions.Diagnostics.HealthChecks `9.0.23`. Npgsql 11 ve Microsoft.Extensions 11 `net9.0`'ı hedeflemez, kullanılmaz. Hepsi `Directory.Packages.props` üzerinden (central package management).
- **Derleme kuralları:** `Nullable` açık, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`. `src/` altında kural kapatılmaz; plan imzasıyla çakışan bir kural yalnızca gerekçeli, dar kapsamlı `[SuppressMessage]` ile ve görev raporunda bildirilerek kapatılır (R4). Loglar `[LoggerMessage]` kaynak üretimli metotlarla yazılır.
- **Multi-tenancy:** Her veri tablosunda `tenant_id text NOT NULL` vardır ve her unique key `tenant_id` ile başlar. Her sorgu `tenant_id = @tenant` ile süzer. Yalnızca üç tarama tenant'lar arasıdır: job alma, outbox dağıtma, bakım. Testlerde tenant `"t1"`; tek müşterili kurulumun sabiti `"default"`.
- **Zaman:** "Şimdi" her zaman `TimeProvider.GetUtcNow()`'dan gelir ve SQL'e parametre olarak geçer; SQL'de `now()` / `CURRENT_TIMESTAMP` yoktur. Her `DateTimeOffset` parametresi `ToUniversalTime()` ile gönderilir (Npgsql sıfır olmayan offset'i reddeder). `timestamptz` mikrosaniye tutar: bellekteki zamanı DB'den okunanla eşitlikle karşılaştıran kod yazılmaz.
- **Id'ler:** Runtime'ın ürettiği her varlık id'si (instance, job) `IIdGenerator`'dan (`GuidV7IdGenerator`) gelir.
- **SQL:** Metinler sabittir, tüm değerler parametredir (commit batch'inde konumsal: `$1, $2…`). Yalnızca `PartitionMaintenance` tablo adı üretir ve bunu sadece yıl/ay tamsayılarından yapar. Dapper eşlemesinde sütunlar SQL'de kayıt alanının adıyla `AS` ile adlandırılır (global `MatchNamesWithUnderscores` ayarı yok).
- **Yabancı anahtar yok:** Sıcak tablolar arasında FK tanımlanmaz; bütünlüğü tek transaction sağlar ve Task 11'deki tutarlılık denetçisi doğrular.
- **Satır bütçesi (spec 5.12):** Bir komut şunları yazar: 1 durum satırı + efektlerin satırları + history için en fazla 1 outbox satırı (+ yalnızca istemci idempotency anahtarı verdiyse 1 satır). Komut yolu `history_event`'e asla doğrudan yazmaz.
- **`CONTRACT.md` yükümlülükleri:** (1) instance'ın başladığı tanım sürümü kullanılır; (2) efektler listedeki sırayla, durum yazımıyla aynı transaction'da uygulanır; (3) sürüm çakışmasında yeniden okunur, yeniden çalıştırılır, önceki koşunun efektleri atılır; (4) `ExecutionResult.State` değiştirilmez; (5) `CompleteJob` / `FailJob` / `FireTimer`'ın adını verdiği job satırı `Changed == false` olsa da silinir; (6) `FailJob` yalnızca denemeler bitince gönderilir; (7) job komutundaki `InvalidVariables` başarısız bir handler denemesidir; (8) durum yalnızca `InstanceStateSerializer` ile saklanır; (9) dışarıdan gelen değişkenler `JsonNode.Parse` ile kurulmuş olmalıdır.
- **Durum boyutu sınırı:** 256 KB = `262_144` bayt, `InstanceStateSerializer.Serialize` çıktısı üzerinde ölçülür (kural Task 6'da).
- **Enum'lar veritabanında** C# adlarıyla metin olarak durur (`'Service'`, `'TimerStart'`, `'Completed'`, `'ElementActivated'`) — durum JSON'uyla aynı yazım (R17).
- **Test kuralları:** Entegrasyon testleri `tests/Engine.Integration.Tests` içinde, gerçek PostgreSQL'e karşı çalışır; her test kendi veritabanını alır. Zaman `FakeTimeProvider` ile ilerletilir; arka plan döngüleri yerine `RunOnceAsync` / `DispatchOnceAsync` çağrılır. Gerçek zamanla bekleyen testler yalnızca "döngü çalışıyor" duman testleridir ve `Eventually(…, timeout: 10 s)` ile yoklar; `Task.Delay`/`Thread.Sleep` ile sabit bekleme yoktur. İptal belirteci alan her çağrıya `TestContext.Current.CancellationToken` verilir (xUnit1051; örneklerde `Ct`).
- **Git:** Branch `feat/engine-runtime` (hazır). Commit'ler yereldir; push yapılmaz.
- **İndirmeler:** İlk derleme NuGet paketlerini, ilk test koşusu `postgres:17-alpine` imajını indirir.

## Review Focus

Spec'in ima ettiği ama görev testleri olmadan kimsenin denemeyeceği, kullanıcıyı en çok vuracak beş durum (en olası olan başta). Her biri sahibi olan görevde bir testle sabitlenir.

1. **Handler hâlâ çalışırken lease'in dolması** (iptal belirtecini dinlemeyen yavaş handler, duraklayan süreç, yavaş commit): ikinci worker aynı job'ı alır, ikisi de `CompleteJob` gönderir. Beklenen: token bir kez ilerler, geç gelen tamamlama hatasız bir no-op'tur, ikinci bir görev/satır oluşmaz. → Task 7, `Late_completion_after_lease_expiry_is_a_noop`.
2. **UTC olmayan offset'li timer tarihi** (`2026-12-01T09:00:00+03:00` — Türkiye'de olağan yazım): Npgsql sıfır olmayan offset'li `DateTimeOffset`'i reddeder ve komut patlar. Beklenen: aynı an (`06:00Z`) saklanır. → Task 5, `Timer_due_date_with_offset_is_stored_as_the_same_instant`.
3. **Satırı artık olmayan instance'a komut** (son görevde çift tıklama, bitmiş instance'ın geç gelen timer'ı): R39 yalnızca bitmiş durumun verildiği hali kapsar; burada satır yoktur. Beklenen: kullanıcı komutu `InstanceNotActive` (hiç var olmadıysa `InstanceNotFound`), job/timer komutu hatasız no-op ve job satırı silinir. → Task 6, `Command_for_an_instance_whose_row_is_gone`.
4. **PostgreSQL'in saklayamadığı metin** (değişkende `\u0000` ya da eşi olmayan surrogate — jsonb ikisini de reddeder): Beklenen: API komutunda `InvalidVariables`, hiçbir şey yazılmaz; handler sonucunda başarısız deneme — asla zehirli job ya da 500. → Task 6, `Variable_with_nul_character_is_InvalidVariables_and_stores_nothing`; Task 7, `Handler_result_with_nul_character_counts_as_failed_attempt`.
5. **Partition'ı olmayan aya yazım** (bakım döngüsü ay sınırını kaçırdı): Beklenen: komut ve history yazımı başarısız olmaz, satır default partition'a düşer, sağlık denetimi `Degraded` olur. → Task 4, `Ending_in_a_month_without_partition_still_commits`; Task 9, `Event_in_a_month_without_partition_lands_in_default`; Task 12, `Rows_in_default_partition_are_degraded`.

---

## File Structure

```
Directory.Packages.props                         yeni paket sürümleri (Task 2, 6, 10, 12)
BpmnEngine.slnx                                  üç yeni proje
src/Engine.Core/                                 yalnızca Task 1: CONTRACT.md, Parsing/ProcessReader.cs, Timers/TimerSpec.cs, Timers/TimerCycle.cs
src/Engine.Persistence/
  Pg.cs                                          Dapper kurulumu (timestamptz ↔ DateTimeOffset), Utc()
  Migrations/SchemaMigrator.cs                   gömülü SQL'leri advisory lock altında uygular
  Migrations/Scripts/0001_initial.sql            tüm şema
  Definitions/DefinitionStore.cs                 deploy, hash, sürümleme, parse önbelleği
  Definitions/DeployedDefinition.cs              DeployedDefinition, DeploymentResult, ScheduledTimerStart
  Definitions/DefinitionLock.cs                  (tenant, key) advisory lock SQL'i
  Instances/IInstanceStore.cs                    arayüz + StoredInstance, InstanceTarget, InstanceView, InstanceCommit, CommitOutcome, TimerStartFire
  Instances/PostgresInstanceStore.cs             yükleme, commit transaction'ı
  Instances/EffectBatchWriter.cs                 efekt → batch komutu
  Instances/IdempotencyKeyStore.cs               eski anahtarların silinmesi
  Jobs/JobStore.cs  Jobs/AcquiredJob.cs          SKIP LOCKED + lease, fenced reschedule
  Jobs/TimerStartJobs.cs                         timer-start job SQL'i, TimerStartPayload
  Outbox/HistoryPayload.cs                       outbox'taki history JSON'unun yazımı/okunması, HistoryEntry
  Outbox/OutboxStore.cs                          DELETE … RETURNING + COPY, birikim ölçümü
  History/HistoryStore.cs                        instance history okuması
  Partitions/PartitionMaintenance.cs             aylık partition oluşturma / düşürme / durum
src/Engine.Runtime/
  EngineException.cs  IProcessEngine.cs  ProcessEngine.cs
  Commands/CommandProcessor.cs  Commands/CommandRequest.cs  Commands/CommandProcessorOptions.cs  Commands/StorableText.cs
  Jobs/IServiceTaskHandler.cs  Jobs/JobExecutor.cs  Jobs/JobExecutorOptions.cs  Jobs/JobExecutorService.cs  Jobs/TimerStartRunner.cs
  History/OutboxDispatcher.cs  History/OutboxOptions.cs  History/OutboxDispatcherService.cs
  Maintenance/EngineMaintenance.cs  Maintenance/MaintenanceOptions.cs  Maintenance/MaintenanceService.cs
  Hosting/EngineOptions.cs  Hosting/EngineServiceCollectionExtensions.cs  Hosting/DatabasePreparationService.cs
  Telemetry/EngineTelemetry.cs  Telemetry/EngineMetrics.cs
  Health/*.cs                                    dört IHealthCheck + HealthOptions + kayıt uzantısı
  Log.cs                                         [LoggerMessage] metotları
tests/Engine.Integration.Tests/
  Infrastructure/  PostgresFixture, TestDatabase, DatabaseTest, Processes, CoreRun, RuntimeHarness,
                   InterceptingInstanceStore, RecordingHandler, ConsistencyChecker, MetricRecorder, Eventually
  Persistence/     Schema, Migrator, DefinitionStore, InstanceStore, EffectApplier, HistoryPayload, JobStore, Partition testleri
  Runtime/         CommandProcessor, Idempotency, StateLimit, JobExecutor, TimerStart, History, Maintenance,
                   Management, Scenario, Hosting, Telemetry, HealthCheck testleri
  Concurrency/     InstanceContention, JobRace, CrashRecovery testleri
  (bağlantılı) ../Engine.Core.Tests/Harness/BpmnXml.cs, Harness/Fixtures.cs, Fixtures/*.bpmn
```

---

### Task 1: Plan 1 devir işleri (çekirdek)

**Files:**
- Modify: `src/Engine.Core/CONTRACT.md`
- Modify: `src/Engine.Core/Parsing/ProcessReader.cs` (`ReadScopeElement`, satır 74–131)
- Modify: `src/Engine.Core/Timers/TimerSpec.cs` (`TimerOccurrence`, `ResolveFirst`), `src/Engine.Core/Timers/TimerCycle.cs:67`
- Test: `tests/Engine.Core.Tests/Parsing/ValidationTests.cs`, `tests/Engine.Core.Tests/Timers/TimerSpecTests.cs:48,179,180`

**Interfaces:**
- Produces: `public readonly record struct TimerOccurrence(DateTimeOffset DueAt, int? RemainingRepetitions) { public TimerCycle? Cycle { get; init; } }` — konumsal `Interval` kalkar; aralık `Cycle.Value.Interval`'dan okunur. Sonraki görevler yalnızca `Cycle` kullanır.

- [ ] **Step 1: Failing testler** (`ValidationTests.cs`, dosyadaki `Parser` alanıyla)

```csharp
[Fact]
public void Ext_attribute_on_unsupported_element_reports_only_UnsupportedElement()
{
    var result = Parser.Parse(BpmnXml.Wrap("""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
        <scriptTask id="x" ext:type="a"/>
        <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>"""));
    var error = Assert.Single(result.Errors, e => e.ElementId == "x");
    Assert.Equal(ParseErrorCodes.UnsupportedElement, error.Code);
}

[Fact]
public void Ext_attribute_on_supported_element_without_ext_attributes_is_still_rejected()
{
    var result = Parser.Parse(BpmnXml.Wrap("""
        <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/>
        <exclusiveGateway id="x" ext:type="a"/>
        <sequenceFlow id="f2" sourceRef="x" targetRef="e"/><endEvent id="e"/>"""));
    Assert.Contains(result.Errors, e => e.ElementId == "x" && e.Code == ParseErrorCodes.InvalidAttribute);
}
```

`TimerSpecTests.cs`: satır 48 → `Assert.Equal(IsoDuration.Parse("PT1H"), o.Cycle!.Value.Interval);`, satır 179–180 → `.Interval` yerine `.Cycle`.

- [ ] **Step 2:** `dotnet test tests/Engine.Core.Tests` → yalnızca `Ext_attribute_on_unsupported_element_reports_only_UnsupportedElement` FAIL (`x` için iki hata: `UnsupportedElement` ve `InvalidAttribute`); `Cycle`'a çevrilen timer testleri geçer.
- [ ] **Step 3:** `ReadScopeElement`'te `CheckExtensionAttributes` çağrısını `switch`'in `default` dalı dışındaki dallara taşı (desteklenmeyen eleman hakkında başka hiçbir şey doğrulanmaz). `TimerOccurrence`'tan `Interval` parametresini kaldır; `TimerCycle.TryFirstAfter` ve `TimerSpec.ResolveFirst` içindeki üç kurucu çağrısını güncelle.
- [ ] **Step 4:** `CONTRACT.md` — üç değişiklik, metinler aynen:
  - Limits tablosu, `TimerCycle.MaxCalendarSteps` satırının son hücresi: `First occurrence: a TimerError incident (a timer start event is refused at deploy). Later occurrences: the cycle stops (no further occurrence).`
  - "Per command" listesine 9. madde: `**Build command variables with JsonNode.Parse only.** The variable check walks objects and arrays. A JsonValue that wraps a CLR object, or an object-kind JsonElement (possible only through JsonValue.Create in code), is not walked and can still fail in Serialize. Re-parse anything a handler built in code.`
  - Limits tablosunun altına: `Tokens created by non-interrupting boundary firings are never refused, but they count toward MaxTokensPerInstance. An endless reminder whose path waits adds one token per firing; past 1000, every later split in that instance raises TokenLimitExceeded.`
- [ ] **Step 5:** `dotnet build -warnaserror && dotnet test tests/Engine.Core.Tests` → 0 uyarı, tüm testler PASS (912 + 2).
- [ ] **Step 6:** Commit: `fix(core): plan 1 hand-over items`

---

### Task 2: Şema, migration runner ve Testcontainers altyapısı

**Files:**
- Create: `src/Engine.Persistence/Engine.Persistence.csproj`, `src/Engine.Persistence/Pg.cs`
- Create: `src/Engine.Persistence/Migrations/SchemaMigrator.cs`, `src/Engine.Persistence/Migrations/Scripts/0001_initial.sql`
- Create: `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj`, `tests/Engine.Integration.Tests/Infrastructure/{PostgresFixture,TestDatabase,DatabaseTest,Eventually}.cs`
- Modify: `Directory.Packages.props`, `BpmnEngine.slnx`
- Test: `tests/Engine.Integration.Tests/Persistence/{SchemaTests,MigratorTests}.cs`

**Interfaces:**
- Produces:
  ```csharp
  namespace Engine.Persistence;
  internal static class Pg {
      public static void EnsureDapper();                        // statik kurucuda SqlMapper.AddTypeHandler(UtcDateTimeOffsetHandler); Dapper kullanan her sınıfın statik kurucusu çağırır
      public static DateTimeOffset Utc(DateTimeOffset value);   // value.ToUniversalTime()
  }
  namespace Engine.Persistence.Migrations;
  public sealed class SchemaMigrator(NpgsqlDataSource dataSource, TimeProvider time) {
      public const long AdvisoryLockKey = 724_001;
      public Task<int> MigrateAsync(CancellationToken ct = default);   // bu çağrının uyguladığı betik sayısı
  }
  ```
- Produces (test):
  ```csharp
  public sealed class PostgresFixture : IAsyncLifetime {      // [assembly: AssemblyFixture(typeof(PostgresFixture))]
      public const string Image = "postgres:17-alpine";
      public Task<TestDatabase> CreateDatabaseAsync(bool migrated = true);   // migrated: göç edilmiş şablondan klon; false: boş veritabanı
  }
  public sealed class TestDatabase : IAsyncDisposable { public NpgsqlDataSource DataSource { get; } public string ConnectionString { get; } }
  public abstract class DatabaseTest(PostgresFixture fixture) : IAsyncLifetime {
      protected TestDatabase Database { get; }  protected NpgsqlDataSource Db { get; }       // InitializeAsync'te oluşur
      protected static CancellationToken Ct => TestContext.Current.CancellationToken;
      protected Task<T> ScalarAsync<T>(string sql, object? args = null);
      protected Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? args = null);
  }
  public static class Eventually { public static Task AssertAsync(Func<Task<bool>> condition, TimeSpan? timeout = null); }  // varsayılan 10 sn, 50 ms'de bir yoklar
  ```

**Kurallar:**
- `Engine.Persistence.csproj`: `ProjectReference` Core; `PackageReference` Npgsql, Dapper; `<EmbeddedResource Include="Migrations/Scripts/*.sql" />`; `InternalsVisibleTo("Engine.Integration.Tests")`.
- Migration runner kendi yazılır (DbUp alınmaz; gerekçe kararlar bölümünde). Tek bağlantıda `pg_advisory_lock(AdvisoryLockKey)` alır; `schema_migration (version integer PRIMARY KEY, name text NOT NULL, checksum bytea NOT NULL, applied_at timestamptz NOT NULL)` tablosunu yoksa oluşturur; `NNNN_ad.sql` betiklerini numara sırasıyla, her birini kendi transaction'ında uygular ve satırını yazar. Uygulanmış bir betiğin SHA-256'sı değişmişse `InvalidOperationException`. `schema_migration` runner'ın meta tablosudur; `tenant_id` taşımayan tek tablodur.
- Test konteyneri `fsync=off`, `synchronous_commit=off`, `full_page_writes=off` ile başlar. Fixture bir kez `engine_template` veritabanını göç ettirir; `CreateDatabaseAsync` `CREATE DATABASE "t_<n>" TEMPLATE engine_template` çalıştırır (şablona açık bağlantı kalmamalı). Şablonda yalnızca migration vardır; aylık partition yoktur (testlerde satırlar default partition'a düşer, partition testleri kendi `EnsureAsync`'ini çağırır).
- Test projesi: `OutputType=Exe`; paketler `Engine.Core.Tests` ile aynı (xunit.v3, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk, Microsoft.Extensions.TimeProvider.Testing) + Testcontainers.PostgreSql, Npgsql, Dapper; Core, Expressions, Persistence referansları; `<Compile Include="../Engine.Core.Tests/Harness/BpmnXml.cs" Link="Harness/BpmnXml.cs" />`, aynı şekilde `Harness/Fixtures.cs`; `<None Include="../Engine.Core.Tests/Fixtures/**" Link="Fixtures/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />`.

**`0001_initial.sql` (tamamı):**

```sql
CREATE TABLE process_definition (
    tenant_id   text        NOT NULL,
    id          uuid        NOT NULL,
    key         text        NOT NULL,
    version     integer     NOT NULL,
    name        text,
    xml         text        NOT NULL,
    hash        bytea       NOT NULL,
    deployed_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id),
    CONSTRAINT process_definition_key_version UNIQUE (tenant_id, key, version)
);

CREATE TABLE process_instance (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    definition_id uuid        NOT NULL,
    business_key  text,
    state         jsonb       NOT NULL,
    version       bigint      NOT NULL,
    started_at    timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);

CREATE TABLE instance_summary (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    definition_id uuid        NOT NULL,
    business_key  text,
    status        text        NOT NULL,
    started_at    timestamptz NOT NULL,
    ended_at      timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id, ended_at)
) PARTITION BY RANGE (ended_at);
CREATE TABLE instance_summary_default PARTITION OF instance_summary DEFAULT;

CREATE TABLE user_task (
    tenant_id        text        NOT NULL,
    id               uuid        NOT NULL,
    instance_id      uuid        NOT NULL,
    element_id       text        NOT NULL,
    assignee         text,
    candidate_groups text[]      NOT NULL,
    form_key         text,
    due_at           timestamptz,
    created_at       timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX user_task_assignee ON user_task (tenant_id, assignee, created_at, id) WHERE assignee IS NOT NULL;
CREATE INDEX user_task_candidate_groups ON user_task USING gin (candidate_groups);

CREATE TABLE job (
    tenant_id     text        NOT NULL,
    id            uuid        NOT NULL,
    kind          text        NOT NULL,
    instance_id   uuid,
    definition_id uuid,
    element_id    text        NOT NULL,
    handler_type  text,
    due_at        timestamptz NOT NULL,
    retries       integer     NOT NULL,
    attempts      integer     NOT NULL DEFAULT 0,
    locked_by     text,
    locked_until  timestamptz,
    payload       jsonb,
    PRIMARY KEY (tenant_id, id),
    CONSTRAINT job_kind CHECK (kind IN ('Service', 'Timer', 'TimerStart')),
    CONSTRAINT job_owner CHECK (
        (kind = 'TimerStart' AND instance_id IS NULL AND definition_id IS NOT NULL)
        OR (kind <> 'TimerStart' AND instance_id IS NOT NULL AND definition_id IS NULL))
);
CREATE INDEX job_due ON job (due_at);
CREATE INDEX job_timer_start ON job (tenant_id, definition_id) WHERE kind = 'TimerStart';

CREATE TABLE incident (
    tenant_id   text        NOT NULL,
    id          uuid        NOT NULL,
    instance_id uuid        NOT NULL,
    element_id  text        NOT NULL,
    job_id      uuid,
    code        text        NOT NULL,
    message     text        NOT NULL,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, id)
);
CREATE INDEX incident_created ON incident (tenant_id, created_at, id);

CREATE TABLE outbox (
    id         bigint      GENERATED ALWAYS AS IDENTITY,
    tenant_id  text        NOT NULL,
    kind       text        NOT NULL,
    payload    jsonb       NOT NULL,
    created_at timestamptz NOT NULL
);
CREATE INDEX outbox_id ON outbox (id);

CREATE TABLE history_event (
    tenant_id        text        NOT NULL,
    instance_id      uuid        NOT NULL,
    instance_version bigint      NOT NULL,
    ordinal          integer     NOT NULL,
    kind             text        NOT NULL,
    element_id       text,
    token_id         uuid,
    at               timestamptz NOT NULL,
    data             jsonb
) PARTITION BY RANGE (at);
CREATE INDEX history_event_instance ON history_event (tenant_id, instance_id, instance_version, ordinal);
CREATE TABLE history_event_default PARTITION OF history_event DEFAULT;

CREATE TABLE idempotency_key (
    tenant_id   text        NOT NULL,
    key         text        NOT NULL,
    instance_id uuid        NOT NULL,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, key)
);
CREATE INDEX idempotency_key_created ON idempotency_key USING brin (created_at);
```

Sütun notları: `process_instance`'ta `status` yoktur (satır yalnızca aktifken var). `user_task.due_at` spec tablosundadır, 1. aşamada hep `NULL` kalır. `job.retries` kalan deneme sayısıdır; `attempts` ertelemelerin sayısıdır (backoff için). `job.locked_*` sütunları index'te değildir (lease alımı HOT update kalsın). `outbox`'ta unique key yoktur: kimlik sütunu zaten tekildir ve dağıtıcı tenant'lar arası `ORDER BY id` tarar.

- [ ] **Step 1: Failing testler** (`SchemaTests : DatabaseTest`, `MigratorTests(PostgresFixture)`)

```csharp
[Fact] public async Task Migrate_creates_every_table() {
    var tables = await QueryAsync<string>("SELECT tablename FROM pg_tables WHERE schemaname = 'public'");
    Assert.Equal(
        ["history_event", "history_event_default", "idempotency_key", "incident", "instance_summary", "instance_summary_default",
         "job", "outbox", "process_definition", "process_instance", "schema_migration", "user_task"],
        tables.Order(StringComparer.Ordinal));
}
[Fact] public async Task Every_data_table_has_a_not_null_tenant_id() { /* information_schema.columns: schema_migration ve *_default dışındaki 9 tablonun hepsinde tenant_id, is_nullable = 'NO' */ }
[Fact] public async Task Every_unique_index_starts_with_tenant_id() { /* pg_index.indisunique olan, schema_migration dışındaki her index'in ilk sütunu tenant_id; en az 7 index bulunur */ }
[Fact] public async Task History_and_summary_are_range_partitioned() { /* pg_partitioned_table.partstrat = 'r': tam olarak history_event ve instance_summary */ }
[Fact] public async Task Job_must_belong_to_an_instance_or_a_definition() { /* kind='Service', instance_id NULL insert → PostgresException SqlState 23514 */ }
[Fact] public async Task Dapper_reads_and_writes_timestamptz_as_utc_DateTimeOffset() {
    Pg.EnsureDapper();
    var written = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(3));
    var read = await ScalarAsync<DateTimeOffset>("SELECT @at::timestamptz", new { at = written });
    Assert.Equal(written, read); Assert.Equal(TimeSpan.Zero, read.Offset);
}

[Fact] public async Task Migrate_twice_applies_nothing_the_second_time() { /* boş veritabanı (migrated: false): ilk çağrı 1, ikinci 0 döner */ }
[Fact] public async Task Concurrent_migrations_apply_each_script_once() { /* boş veritabanında 4 paralel MigrateAsync → dönüşlerin toplamı 1, istisna yok */ }
[Fact] public async Task Changed_script_is_refused() { /* UPDATE schema_migration SET checksum = '\x00' → MigrateAsync InvalidOperationException fırlatır */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests` → FAIL (projeler/tipler yok).
- [ ] **Step 3:** Paket sürümlerini `Directory.Packages.props`'a ekle, projeleri oluştur ve `BpmnEngine.slnx`'e ekle, `Pg`, `SchemaMigrator`, SQL betiği ve test altyapısını yaz.
- [ ] **Step 4:** `dotnet build -warnaserror && dotnet test` → 0 uyarı; Core testleri ve yeni testler PASS.
- [ ] **Step 5:** Commit: `feat(persistence): schema, migration runner and test infrastructure`

---

### Task 3: Tanım deposu

**Files:**
- Create: `src/Engine.Persistence/Definitions/{DefinitionStore,DeployedDefinition,DefinitionLock}.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/DefinitionStoreTests.cs`

**Interfaces:**
- Consumes: `BpmnParser.Parse(string xml) : ParseResult`, `ParseError`, `ProcessDefinition`, `IIdGenerator`, Task 2.
- Produces:
  ```csharp
  namespace Engine.Persistence.Definitions;
  public sealed record DeployedDefinition(Guid Id, string TenantId, string Key, int Version, ProcessDefinition Definition);
  public sealed record DeploymentResult(DeployedDefinition? Definition, bool IsNewVersion, IReadOnlyList<ParseError> Errors) {
      public bool Success => Definition is not null;
  }
  public sealed class DefinitionStore(NpgsqlDataSource dataSource, BpmnParser parser, IIdGenerator ids, TimeProvider time) {
      public Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default);
      public ValueTask<DeployedDefinition?> GetAsync(string tenantId, Guid definitionId, CancellationToken ct = default);   // önbellekli
      public Task<DeployedDefinition?> GetLatestAsync(string tenantId, string key, CancellationToken ct = default);          // her çağrıda DB'ye sorar
  }
  internal static class DefinitionLock {
      // Parametreler: $1 = tenant, $2 = key. Deploy özel, timer-start ateşlemesi (Task 8) paylaşımlı alır.
      public const string Exclusive = "SELECT pg_advisory_xact_lock(hashtextextended('def:' || $1 || chr(31) || $2, 0))";
      public const string Shared    = "SELECT pg_advisory_xact_lock_shared(hashtextextended('def:' || $1 || chr(31) || $2, 0))";
  }
  ```

**Kurallar:**
- `DeployAsync`: parse et; hata varsa `Definition = null` ve hata listesiyle dön, hiçbir şey yazma. `hash` = XML metninin UTF-8 baytlarının SHA-256'sı (32 bayt). Tek transaction: `DefinitionLock.Exclusive` → o key'in son sürümünü oku → hash aynıysa onu dön (`IsNewVersion = false`) → değilse `version = son + 1` (ilk: 1), yeni `id` ile ekle. Hash yalnızca **son** sürümle karşılaştırılır (eski bir XML'e dönmek yeni sürüm açar).
- `GetAsync`: `(tenantId, definitionId)` anahtarlı `ConcurrentDictionary<…, Lazy<Task<DeployedDefinition?>>>`; tanımlar değişmez olduğu için süresiz tutulur. Aynı tanım eşzamanlı isteklerde bir kez parse edilir; bulunamayan ya da hata veren sonuç önbelleğe alınmaz. Saklanan XML artık parse edilemiyorsa hataları listeleyen `InvalidOperationException`.
- `GetLatestAsync`: `SELECT id FROM process_definition WHERE tenant_id = @t AND key = @k ORDER BY version DESC LIMIT 1`, sonra `GetAsync`. "Son sürüm" önbelleğe alınmaz (başka düğümün deploy'u hemen görünür).

- [ ] **Step 1: Failing testler** (`const string T = "t1"`; `Store` = `NewStore()` = `new DefinitionStore(Db, new BpmnParser(new ExpressionCompiler()), new GuidV7IdGenerator(time), time)`; `Xml(string name = "A")` = `BpmnXml.Wrap(startEvent s → endEvent e)` üzerinde `<process id="p" name="{name}">`; ad değişince hash değişir)

```csharp
[Fact] public async Task First_deploy_creates_version_1() {
    var r = await Store.DeployAsync(T, Xml(), Ct);
    Assert.True(r.Success); Assert.True(r.IsNewVersion);
    Assert.Equal(("p", 1), (r.Definition!.Key, r.Definition.Version));
    Assert.Equal(32, await ScalarAsync<int>("SELECT length(hash) FROM process_definition"));
}
[Fact] public async Task Same_xml_again_returns_the_same_version() { /* ikinci sonuç: IsNewVersion false, aynı Id; satır sayısı 1 */ }
[Fact] public async Task Changed_xml_creates_version_2() { /* Xml("A"), Xml("B") → Version 2, satır sayısı 2 */ }
[Fact] public async Task Reverting_to_older_xml_creates_version_3() { /* A, B, A → Version 3 */ }
[Fact] public async Task Invalid_xml_is_rejected_and_nothing_is_stored() { /* scriptTask içeren gövde → Success false, Errors'ta UnsupportedElement; satır sayısı 0 */ }
[Fact] public async Task Tenants_version_independently() { /* t1: A, B → v2; t2: A → v1; GetAsync("t2", t1'in id'si) → null */ }
[Fact] public async Task Concurrent_deploys_of_the_same_xml_create_one_version() { /* 8 paralel DeployAsync(Xml()) → satır sayısı 1; tam bir sonuçta IsNewVersion true */ }
[Fact] public async Task Concurrent_deploys_of_different_xml_get_consecutive_versions() { /* Xml("n0")…Xml("n7") paralel → sürümler {1..8} */ }
[Fact] public async Task GetAsync_parses_once_and_caches() { /* Assert.Same(a.Definition, b.Definition); ikinci bir DefinitionStore aynı id için eşit Key/Version döner */ }
[Fact] public async Task GetLatestAsync_sees_a_version_deployed_by_another_store() { /* storeA.GetLatest → 1; storeB.Deploy(Xml("B")); storeA.GetLatest → 2 */ }
[Fact] public async Task Unknown_key_or_id_returns_null() { /* GetLatestAsync(T, "yok") ve GetAsync(T, Guid.NewGuid()) → null */ }
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~DefinitionStoreTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(persistence): definition store with hash dedup, versioning and cache`

---

### Task 4: Instance deposu — optimistic locking ve özet tablo

**Files:**
- Create: `src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`
- Create: `tests/Engine.Integration.Tests/Infrastructure/{Processes,CoreRun}.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/InstanceStoreTests.cs`

**Interfaces:**
- Consumes: `InstanceState`, `InstanceStatus`, `EngineEffect`, `InstanceEnded(InstanceStatus FinalStatus, DateTimeOffset At)`, `InstanceStateSerializer`.
- Produces:
  ```csharp
  namespace Engine.Persistence.Instances;
  public sealed record StoredInstance(Guid InstanceId, Guid DefinitionId, long Version, byte[] StateJson);
  public enum InstanceTargetKind { Instance, UserTask, Incident }
  public readonly record struct InstanceTarget(InstanceTargetKind Kind, Guid Id) {
      public static InstanceTarget Instance(Guid instanceId);  public static InstanceTarget UserTask(Guid taskId);  public static InstanceTarget Incident(Guid incidentId);
  }
  public sealed record InstanceView(Guid Id, Guid DefinitionId, string? BusinessKey, InstanceStatus Status, DateTimeOffset StartedAt, DateTimeOffset? EndedAt);
  public sealed record InstanceCommit {
      public required string TenantId { get; init; }
      public required Guid InstanceId { get; init; }
      public required Guid DefinitionId { get; init; }
      public required long ExpectedVersion { get; init; }          // 0: instance henüz yok
      public required InstanceState State { get; init; }            // komutun sonucu; salt okunur
      public required ReadOnlyMemory<byte> StateJson { get; init; } // Serialize(State); State.Status != Active ise kullanılmaz
      public required IReadOnlyList<EngineEffect> Effects { get; init; }
      public required DateTimeOffset Now { get; init; }
      public Guid? ConsumedJobId { get; init; }                     // Task 5
      public string? IdempotencyKey { get; init; }                  // Task 5
  }
  public enum CommitOutcome { Committed, Conflict, DuplicateKey, JobGone }   // DuplicateKey: Task 5, JobGone: Task 8
  public interface IInstanceStore {
      Task<StoredInstance?> LoadAsync(string tenantId, InstanceTarget target, CancellationToken ct = default);
      Task<InstanceView?> FindAsync(string tenantId, Guid instanceId, CancellationToken ct = default);   // aktifse process_instance, bittiyse instance_summary
      Task<CommitOutcome> CommitAsync(InstanceCommit commit, CancellationToken ct = default);
  }
  public sealed class PostgresInstanceStore(NpgsqlDataSource dataSource) : IInstanceStore;
  ```
- Produces (test):
  ```csharp
  public static class Processes {     // BpmnXml.Wrap'e verilecek gövdeler
      public const string StraightThrough = """<startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/><endEvent id="e"/>""";
      public const string UserTask = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/>
          <userTask id="t" ext:assignee="${initiator}" ext:candidateGroups="hr,it" ext:formKey="leave-form"/>
          <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>""";
      public const string TwoTasks = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t1"/><userTask id="t1"/>
          <sequenceFlow id="f2" sourceRef="t1" targetRef="t2"/><userTask id="t2"/>
          <sequenceFlow id="f3" sourceRef="t2" targetRef="e"/><endEvent id="e"/>""";
      public const string Timer = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="wait"/>
          <intermediateCatchEvent id="wait"><timerEventDefinition><timeDuration>PT5M</timeDuration></timerEventDefinition></intermediateCatchEvent>
          <sequenceFlow id="f2" sourceRef="wait" targetRef="e"/><endEvent id="e"/>""";
      public const string TwoBranches = """
          <startEvent id="s"/><sequenceFlow id="f0" sourceRef="s" targetRef="fork"/><parallelGateway id="fork"/>
          <sequenceFlow id="fa" sourceRef="fork" targetRef="a"/><userTask id="a"/><sequenceFlow id="fa2" sourceRef="a" targetRef="a2"/><userTask id="a2"/>
          <sequenceFlow id="fa3" sourceRef="a2" targetRef="ea"/><endEvent id="ea"/>
          <sequenceFlow id="fb" sourceRef="fork" targetRef="b"/><userTask id="b"/><sequenceFlow id="fb2" sourceRef="b" targetRef="b2"/><userTask id="b2"/>
          <sequenceFlow id="fb3" sourceRef="b2" targetRef="eb"/><endEvent id="eb"/>""";
      public const string NoMatch = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="x"/><exclusiveGateway id="x"/>
          <sequenceFlow id="f2" sourceRef="x" targetRef="high"><conditionExpression>${amount > 1000}</conditionExpression></sequenceFlow>
          <userTask id="high"/><sequenceFlow id="f3" sourceRef="high" targetRef="e"/><endEvent id="e"/>""";
      public const string BoundaryTask = """
          <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="t"/><userTask id="t"/>
          <boundaryEvent id="b" attachedToRef="t"><timerEventDefinition><timeDuration>PT1H</timeDuration></timerEventDefinition></boundaryEvent>
          <sequenceFlow id="f2" sourceRef="t" targetRef="e"/><endEvent id="e"/>
          <sequenceFlow id="f3" sourceRef="b" targetRef="escalate"/><userTask id="escalate"/>
          <sequenceFlow id="f4" sourceRef="escalate" targetRef="e2"/><endEvent id="e2"/>""";
      public static string ServiceThenTask(int retries = 3, string type = "send-email");   // s → svc (serviceTask, ext:type, ext:retries) → after (userTask) → e
      public static string Parallel(int branches);                                         // s → fork → a1…aN (userTask) → join → after (userTask) → e
      public static string TimerStart(string timerXml);   // <startEvent id="ts"><timerEventDefinition>{timerXml}</timerEventDefinition></startEvent> → t (userTask) → e
  }
  public sealed class CoreRun {      // veritabanı olmadan çekirdek koşusu; depo testlerine ExecutionResult ve InstanceCommit üretir
      public static CoreRun Parse(string processBody, string processId = "p");
      public ProcessDefinition Definition { get; }  public FakeTimeProvider Time { get; }   // 2026-01-01T00:00:00Z'de başlar
      public ExecutionResult Start(Guid instanceId, JsonObject? vars = null, string? businessKey = null);
      public ExecutionResult Execute(InstanceState state, EngineCommand command);
      public InstanceCommit Commit(string tenantId, Guid definitionId, long expectedVersion, ExecutionResult result);   // StateJson = Serialize(result.State), Now = Time.GetUtcNow()
  }
  ```

**Kurallar:**
- `LoadAsync` kilit almaz. `Instance`: PK ile okur; `UserTask` / `Incident`: ilgili tablodan `instance_id` üzerinden `process_instance`'a join'ler (tek sorgu). `state` UTF-8 `byte[]` olarak okunur (`GetFieldValue<byte[]>`; Npgsql sürümü jsonb'yi bayt olarak vermiyorsa `state::text` okunup UTF-8'e çevrilir).
- `CommitAsync` açık bir transaction'da tek `NpgsqlBatch` çalıştırır. Batch'in **ilk komutu durum komutudur** ve tam 1 satır etkilemelidir; değilse `ROLLBACK` + `Conflict`:

  | `ExpectedVersion` | `State.Status` | Durum komutu |
  |---|---|---|
  | 0 | Active | `INSERT INTO process_instance (tenant_id, id, definition_id, business_key, state, version, started_at) VALUES (…, 1, Now)` |
  | 0 | bitti | `INSERT INTO instance_summary (…, status, started_at, ended_at) VALUES (…, Now, ended)` |
  | v > 0 | Active | `UPDATE process_instance SET state = $s, version = version + 1 WHERE tenant_id = $t AND id = $id AND version = $v` |
  | v > 0 | bitti | `WITH gone AS (DELETE FROM process_instance WHERE tenant_id = $t AND id = $id AND version = $v RETURNING definition_id, business_key, started_at) INSERT INTO instance_summary (…) SELECT … FROM gone` |

  `ended` = efektlerdeki `InstanceEnded.At`; `status` = `State.Status.ToString()`. Yeni sürüm = `ExpectedVersion + 1`. Bu görevde diğer efektler yazılmaz (Task 5).
- `state` jsonb parametresi UTF-8 baytlardan yazılır (`NpgsqlDbType.Jsonb`).

- [ ] **Step 1: Failing testler** (`const string T = "t1"`, `DefId` = sabit bir Guid)

```csharp
[Fact] public async Task New_active_instance_is_inserted_with_version_1() {
    var run = CoreRun.Parse(Processes.UserTask); var id = Guid.NewGuid();
    var result = run.Start(id, new() { ["initiator"] = "ali" }, businessKey: "bk-1");
    Assert.Equal(CommitOutcome.Committed, await Store.CommitAsync(run.Commit(T, DefId, 0, result), Ct));
    var stored = await Store.LoadAsync(T, InstanceTarget.Instance(id), Ct);
    Assert.Equal((id, DefId, 1L), (stored!.InstanceId, stored.DefinitionId, stored.Version));
    Assert.True(JsonNode.DeepEquals(
        JsonNode.Parse(InstanceStateSerializer.Serialize(result.State)),
        JsonNode.Parse(InstanceStateSerializer.Serialize(InstanceStateSerializer.Deserialize(stored.StateJson)))));
}
[Fact] public async Task Update_with_matching_version_increments_it() { /* TwoTasks: start (v1), CompleteUserTask(t1) sonucu ExpectedVersion 1 ile → Committed; Load → Version 2 */ }
[Fact] public async Task Update_with_stale_version_is_a_conflict_and_changes_nothing() {
    /* aynı v1 durumundan iki farklı sonuç (SetVariables {a:1} ve {a:2}), ikisi de ExpectedVersion 1:
       ilki Committed, ikincisi Conflict; Load → Version 2, variables.a == 1 */
}
[Fact] public async Task Ending_moves_the_row_to_the_summary() {
    /* UserTask: start (Now = T0) → Time.Advance(1h) → complete sonucu (Completed), ExpectedVersion 1 → Committed;
       process_instance satır sayısı 0; FindAsync → Status Completed, BusinessKey "bk-1", StartedAt T0, EndedAt T0+1h */
}
[Fact] public async Task Ending_with_stale_version_is_a_conflict_and_writes_no_summary() { /* ExpectedVersion 7 → Conflict; process_instance 1 satır, instance_summary 0 satır */ }
[Fact] public async Task Instance_that_ends_in_its_first_command_goes_straight_to_the_summary() { /* StraightThrough, ExpectedVersion 0 → process_instance 0 satır; FindAsync → Completed, StartedAt == EndedAt == T0 */ }
[Fact] public async Task FindAsync_returns_an_active_instance_without_EndedAt() { /* Status Active, EndedAt null; bilinmeyen id → null */ }
[Fact] public async Task Stores_are_tenant_scoped() { /* T'de saklanan instance: LoadAsync("t2", …) ve FindAsync("t2", …) → null */ }
[Fact] public async Task Second_insert_of_the_same_instance_fails() { /* aynı id ile ikinci ExpectedVersion 0 commit'i → PostgresException, SqlState "23505" */ }
[Fact] public async Task Variables_survive_jsonb() {
    /* start vars: JsonNode.Parse("""{"amount":1.10,"big":20000.50,"s":"ü\"\\","n":null,"nested":{"z":1,"a":[1,2]}}""")
       Load + Deserialize → Variables["amount"]!.ToJsonString() == "1.10", ["big"] == "20000.50", ["s"].GetValue<string>() == "ü\"\\",
       ["n"] null ve anahtar mevcut, nested.a == [1,2] */
}
[Fact] public async Task Ending_in_a_month_without_partition_still_commits() {      // Review Focus 5
    /* run.Time 2031-05-10'a alınır; StraightThrough commit'i → Committed;
       SELECT tableoid::regclass::text FROM instance_summary → "instance_summary_default" */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~InstanceStoreTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(persistence): instance store with optimistic locking and summary`

---

### Task 5: Efekt uygulayıcı

**Files:**
- Create: `src/Engine.Persistence/Instances/EffectBatchWriter.cs`, `src/Engine.Persistence/Outbox/HistoryPayload.cs`
- Modify: `src/Engine.Persistence/Instances/IInstanceStore.cs` (iki yeni metot), `src/Engine.Persistence/Instances/PostgresInstanceStore.cs`
- Test: `tests/Engine.Integration.Tests/Persistence/{EffectApplierTests,HistoryPayloadTests}.cs`

**Interfaces:**
- Consumes: Task 4; `UserTaskCreated`, `UserTaskCompleted`, `UserTaskCancelled`, `JobScheduled`, `JobCancelled`, `IncidentRaised`, `IncidentResolved`, `HistoryRecorded(HistoryKind Kind, string? ElementId, Guid? TokenId, DateTimeOffset At, JsonObject? Data)`, `InstanceEnded`.
- Produces:
  ```csharp
  // IInstanceStore'a eklenir:
  Task ConsumeJobAsync(string tenantId, Guid jobId, CancellationToken ct = default);                 // durum değişmeden job satırını siler (CONTRACT 5)
  Task<Guid?> FindAppliedKeyAsync(string tenantId, string idempotencyKey, CancellationToken ct = default);   // anahtarın uygulandığı instance

  namespace Engine.Persistence.Instances;
  internal static class EffectBatchWriter { public static void Append(NpgsqlBatch batch, InstanceCommit commit, long newVersion); }

  namespace Engine.Persistence.Outbox;
  public sealed record HistoryEntry(Guid InstanceId, long InstanceVersion, int Ordinal, string Kind, string? ElementId, Guid? TokenId, DateTimeOffset At, string? DataJson);
  public static class HistoryPayload {
      public const string OutboxKind = "history";
      public static byte[]? Write(Guid instanceId, long version, IReadOnlyList<EngineEffect> effects, DateTimeOffset now);   // null: yazılacak olay yok
      public static IReadOnlyList<HistoryEntry> Read(ReadOnlySpan<byte> utf8);   // bozuk içerik → JsonException ya da FormatException
  }
  ```

**Kurallar:**
- `CommitAsync` batch'i şu sırayla kurar: (1) durum komutu (Task 4), (2) efektler **listedeki sırayla**, (3) history varsa bir `outbox` satırı, (4) `ConsumedJobId` varsa job silme, (5) `IdempotencyKey` varsa anahtar ekleme. Batch'ten sonra ilk komutun etkilediği satır 1 değilse `ROLLBACK` + `Conflict`. `idempotency_key_pkey` üzerinde `23505` → `ROLLBACK` + `DuplicateKey`.
- Efekt → komut:

  | Efekt | Komut |
  |---|---|
  | `UserTaskCreated` | `INSERT INTO user_task (tenant_id, id, instance_id, element_id, assignee, candidate_groups, form_key, created_at)` |
  | `UserTaskCompleted`, `UserTaskCancelled` | `DELETE FROM user_task WHERE tenant_id = $1 AND id = $2` |
  | `JobScheduled` | `INSERT INTO job (tenant_id, id, kind, instance_id, element_id, handler_type, due_at, retries)` — `kind` = `Kind.ToString()` |
  | `JobCancelled` | `DELETE FROM job WHERE tenant_id = $1 AND id = $2` |
  | `IncidentRaised` | `INSERT INTO incident (tenant_id, id, instance_id, element_id, job_id, code, message, created_at)` — `created_at` = `commit.Now` |
  | `IncidentResolved` | `DELETE FROM incident WHERE tenant_id = $1 AND id = $2` |
  | `HistoryRecorded`, `InstanceEnded` | komut yok (history payload'a / durum komutuna girer) |
  | başka her tür | `NotSupportedException` (çekirdeğe eklenen yeni bir efekt sessizce düşmez) |

- History payload (tek outbox satırı, `kind = 'history'`, `created_at = commit.Now`); `null` alanlar yazılmaz, `ordinal` dizideki sıradır:
  ```json
  {"instanceId":"<guid>","version":2,"events":[{"kind":"ElementCompleted","elementId":"t","tokenId":"<guid>","at":"2026-01-01T00:00:00.0000000+00:00","data":{}}]}
  ```
  Olay üreten efektler, efekt sırasıyla: `HistoryRecorded` (kind = `Kind.ToString()`, alanları aynen) ve runtime'ın eklediği dört kayıt — yoksa görevi kimin tamamladığı ve incident'in metni hiçbir yerde kalmaz:

  | Efekt | `kind` | `elementId` / `tokenId` | `at` | `data` |
  |---|---|---|---|---|
  | `UserTaskCreated` | `UserTaskCreated` | `ElementId` / `TokenId` | `CreatedAt` | `{taskId, assignee, candidateGroups, formKey}` |
  | `UserTaskCompleted` | `UserTaskCompleted` | yok | `now` | `{taskId, completedBy}` |
  | `IncidentRaised` | `IncidentRaised` | `ElementId` / yok | `now` | `{incidentId, code, message, jobId}` |
  | `IncidentResolved` | `IncidentResolved` | yok | `now` | `{incidentId}` |

- Her `DateTimeOffset` parametresi `Pg.Utc(…)` ile gönderilir.

- [ ] **Step 1: Failing testler**

```csharp
[Fact] public async Task User_task_effects_create_and_delete_the_row() {
    /* UserTask: start(initiator=ali) commit → user_task 1 satır: element_id "t", assignee "ali", candidate_groups {hr,it},
       form_key "leave-form", instance_id, created_at T0. Complete commit → 0 satır */
}
[Fact] public async Task Jobs_become_job_rows() {
    /* ServiceThenTask(): start → job: kind 'Service', handler_type 'send-email', retries 3, attempts 0, due_at T0, locked_by NULL, definition_id NULL.
       Timer: start → job: kind 'Timer', due_at T0+5m, retries 0, handler_type NULL */
}
[Fact] public async Task Effects_are_applied_in_list_order() {
    /* elle kurulmuş efekt listesi [JobScheduled(j), JobCancelled(j), JobScheduled(k)] (geçerli bir v1 durumuyla, ExpectedVersion 1)
       → job tablosunda yalnızca k */
}
[Fact] public async Task Timer_due_date_with_offset_is_stored_as_the_same_instant() {       // Review Focus 2
    /* Timer gövdesinde <timeDate>2026-12-01T09:00:00+03:00</timeDate>: start commit → Committed;
       job.due_at == 2026-12-01T06:00:00Z */
}
[Fact] public async Task Incident_effects_create_and_delete_the_row() {
    /* NoMatch: start(amount=5) → incident: code "NoMatchingCondition", element_id "x", job_id NULL, created_at T0.
       SetVariables(amount=2000) commit, RetryIncident commit → incident 0 satır, user_task'ta "high" */
}
[Fact] public async Task History_goes_to_one_outbox_row_per_command() {
    /* UserTask start → outbox 1 satır, kind 'history'; HistoryPayload.Read(payload):
       InstanceVersion hepsi 1, Ordinal 0..4, Kind == [InstanceStarted, ElementActivated, ElementCompleted, ElementActivated, UserTaskCreated] */
}
[Fact] public async Task Conflict_rolls_back_every_effect() { /* TwoTasks: complete(t1) sonucu ExpectedVersion 9 ile → Conflict; user_task hâlâ yalnızca t1; outbox satır sayısı değişmez */ }
[Fact] public async Task Consumed_job_is_deleted_with_the_commit_and_kept_on_conflict() {
    /* ServiceThenTask: CompleteJob sonucu + ConsumedJobId, ExpectedVersion 9 → Conflict, job satırı duruyor;
       ExpectedVersion 1 → Committed, job 0 satır, user_task "after" */
}
[Fact] public async Task ConsumeJobAsync_deletes_only_that_tenants_job() { /* aynı id ile t1 ve t2'de job satırı (SQL ile); ConsumeJobAsync("t1", id) → t2'ninki durur */ }
[Fact] public async Task Idempotency_key_is_stored_with_the_commit() {
    /* instance A commit'i IdempotencyKey "k1" → Committed; FindAppliedKeyAsync(T, "k1") == A.
       instance B (ExpectedVersion 0) aynı anahtarla → DuplicateKey; B için process_instance / user_task / outbox satırı yok.
       "t2"de aynı anahtar → Committed */
}
[Fact] public async Task Load_by_task_and_by_incident_find_the_instance() { /* UserTask(taskId) ve Incident(incidentId) hedefleri doğru InstanceId/Version döner; bilinmeyen id ve başka tenant → null */ }
[Fact] public async Task Cancel_leaves_no_rows_behind() { /* BoundaryTask: start (1 task + 1 timer job) → CancelInstance commit → user_task 0, job 0; FindAsync → Cancelled */ }
[Fact] public async Task Unknown_effect_type_is_refused() { /* sealed record Alien : EngineEffect içeren commit → NotSupportedException; hiçbir satır yazılmaz */ }

// HistoryPayloadTests
[Fact] public void Payload_round_trips() { /* Write → Read: aynı sıra, Ordinal 0..n-1, Kind/ElementId/TokenId/At eşit; UserTaskCompleted kaydının DataJson'ında taskId ve completedBy */ }
[Fact] public void Effects_without_history_give_no_payload() => Assert.Null(HistoryPayload.Write(Guid.NewGuid(), 2, [new JobCancelled(Guid.NewGuid())], default));
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~EffectApplierTests|FullyQualifiedName~HistoryPayloadTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre ve Task 4 testleri → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(persistence): apply effects, history outbox row and idempotency key in the state transaction`

---

### Task 6: Komut işleyici

**Files:**
- Create: `src/Engine.Runtime/Engine.Runtime.csproj`, `src/Engine.Runtime/{EngineException,IProcessEngine,ProcessEngine}.cs`
- Create: `src/Engine.Runtime/Commands/{CommandProcessor,CommandRequest,CommandProcessorOptions,StorableText}.cs`
- Create: `src/Engine.Runtime/Hosting/{EngineOptions,EngineServiceCollectionExtensions}.cs`
- Create: `tests/Engine.Integration.Tests/Infrastructure/{RuntimeHarness,InterceptingInstanceStore}.cs`
- Modify: `Directory.Packages.props`, `BpmnEngine.slnx`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj` (Runtime referansı)
- Test: `tests/Engine.Integration.Tests/Runtime/{CommandProcessorTests,IdempotencyTests,StateLimitTests}.cs`

**Interfaces:**
- Consumes: `ProcessExecutor.Execute(ProcessDefinition definition, InstanceState? state, EngineCommand command) : ExecutionResult`; `ExecutionResult.Changed`; `ExecutionException.Code`; `ExecutionErrorCode.{InstanceNotActive, TaskNotFound, IncidentNotFound, InvalidVariables}`; komut kayıtları (`StartInstance(Guid InstanceId, string? BusinessKey, JsonObject? Variables, string? StartEventId = null)`, `CompleteUserTask(Guid TaskId, JsonObject? Variables, string CompletedBy)`, `CompleteJob`, `FailJob`, `FireTimer`, `RetryIncident`, `SetVariables`, `CancelInstance`); `InstanceStateSerializer`; Task 3–5.
- Produces:
  ```csharp
  namespace Engine.Runtime;
  public enum EngineErrorCode { DefinitionNotFound, InstanceNotFound, StateTooLarge, TooManyConflicts, InvalidInput }
  public sealed class EngineException(EngineErrorCode code, string message, Exception? innerException = null) : Exception(message, innerException) {
      public EngineErrorCode Code { get; } = code;
  }
  public enum CommandStatus { Applied, Unchanged, Duplicate }
  public sealed record CommandResult(Guid InstanceId, CommandStatus Status);
  public interface IProcessEngine {
      Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default);
      Task<CommandResult> StartAsync(string tenantId, string definitionKey, JsonObject? variables = null, string? businessKey = null,
                                     string? idempotencyKey = null, CancellationToken ct = default);
      Task<CommandResult> CompleteUserTaskAsync(string tenantId, Guid taskId, JsonObject? variables, string completedBy,
                                                string? idempotencyKey = null, CancellationToken ct = default);
  }
  public sealed class ProcessEngine(DefinitionStore definitions, CommandProcessor commands, IIdGenerator ids) : IProcessEngine;

  namespace Engine.Runtime.Commands;
  public sealed record CommandRequest(string TenantId, InstanceTarget Target, EngineCommand Command) {
      public string? IdempotencyKey { get; init; }
      public Guid? ConsumedJobId { get; init; }       // CompleteJob / FailJob / FireTimer'ın job'ı
  }
  public sealed class CommandProcessorOptions {
      public const int MaxIdempotencyKeyLength = 128;
      public int MaxStateBytes { get; set; } = 262_144;
      public int MaxConflictRetries { get; set; } = 10;
      public TimeSpan ConflictBackoffBase { get; set; } = TimeSpan.FromMilliseconds(5);
      public TimeSpan ConflictBackoffMax { get; set; } = TimeSpan.FromMilliseconds(200);
  }
  public sealed class CommandProcessor(IInstanceStore instances, DefinitionStore definitions, ProcessExecutor executor,
                                       TimeProvider time, IOptions<CommandProcessorOptions> options) {
      public Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken ct = default);
      public InstanceCommit PrepareStart(DeployedDefinition definition, StartInstance command, string? idempotencyKey = null);   // IO yok: Execute + denetimler
      public Task<CommandResult> StartAsync(DeployedDefinition definition, StartInstance command, string? idempotencyKey = null, CancellationToken ct = default);
  }
  internal static class StorableText {
      public static bool IsStorable(string text);                 // U+0000 yok ve UTF-16 iyi biçimli (eşsiz surrogate yok)
      public static string Sanitize(string text);                 // saklanamayan her karakter U+FFFD olur
      public static void EnsureVariables(JsonObject? variables);  // ad ya da metin değeri saklanamıyorsa ExecutionException(InvalidVariables), mesajda JSON yolu
  }

  namespace Engine.Runtime.Hosting;
  public sealed class EngineOptions { public string ConnectionString { get; set; } = ""; public bool MigrateOnStartup { get; set; } = true; }
  public static class EngineServiceCollectionExtensions {
      public static IServiceCollection AddEngineRuntime(this IServiceCollection services, Action<EngineOptions>? configure = null);
  }
  ```
- Produces (test):
  ```csharp
  public sealed class RuntimeHarness : IAsyncDisposable {
      public const string Tenant = "t1";
      public static readonly DateTimeOffset StartTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
      public static Task<RuntimeHarness> CreateAsync(PostgresFixture fixture, Action<IServiceCollection>? configure = null,
                                                     bool realTime = false, TestDatabase? database = null);
      public TestDatabase Database { get; }  public NpgsqlDataSource Db { get; }  public IServiceProvider Services { get; }
      public FakeTimeProvider Time { get; }                        // realTime ise InvalidOperationException
      public IProcessEngine Engine { get; }  public CommandProcessor Commands { get; }  public InterceptingInstanceStore Store { get; }
      public Task<DeployedDefinition> DeployAsync(string processBody, string processId = "p");   // başarısızsa hataları listeleyip fırlatır
      public Task<DeployedDefinition> DeployFixtureAsync(string file);
      public Task<Guid> StartAsync(string key = "p", JsonObject? vars = null, string? businessKey = null);
      public Task<CommandResult> CompleteTaskAsync(Guid instanceId, string elementId, JsonObject? vars = null, string by = "user");
      public Task<IReadOnlyList<TaskRow>> TasksAsync(Guid? instanceId = null);            // element_id sıralı
      public Task<IReadOnlyList<JobRow>> JobsAsync(Guid? instanceId = null);              // due_at sıralı
      public Task<IReadOnlyList<IncidentRow>> IncidentsAsync(Guid? instanceId = null);
      public Task<long?> VersionAsync(Guid instanceId);   public Task<InstanceState?> StateAsync(Guid instanceId);   public Task<InstanceView?> FindAsync(Guid instanceId);
      public Task<T> ScalarAsync<T>(string sql, object? args = null);
  }
  public sealed record TaskRow(Guid Id, Guid InstanceId, string ElementId, string? Assignee, string[] CandidateGroups, string? FormKey, DateTimeOffset CreatedAt);
  public sealed record JobRow(Guid Id, string Kind, Guid? InstanceId, Guid? DefinitionId, string ElementId, string? HandlerType,
                              DateTimeOffset DueAt, int Retries, int Attempts, string? LockedBy, DateTimeOffset? LockedUntil);
  public sealed record IncidentRow(Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message);
  public sealed class InterceptingInstanceStore(IInstanceStore inner) : IInstanceStore {
      public Func<InstanceCommit, Task<CommitOutcome?>>? BeforeCommit { get; set; }   // null dönerse inner çağrılır; değer dönerse o sonuçtur
      public int CommitCalls { get; }
  }
  ```
  Harness servisleri `AddEngineRuntime` ile kurar; önce test veritabanının `NpgsqlDataSource`'unu, `FakeTimeProvider`'ı (`realTime` değilse) ve `InterceptingInstanceStore`'u kaydeder; `realTime` değilse `ConflictBackoffBase = TimeSpan.Zero` yapar (sahte saatte `Task.Delay` bitmez). Hosted service'leri kendiliğinden başlatmaz. Yardımcı metotları iptal belirteci olarak `TestContext.Current.CancellationToken` geçirir.

**Kurallar:**
- `Engine.Runtime.csproj`: Core, Expressions, Persistence referansları; `Microsoft.Extensions.Hosting.Abstractions`, `Microsoft.Extensions.Options`. `AddEngineRuntime` her şeyi `TryAdd*` ile singleton kaydeder (testler ve host önceden kendi kaydını koyabilsin): `NpgsqlDataSource` (`EngineOptions.ConnectionString`'ten), `TimeProvider.System`, `IIdGenerator` → `GuidV7IdGenerator`, `IExpressionCompiler` → `ExpressionCompiler`, `BpmnParser`, `ProcessExecutor`, `DefinitionStore`, `IInstanceStore` → `PostgresInstanceStore`, `CommandProcessor`, `IProcessEngine` → `ProcessEngine`.
- **`ExecuteAsync` algoritması** (deneme = 1'den başlar):
  1. Girdi denetimi: `TenantId` boş, anahtar `MaxIdempotencyKeyLength`'ten uzun ya da saklanamaz → `EngineException(InvalidInput)`.
  2. `LoadAsync`. Satır yoksa "eksik satır" kuralı (aşağıda).
  3. Tanımı `definitions.GetAsync(tenant, stored.DefinitionId)` ile al (CONTRACT 1), durumu `Deserialize` et, `Execute` et. `ExecutionException` fırlarsa: anahtar verilmiş ve `FindAppliedKeyAsync` bir instance buluyorsa `Duplicate` dön; yoksa istisna yukarı çıkar.
  4. `!result.Changed`: `ConsumedJobId` varsa `ConsumeJobAsync` (CONTRACT 5); `Unchanged` dön.
  5. `StorableText.EnsureVariables(komutun değişkenleri)` (Execute'tan sonra: çekirdek yinelenen anahtarları zaten elemiştir).
  6. Durum hâlâ `Active` ise `Serialize` et ve boyut kuralını uygula.
  7. `CommitAsync(ExpectedVersion = stored.Version, …)`: `Committed` → `Applied`; `DuplicateKey` → `Duplicate`; `Conflict` → deneme `MaxConflictRetries`'i aştıysa `EngineException(TooManyConflicts)`, değilse `Random.Shared.NextDouble() × min(ConflictBackoffMax, ConflictBackoffBase × 2^(deneme−1))` kadar `Task.Delay(…, time, ct)` (süre sıfırsa bekleme yok) ve 2. adımdan **baştan** (CONTRACT 3: önceki koşunun sonucu atılır).
- **Eksik satır kuralı** (Review Focus 3): anahtar verilmiş ve uygulanmışsa `Duplicate`. Değilse hedefe göre — `UserTask` → `ExecutionException(TaskNotFound)`; `Incident` → `ExecutionException(IncidentNotFound)`; `Instance` ve `ConsumedJobId` var → `ConsumeJobAsync` + `Unchanged`; `Instance`, kullanıcı komutu → `FindAsync` bir özet buluyorsa `ExecutionException(InstanceNotActive)`, bulmuyorsa `EngineException(InstanceNotFound)`.
- **Boyut kuralı:** Değişken getiren komutlar (`StartInstance`, `CompleteUserTask`, `CompleteJob`, `SetVariables`): yeni durum `MaxStateBytes`'ı aşıyor **ve** eski durumun `Serialize` boyutundan büyükse (`StartInstance`'ta eski boyut 0) `EngineException(StateTooLarge)`; hiçbir şey yazılmaz. Değişken getirmeyen komutlar (`FailJob`, `FireTimer`, `RetryIncident`, `CancelInstance`) boyut yüzünden asla reddedilmez — yoksa timer ve başarısız job zehirlenir. Aşılmış bir durumu küçülten komut kabul edilir.
- `PrepareStart`: `Execute(definition.Definition, null, command)`, `EnsureVariables`, `BusinessKey` saklanamazsa `InvalidInput`, boyut kuralı; `ExpectedVersion = 0`. `StartAsync` = `PrepareStart` + `CommitAsync`; `DuplicateKey` → `FindAppliedKeyAsync`'in döndürdüğü instance ile `Duplicate`.
- `ProcessEngine.StartAsync`: `GetLatestAsync` yoksa `EngineException(DefinitionNotFound)`; `new StartInstance(ids.NewId(), businessKey, variables)`. `CompleteUserTaskAsync`: `completedBy` saklanamazsa `InvalidInput`; hedef `InstanceTarget.UserTask(taskId)`.
- `ExecutionResult.State` hiçbir yerde değiştirilmez (CONTRACT 4). `JsonException` (bilinmeyen şema sürümü / üye) yakalanmaz, hiçbir şey yazılmaz (CONTRACT 8).

- [ ] **Step 1: Failing testler**

```csharp
// CommandProcessorTests(PostgresFixture fixture); Ct = TestContext.Current.CancellationToken
[Fact] public async Task Start_and_complete_run_a_process_to_its_end() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.UserTask);
    var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
    var task = Assert.Single(await h.TasksAsync(id));
    Assert.Equal("ali", task.Assignee);
    Assert.Equal(1, await h.VersionAsync(id));
    var result = await h.Engine.CompleteUserTaskAsync(RuntimeHarness.Tenant, task.Id, new() { ["approved"] = true }, "ali", ct: Ct);
    Assert.Equal(new CommandResult(id, CommandStatus.Applied), result);
    Assert.Null(await h.VersionAsync(id));
    Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
    Assert.Empty(await h.TasksAsync(id));
}
[Fact] public async Task Start_of_unknown_key_reports_DefinitionNotFound() { /* EngineException, Code DefinitionNotFound */ }
[Fact] public async Task Completing_a_task_twice_reports_TaskNotFound() { /* TwoTasks: t1'i iki kez → ikincide ExecutionException TaskNotFound; version 2 kalır; tasks == [t2] */ }
[Fact] public async Task Command_for_an_instance_whose_row_is_gone() {                    // Review Focus 3
    /* UserTask instance'ı tamamlanır (satır özet tabloya taşındı). Sonra:
       a) aynı TaskId ile CompleteUserTaskAsync → ExecutionException TaskNotFound
       b) Commands.ExecuteAsync(new(Tenant, InstanceTarget.Instance(id), new SetVariables(new() { ["a"] = 1 }))) → ExecutionException InstanceNotActive
       c) aynı istek rastgele bir Guid ile → EngineException InstanceNotFound
       d) SQL ile o instance için başıboş bir 'Timer' job satırı eklenir; ExecuteAsync(… new FireTimer(jobId)) { ConsumedJobId = jobId }
          → new CommandResult(id, CommandStatus.Unchanged); job satırı silinmiş */
}
[Fact] public async Task Stale_job_command_deletes_the_job_row() { /* aktif TwoTasks instance'ı + durumun bilmediği başıboş job satırı: FireTimer → Unchanged, satır silinir, version 1 kalır */ }
[Fact] public async Task Instance_keeps_running_on_the_version_it_started_on() {
    /* v1 = UserTask; start. v2 = aynı gövdede userTask id'si "t" → "t2" (akışlar da). v1 instance'ının görevi tamamlanır → Applied, Completed.
       Yeni start'ın görevi element "t2" */
}
[Fact] public async Task Conflict_reexecutes_on_fresh_state_and_discards_the_first_run() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    await h.DeployAsync(Processes.TwoBranches);
    var id = await h.StartAsync();
    Guid? firstRunTask = null;
    h.Store.BeforeCommit = async commit => {
        h.Store.BeforeCommit = null;
        firstRunTask = commit.Effects.OfType<UserTaskCreated>().Single().TaskId;
        await h.CompleteTaskAsync(id, "b");                       // araya giren komut: v1 → v2
        return null;
    };
    var result = await h.CompleteTaskAsync(id, "a");
    Assert.Equal(CommandStatus.Applied, result.Status);
    Assert.Equal(3, await h.VersionAsync(id));
    var tasks = await h.TasksAsync(id);
    Assert.Equal(["a2", "b2"], tasks.Select(t => t.ElementId));
    Assert.DoesNotContain(tasks, t => t.Id == firstRunTask);      // ilk koşunun id'si hiç yazılmadı
    Assert.Equal(3, h.Store.CommitCalls);
}
[Fact] public async Task Gives_up_after_MaxConflictRetries() { /* BeforeCommit hep Conflict döner → EngineException TooManyConflicts; CommitCalls == 11 */ }
[Fact] public async Task State_of_another_schema_version_is_refused_and_left_untouched() {
    /* UPDATE process_instance SET state = jsonb_set(state, '{schemaVersion}', '2') → CompleteTaskAsync JsonException fırlatır;
       version 1 kalır, state->>'schemaVersion' == "2", görev satırı duruyor */
}
[Fact] public async Task Variable_with_nul_character_is_InvalidVariables_and_stores_nothing() {   // Review Focus 4
    /* CompleteUserTaskAsync(…, JsonNode.Parse("""{"a":"x\u0000y"}""")!.AsObject(), …) → ExecutionException InvalidVariables; version 1, görev açık.
       Aynısı StartAsync ile → process_instance'ta yeni satır yok */
}
[Fact] public async Task Variable_with_unpaired_surrogate_is_InvalidVariables() { /* """{"a":"\ud800"}""" → InvalidVariables */ }
[Fact] public async Task Business_key_or_completed_by_with_nul_is_InvalidInput() { /* StartAsync(businessKey: "a\0b") ve CompleteUserTaskAsync(completedBy: "a\0b") → EngineException InvalidInput */ }

// IdempotencyTests
[Fact] public async Task Start_with_the_same_key_twice_starts_one_instance() {
    /* StartAsync(T, "p", idempotencyKey: "k") iki kez → ilki Applied, ikincisi new CommandResult(ilkId, Duplicate); process_instance 1 satır */
}
[Fact] public async Task Concurrent_starts_with_the_same_key_start_one_instance() { /* 8 paralel → tam 1 Applied, 7 Duplicate, hepsinde aynı InstanceId; 1 satır */ }
[Fact] public async Task Completing_twice_with_the_same_key_is_Duplicate_not_TaskNotFound() { /* UserTask (instance biter): ikinci çağrı new CommandResult(id, Duplicate) */ }
[Fact] public async Task Repeating_a_keyed_command_on_an_active_instance_is_Duplicate() { /* TwoTasks: t1'i anahtarla iki kez → ikinci Duplicate; version 2 */ }
[Fact] public async Task Failed_command_does_not_burn_its_key() { /* anahtarla bilinmeyen görev → TaskNotFound; aynı anahtarla gerçek görev → Applied */ }
[Fact] public async Task Key_is_tenant_scoped() { /* "t2"ye de deploy; iki tenant'ta aynı anahtarla start → ikisi de Applied */ }
[Fact] public async Task Key_longer_than_128_characters_is_InvalidInput() { /* new string('k', 129) → EngineException InvalidInput; 128 kabul edilir */ }

// StateLimitTests — sınır 4096'ya indirilir: configure: s => s.Configure<CommandProcessorOptions>(o => o.MaxStateBytes = 4096)
[Fact] public void Default_state_cap_is_256_KB() => Assert.Equal(262_144, new CommandProcessorOptions().MaxStateBytes);
[Fact] public async Task Command_that_grows_the_state_over_the_cap_is_rejected_and_stores_nothing() {
    /* TwoTasks: t1'i {"big": new string('x', 5000)} ile tamamla → EngineException StateTooLarge; version 1, tasks == [t1], outbox'ta yeni satır yok */
}
[Fact] public async Task Start_over_the_cap_stores_nothing() { /* 5000 karakterlik değişkenle start → StateTooLarge; process_instance ve idempotency_key boş */ }
[Fact] public async Task Shrinking_an_oversized_state_is_allowed_and_other_commands_are_never_size_checked() {
    /* Harness A (varsayılan sınır): BoundaryTask start, SetVariables {"big": 6000 karakter} (Commands.ExecuteAsync ile).
       Harness B aynı veritabanında (database: A.Database), sınır 4096:
       a) SetVariables {"x": 1} → StateTooLarge
       b) FireTimer(boundary job) { ConsumedJobId } → Applied (boyut denetimi yok), tasks == [escalate]
       c) SetVariables {"big": null} → Applied */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~Engine.Integration.Tests.Runtime."` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): command processor with conflict retry, idempotency keys and state cap`

---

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

### Task 8: Timer start event'leri

**Files:**
- Create: `src/Engine.Persistence/Jobs/TimerStartJobs.cs`, `src/Engine.Runtime/Jobs/TimerStartRunner.cs`
- Modify: `src/Engine.Persistence/Definitions/{DefinitionStore,DeployedDefinition}.cs`, `src/Engine.Persistence/Instances/{IInstanceStore,PostgresInstanceStore}.cs`, `src/Engine.Runtime/Jobs/JobExecutor.cs`, `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`, `tests/…/Infrastructure/InterceptingInstanceStore.cs`
- Test: `tests/Engine.Integration.Tests/Runtime/TimerStartTests.cs`

**Interfaces:**
- Consumes: `ProcessDefinition.TimerStartEvents : IReadOnlyList<StartEvent>`; `StartEvent.Timer : TimerSpec?`; `TimerSpec.ResolveFirst(EvaluationContext ctx) : TimerOccurrence?` (`ExpressionEvaluationException` fırlatabilir); `TimerOccurrence.DueAt`, `TimerOccurrence.Cycle : TimerCycle?`; `TimerCycle(DateTimeOffset Start, IsoDuration Interval, int? Repetitions)`; `TimerCycle.TryFirstAfter(DateTimeOffset after, out TimerOccurrence? occurrence) : bool`; `IsoDuration(int Years, int Months, int Days, TimeSpan Time)`; `ParseErrorCodes.InvalidTimer`; `CommandProcessor.PrepareStart`; Task 7.
- Produces:
  ```csharp
  namespace Engine.Persistence.Definitions;
  public sealed record ScheduledTimerStart(string StartEventId, DateTimeOffset DueAt);
  // DeploymentResult'a eklenir:
  public IReadOnlyList<ScheduledTimerStart> TimerStarts { get; init; } = [];

  namespace Engine.Persistence.Jobs;
  public sealed record TimerStartPayload(DateTimeOffset Start, int Years, int Months, int Days, long TimeTicks, int? Repetitions) {
      public static TimerStartPayload From(TimerCycle cycle);  public TimerCycle ToCycle();
      public string ToJson();  public static TimerStartPayload Parse(string json);     // STJ source-gen, camelCase
  }
  public sealed record NextTimerStart(Guid JobId, DateTimeOffset DueAt, string? PayloadJson);

  namespace Engine.Persistence.Instances;
  public sealed record TimerStartFire(InstanceCommit Start, string DefinitionKey, Guid JobId, string StartEventId, NextTimerStart? Next);
  // IInstanceStore'a eklenir:
  Task<CommitOutcome> CommitTimerStartAsync(TimerStartFire fire, CancellationToken ct = default);   // Committed ya da JobGone

  namespace Engine.Runtime.Jobs;
  public sealed class TimerStartRunner(DefinitionStore definitions, CommandProcessor commands, IInstanceStore instances,
                                       IIdGenerator ids, TimeProvider time, ILogger<TimerStartRunner> logger) {
      public Task<CommitOutcome> FireAsync(AcquiredJob job, CancellationToken ct = default);
  }
  ```

**Kurallar:**
- **Deploy'da planlama** (`DeployAsync`, yalnızca yeni sürüm açılırken): transaction'dan önce her `TimerStartEvents` elemanı için `Timer.ResolveFirst(new EvaluationContext([], now))`:
  - `ExpressionEvaluationException` → deploy reddedilir: `ParseError(startEvent.Id, ParseErrorCodes.InvalidTimer, mesaj)`, hiçbir şey yazılmaz.
  - `null` (tüm tekrarları geçmiş bir cycle) ya da cycle'sız ve `DueAt <= now` (geçmiş `timeDate`) → planlanmaz. R47 ile aynı ilke: kaçırılan tetikleme sonradan çalıştırılmaz.
  - aksi halde planlanır: `due_at = DueAt`, `payload` = `Cycle` varsa `TimerStartPayload.From(Cycle).ToJson()`, yoksa `NULL`.
  
  Aynı transaction'da (`DefinitionLock.Exclusive` altında), yeni tanım eklendikten sonra: `DELETE FROM job WHERE tenant_id = $1 AND kind = 'TimerStart' AND definition_id IN (SELECT id FROM process_definition WHERE tenant_id = $1 AND key = $2)`, ardından planlananların `INSERT`'i (`kind 'TimerStart'`, `definition_id` = yeni tanım, `element_id` = start event id, `retries 0`). `DeploymentResult.TimerStarts` planlananları taşır. Aynı XML yeniden deploy edilirse (yeni sürüm yok) job'lara dokunulmaz.
- **Ateşleme** (`JobExecutor` kurucusuna `TimerStartRunner timerStarts` eklenir; `TimerStart` job'ını `FireAsync`'e verir):
  1. Tanımı `GetAsync(job.TenantId, job.DefinitionId)` ile al; `commit = commands.PrepareStart(def, new StartInstance(ids.NewId(), null, null, job.ElementId))`.
  2. Sonraki tetikleme: `payload` yoksa yok. Varsa `cycle.TryFirstAfter(max(now, job.DueAt), out next)`: `false` → uyarı loglanır, cycle durur; `next == null` → tekrarlar bitti; aksi halde `new NextTimerStart(ids.NewId(), next.DueAt, job.Payload)` (ızgara `Start`'tan sayılır, payload aynen taşınır).
  3. `CommitTimerStartAsync`: tek transaction'da sırayla `DefinitionLock.Shared`; `DELETE FROM job WHERE tenant_id = $1 AND id = $2` (**1 satır silmeli; değilse `ROLLBACK` + `JobGone`** — job'ı başka bir worker ateşledi ya da yeni sürüm iptal etti); instance commit'inin komutları (Task 4–5); `Next` varsa yeni job `INSERT`'i (aynı `definition_id`, `element_id`).
- Paylaşımlı/özel advisory lock çifti şu yarışı kapatır: eski sürümün ateşlemesi sıradaki job'ı eklerken yeni sürümün deploy'u silme yapıyorsa, deploy ya önce biter (ateşleme `JobGone` alır) ya da ateşlemenin commit'ini bekler ve yeni eklenen job'ı da siler.
- Motor/altyapı hataları Task 7'deki backoff kuralına girer.

- [ ] **Step 1: Failing testler** (T0 = `RuntimeHarness.StartTime`; `Cycle(text)` = `Processes.TimerStart($"<timeCycle>{text}</timeCycle>")`)

```csharp
[Fact] public async Task Deploy_schedules_a_job_per_timer_start_event() {
    await using var h = await RuntimeHarness.CreateAsync(fixture);
    var result = await h.Engine.DeployAsync(RuntimeHarness.Tenant, BpmnXml.Wrap(Cycle("R/PT1H")), Ct);
    Assert.Equal([new ScheduledTimerStart("ts", T0.AddHours(1))], result.TimerStarts);
    var job = Assert.Single(await h.JobsAsync());
    Assert.Equal(("TimerStart", result.Definition!.Id, "ts", T0.AddHours(1)), (job.Kind, job.DefinitionId, job.ElementId, job.DueAt));
    Assert.Null(job.InstanceId);
}
[Fact] public async Task Timer_start_fires_and_reschedules_on_the_grid() {
    /* R/PT1H: AdvanceAsync(1h10m) → process_instance 1 satır, business_key NULL, görevi "t";
       tek job: TimerStart, due_at T0+2h (ateşleme anından değil ızgaradan) */
}
[Fact] public async Task Missed_occurrences_coalesce_into_one_start() {
    /* R5/PT1H: AdvanceAsync(3h30m) → 1 instance; sıradaki job due T0+4h.
       AdvanceAsync(30m) → 2 instance, job due T0+5h. AdvanceAsync(1h) → 3 instance, job yok */
}
[Fact] public async Task One_off_duration_timer_start_fires_once() { /* <timeDuration>PT10M</timeDuration>: job due T0+10m; AdvanceAsync(10m) → 1 instance, job yok */ }
[Fact] public async Task Past_date_timer_start_is_not_scheduled() { /* <timeDate>2020-01-01T00:00:00Z</timeDate> → Success, TimerStarts boş, job yok */ }
[Fact] public async Task Timer_start_that_cannot_be_computed_rejects_the_deploy() {
    /* R/9999-12-31T23:59:59Z/P1Y → Success false; Errors'ta (ElementId "ts", Code InvalidTimer); process_definition 0 satır */
}
[Fact] public async Task New_version_cancels_the_old_versions_timer_starts() {
    /* v1 R/PT1H; Time.Advance(30m); v2 R/PT2H → tek job: definition_id v2, due_at T0+2h30m */
}
[Fact] public async Task New_version_without_a_timer_start_removes_the_job() { /* v2 = Processes.UserTask (aynı process id) → job yok */ }
[Fact] public async Task Redeploying_the_same_xml_keeps_the_schedule() { /* Time.Advance(30m); aynı XML → aynı job id, due_at T0+1h */ }
[Fact] public async Task Two_workers_firing_the_same_timer_start_start_one_instance() {
    /* job'ı JobStore.AcquireAsync ile al; aynı AcquiredJob ile iki FireAsync paralel →
       sonuçlar {Committed, JobGone}; process_instance 1 satır; sıradaki TimerStart job'ı 1 tane */
}
[Fact] public async Task Deploy_racing_with_a_firing_never_leaves_the_old_timer_running() {
    /* 20 tur, her turda yeni bir harness (yeni veritabanı): v1 R/PT1H, Time.Advance(1h), job JobStore.AcquireAsync ile alınır;
       FireAsync(job) ile DeployAsync(v2 = R/PT2H) paralel → sonunda definition_id v1 olan job yok; TimerStart job'ı tam 1 tane ve v2'nin */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~TimerStartTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Aynı filtre ve `*DefinitionStoreTests` → PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): timer start events scheduled at deploy and fired on the cycle grid`

---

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

### Task 10: Incident ve yönetim işlemleri, host bağlantıları

**Files:**
- Modify: `src/Engine.Runtime/{IProcessEngine,ProcessEngine}.cs`, `src/Engine.Runtime/Hosting/EngineServiceCollectionExtensions.cs`
- Create: `src/Engine.Runtime/Hosting/DatabasePreparationService.cs`
- Modify: `Directory.Packages.props`, `tests/Engine.Integration.Tests/Engine.Integration.Tests.csproj` (`Microsoft.Extensions.Hosting`)
- Test: `tests/Engine.Integration.Tests/Runtime/{ManagementTests,ScenarioTests,HostingTests}.cs`

**Interfaces:**
- Consumes: `RetryIncident(Guid IncidentId)`, `SetVariables(JsonObject Variables)`, `CancelInstance(string Reason)`; `CommandProcessor.ExecuteAsync`; `SchemaMigrator`, `PartitionMaintenance`, Task 7 ve 9'un servisleri.
- Produces:
  ```csharp
  // IProcessEngine'e eklenir:
  Task<CommandResult> SetVariablesAsync(string tenantId, Guid instanceId, JsonObject variables, string? idempotencyKey = null, CancellationToken ct = default);
  Task<CommandResult> CancelAsync(string tenantId, Guid instanceId, string reason, string? idempotencyKey = null, CancellationToken ct = default);
  Task<CommandResult> RetryIncidentAsync(string tenantId, Guid incidentId, string? idempotencyKey = null, CancellationToken ct = default);

  namespace Engine.Runtime.Hosting;
  public sealed class DatabasePreparationService(SchemaMigrator migrator, PartitionMaintenance partitions, TimeProvider time,
                                                 IOptions<EngineOptions> engine, IOptions<MaintenanceOptions> maintenance) : IHostedService;
  // EngineServiceCollectionExtensions'a eklenir:
  public static IServiceCollection AddEngineWorkers(this IServiceCollection services);   // JobExecutorService, OutboxDispatcherService, MaintenanceService
  ```

**Kurallar:**
- Üç metot ince sarmalayıcıdır: hedefler sırayla `InstanceTarget.Instance(instanceId)`, `Instance(instanceId)`, `Incident(incidentId)`. `reason` saklanamazsa `EngineException(InvalidInput)`. Hata eşlemesi Task 6'nın kurallarından gelir (bitmiş instance → `InstanceNotActive`, hiç olmamış → `InstanceNotFound`, bilinmeyen incident → `IncidentNotFound`).
- `DatabasePreparationService.StartAsync`: `MigrateOnStartup` ise `MigrateAsync`; her durumda `EnsureAsync(now, MonthsAhead)`. `AddEngineRuntime` bunu **ilk** hosted service olarak kaydeder: host, servisleri kayıt sırasıyla ve `StartAsync` bitmeden sonrakine geçmeden başlatır; böylece hiçbir komut partition'lar oluşmadan çalışmaz (default partition'a düşen satır o ayın partition'ının oluşturulmasını engeller).
- `AddEngineRuntime` (api rolü) döngü servislerini kaydetmez; `AddEngineWorkers` (worker rolü) üç `BackgroundService`'i ekler. Rol bayrakları Plan 3'ün işidir.

- [ ] **Step 1: Failing testler**

```csharp
// ManagementTests(PostgresFixture fixture)
[Fact] public async Task Failed_job_incident_can_be_retried() {
    /* ServiceThenTask(retries: 1), handler fırlatır: RunJobsAsync → incident (JobFailed). Handler düzeltilir.
       Engine.RetryIncidentAsync(Tenant, incident.Id) → Applied; incident 0 satır; yeni job satırı (id eski job'dan farklı, retries 1).
       RunJobsAsync → tasks == [after] */
}
[Fact] public async Task Retrying_an_incident_twice_reports_IncidentNotFound() { /* ikinci çağrı ve rastgele Guid → ExecutionException IncidentNotFound */ }
[Fact] public async Task Gateway_incident_is_resolved_after_fixing_the_variables() {
    /* NoMatch: start(amount=5) → incident NoMatchingCondition. SetVariablesAsync({amount: 2000}) → Applied (version 2).
       RetryIncidentAsync → Applied; tasks == [high]; incident 0 satır */
}
[Fact] public async Task Cancel_removes_every_row_of_the_instance() {
    /* BoundaryTask start (1 görev + 1 timer job). CancelAsync(Tenant, id, "müşteri vazgeçti") → Applied;
       user_task, job, incident, process_instance'ta bu instance'a ait satır yok; FindAsync → Cancelled;
       history'nin son kaydı InstanceEnded, DataJson.reason "müşteri vazgeçti" */
}
[Fact] public async Task Cancel_twice_reports_InstanceNotActive_and_unknown_reports_InstanceNotFound() { /* ikinci CancelAsync → ExecutionException InstanceNotActive; rastgele Guid → EngineException InstanceNotFound */ }
[Fact] public async Task SetVariables_merges_shallow_and_bumps_the_version() { /* start {a:1,b:1}; SetVariablesAsync({b:2}) → state.Variables == {a:1,b:2}; version 2 */ }
[Fact] public async Task SetVariables_on_an_ended_instance_reports_InstanceNotActive() { }
[Fact] public async Task Cancel_reason_with_nul_is_InvalidInput() { }

// ScenarioTests — Plan 1'in bpmn-js fixture'ları gerçek veritabanında; handler'lar "send-email" ve "erp.create-po" için kayıtlı
[Fact] public async Task Leave_request_approved_path() {
    /* DeployFixtureAsync("bpmnjs-leave-request.bpmn"); StartAsync("leave-request", {manager: "ali"}) → görev managerApproval, assignee "ali", candidate_groups {hr}, form_key "leave-approval".
       CompleteTaskAsync(…, {approved: true}) → job handler_type "send-email". RunJobsAsync → Completed; hiçbir yan satır kalmaz */
}
[Fact] public async Task Leave_request_rejected_path() { /* approved: false → Completed; handler çağrılmaz */ }
[Fact] public async Task Purchase_big_amount_needs_both_approvals() {
    /* "bpmnjs-purchase-order.bpmn": start {amount: 20000}; request tamamlanır → görevler [financeApproval, managerApproval] + 2 timer job (due T0+2 gün).
       İkisi de tamamlanır → job "erp.create-po"; RunJobsAsync → Completed; job tablosu boş */
}
[Fact] public async Task Purchase_approval_expires_after_two_days() {
    /* amount 20000; request ve managerApproval tamamlanır; AdvanceAsync(2 gün) → FindAsync Terminated; user_task, job, incident boş */
}

// HostingTests(PostgresFixture fixture)
[Fact] public async Task Host_prepares_an_empty_database_and_runs_the_workers() {
    /* boş veritabanı (migrated: false); Host.CreateApplicationBuilder: AddEngineRuntime(o => o.ConnectionString = …), AddEngineWorkers(),
       AddServiceTaskHandler<RecordingHandler>("send-email"); gerçek zaman. host.StartAsync →
       process_instance tablosu var; içinde bulunulan ayın history_event partition'ı var.
       IProcessEngine ile ServiceThenTask deploy + start → Eventually(user_task'ta "after"); Eventually(history_event'te bu instance için ≥ 5 satır).
       host.StopAsync 10 sn içinde istisnasız biter */
}
[Fact] public void Api_role_registers_no_worker_loops() {
    /* yalnızca AddEngineRuntime: IHostedService kayıtları == [DatabasePreparationService].
       AddEngineWorkers eklenince sıra: [DatabasePreparationService, JobExecutorService, OutboxDispatcherService, MaintenanceService] */
}
```

- [ ] **Step 2:** `dotnet test tests/Engine.Integration.Tests --filter "FullyQualifiedName~ManagementTests|FullyQualifiedName~ScenarioTests|FullyQualifiedName~HostingTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `dotnet test` tümü PASS; `dotnet build -warnaserror` temiz.
- [ ] **Step 5:** Commit: `feat(runtime): incident retry, cancel, set-variables and host wiring`

---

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
