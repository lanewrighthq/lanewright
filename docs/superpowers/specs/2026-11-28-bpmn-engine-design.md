# BPMN Engine — Tasarım Dokümanı

Tarih: 2026-11-28
Durum: Onaylandı (kullanıcı "devam et"; açık sorular Claude'un varsayımlarıyla kapatıldı)

## 1. Amaç ve neden

ASP.NET Core üzerinde, sıfırdan yazılmış, BPMN 2.0 süreçlerini çalıştıran bir iş akışı motoru.
Camunda / Flowable gibi hazır motorlar **kullanılmayacak**. Süreçler **bpmn.io (bpmn-js)** ile
tasarlanacak; motor bpmn-js'in ürettiği BPMN 2.0 XML'ini deploy edip çalıştıracak.

Motor **yüksek trafikte** çalışacak: zirvede saniyede ~4000 işlem (süreç başlatma, task
tamamlama, timer tetikleme vb.). Kod kalitesi ve temiz mimari birinci öncelik.

> Not: "Anlık 4000" ifadesi *zirvede saniyede ~4000 komut* olarak yorumlandı (Claude'un yorumu).

## 2. Hedefler, hedef dışı olanlar, anti-hedefler

### Hedefler
- bpmn-js ile çizilmiş BPMN 2.0 XML'ini deploy etmek, versiyonlamak, çalıştırmak.
- Zirvede **4000 komut/sn** tek PostgreSQL primary üzerinde.
- Yatay ölçeklenebilir: API ve worker düğümleri durumsuz; istenildiği kadar çoğaltılabilir.
- Çökme/yeniden başlatma sonrası hiçbir süreç durumunun kaybolmaması; dış çağrıların
  en az bir kez + idempotent çalışması.
- Saf, IO'suz, kolay test edilen bir çekirdek (BPMN semantiği).

### Hedef dışı (bu proje kapsamında değil)
- Form tasarımcısı / form render motoru (motor sadece `formKey` saklar).
- Son kullanıcı görev kutusu (inbox) UI'ı — motor API sunar, UI'ı tüketen uygulama yapar.
- Çalışan süreç örneklerinin yeni tanım versiyonuna taşınması (instance migration).
- DMN (karar tabloları), CMMN.
- Kafka/RabbitMQ gibi harici mesaj altyapısı (4000/sn için gerekmiyor).

### Anti-hedefler (teknik olarak çalışsa bile başarısızlık sayılır)
- Bir adımın veritabanına 10 satır yazması → yük hedefini tutmaz.
- Çekirdeğin EF/Npgsql/HTTP'ye bağımlı olması → test edilemez, değiştirilemez.
- Desteklenmeyen bir BPMN elemanının deploy sırasında sessizce kabul edilip çalışma
  anında patlaması.
- Bir service task'in çökme sonrası iki kez yan etki üretmesi (idempotency anahtarı olmadan).

## 3. Kısıtlar
- **Platform:** .NET 10 (LTS), ASP.NET Core. *(Claude'un kararı: güncel LTS)*
- **Veritabanı:** PostgreSQL (kullanıcının kararı).
- **Modeler:** bpmn-js + properties panel + motorun kendi moddle uzantısı.
- **Hazır motor yok** (kullanıcının kararı).

## 4. Değerlendirilen yaklaşımlar

| | Yaklaşım | Artı | Eksi |
|---|---|---|---|
| A | Klasik ilişkisel model (token, değişken, task, job, history ayrı tablolar; her adım hepsine senkron yazar) | Her şey SQL ile sorgulanır, bilinen yol | Adım başına 6–10 satır yazma; 4000/sn'de 30–40k yazma/sn, history tablosu darboğaz |
| **B** | **Süreç örneği tek satır (JSONB durum + version) + sadece sorgulanması gerekenler için yan tablolar; history asenkron** | Adım başına 2–3 yazma, tek satır kilidi → basit eşzamanlılık | Değişkenlere göre sorgu için JSONB index / projeksiyon gerekir; history birkaç sn gecikmeli |
| C | Event sourcing | Mükemmel denetim izi, append-only | Replay, snapshot, olay şeması evrimi — bu ihtiyaç için fazla karmaşık |
| — | In-memory actor (Orleans) | Çok yüksek hız | Cluster yönetimi; 4000/sn için gereksiz — elendi |

**Seçilen: B** (kullanıcının kararı). Gerekçe: hedef yükü tek PostgreSQL ile karşılar,
çekirdeği veritabanından bağımsız tutmaya izin verir, eşzamanlılık modeli basit kalır.

## 5. Mimari

### 5.1 Katmanlar / projeler

```
src/
  Engine.Core            Saf kütüphane. Dış bağımlılık yok (sadece BCL).
                         - Model: ProcessDefinition, FlowNode, SequenceFlow...
                         - Parser: BPMN XML -> ProcessDefinition (+ doğrulama)
                         - Execution: (InstanceState, Command) -> (yeni InstanceState, Effects[])
                         - Expression: koşul ifadeleri arayüzü
  Engine.Expressions     İfade değerlendirici implementasyonu (bkz. 5.6)
  Engine.Persistence     PostgreSQL: repository'ler, SQL, migration'lar
  Engine.Runtime         Orkestrasyon: komut işleme döngüsü, retry, job executor,
                         outbox dispatcher, history writer (BackgroundService'ler)
  Engine.Api             ASP.NET Core Minimal API, auth, OpenAPI
  Engine.Host            Tek deploy edilebilir host; rol bayrakları: api / worker / ikisi
modeler/                 bpmn-js uygulaması + moddle uzantısı + properties panel provider
tests/
  Engine.Core.Tests      Eleman semantiği, parser, BPMN fixture senaryoları
  Engine.Integration.Tests  Testcontainers ile gerçek PostgreSQL
  Engine.LoadTests       NBomber (veya k6) yük senaryoları
```

Bağımlılık yönü: `Api/Runtime → Core`, `Persistence → Core`. **Core hiçbir şeye bağımlı değil.**

### 5.2 Çekirdeğin çalışma modeli

- **Token tabanlı yürütme.** Durum: aktif token'lar (her biri bir elemanda, bir scope'ta),
  scope'lar (sub-process'ler için), değişkenler, parallel gateway join sayaçları.
- **"Bekleme noktasına kadar çalış" (run-to-wait-state):** Bir komut geldiğinde motor token'ları
  bir bekleme noktasına (user task, timer, async service task, end) varana kadar ilerletir.
  Tamamı **tek transaction**.
- **Saf fonksiyon:** `Execute(definition, state, command) -> ExecutionResult { NewState, Effects }`.
  Effects örnekleri: `CreateUserTask`, `CompleteUserTask`, `ScheduleJob`, `CancelJob`,
  `EmitHistoryEvent`, `InstanceCompleted`, `RaiseIncident`. Runtime bu efektleri DB'ye uygular.
  Böylece semantik testler veritabanı olmadan, milisaniyelerde çalışır.
- **Komutlar (1. aşama):** `StartInstance`, `CompleteUserTask`, `FireTimer`, `CompleteJob`,
  `FailJob`, `CancelInstance`, `SetVariables`.

### 5.3 Eşzamanlılık

- `process_instance` satırında `version bigint`. Komut işleme:
  1. Satırı oku (state + version).
  2. Çekirdekte çalıştır.
  3. Tek transaction'da: `UPDATE ... WHERE id=@id AND version=@v` + efektlerin yan tablolara yazımı.
  4. Etkilenen satır 0 ise → çakışma: yeniden oku ve tekrar dene (üst sınır, jitter'lı backoff).
- Tanımlar değişmez (immutable) olduğu için önbellekte paylaşılır, kilit gerektirmez.

### 5.4 Veri modeli (taslak)

| Tablo | İçerik | Not |
|---|---|---|
| `process_definition` | id, key, version, xml, hash, deployed_at | (key, version) unique; aynı hash tekrar deploy edilirse yeni versiyon açılmaz |
| `process_instance` | id, definition_id, business_key, state (jsonb), version, status, started_at | Sadece **aktif** örnekler. Biten örnek history'e taşınıp silinir → sıcak tablo küçük kalır |
| `user_task` | id, instance_id, element_id, assignee, candidate_groups (text[]), form_key, due_at, created_at | "Bana atanan işler" sorgusu için index'ler |
| `job` | id, instance_id, type (timer/service), element_id, due_at, locked_by, locked_until, retries, payload | Worker'lar `FOR UPDATE SKIP LOCKED` + lease ile paylaşır |
| `outbox` | id, kind, payload, created_at | 1. aşamada sadece history'i besler; dispatcher toplu işler. *(Claude'un kararı: dış sistemlere webhook bildirimi 2. aşama)* |
| `instance_summary` | id, definition_id, business_key, status, started_at, ended_at | *(Claude'un kararı)* Biten örnek aynı transaction'da buraya yazılır → `GET /process-instances/{id}` bitmiş örnekte de çalışır, history gecikmesinden etkilenmez |
| `history_event` | tenant_id, instance_id, kind, element_id, data, at | **Aylık partition**; COPY ile toplu yazım. *(Claude'un kararı)* Operasyonel kayıt (yasal denetim kaydı değil); saklama süresi yapılandırılabilir, varsayılan 12 ay, eski partition'lar drop edilir. `GET /process-instances/{id}/history` ile sorgulanır |
| `incident` | id, instance_id, element_id, job_id, message, created_at | Retry'ı biten job'lar |

**Multi-tenancy** *(Claude'un kararı)*: Tüm tablolarda baştan `tenant_id` sütunu bulunur ve
unique key'lere dahildir (ör. `(tenant_id, key, version)`). Tenant JWT'den gelir; tek müşterili
kurulumda sabit bir varsayılan tenant kullanılır. Bugün eklemek ucuz, sonradan eklemek pahalı.

Değişkenlere göre arama gerekiyorsa: seçili değişkenler için ayrı `instance_search` projeksiyonu
(builder'a bırakıldı, 1. aşamada gerekmeyebilir).

### 5.5 Job executor ve service task'ler

- **Service task'ler varsayılan olarak asenkron:** dış çağrı transaction içinde yapılmaz.
  Motor bir `job` oluşturur; worker job'ı alır, handler'ı transaction dışında çalıştırır,
  sonra `CompleteJob` / `FailJob` komutu gönderir.
- Handler seçimi: XML'de `ext:type="send-email"` → DI'dan `IServiceTaskHandler` (key ile).
- **Idempotency:** handler'a `jobId` idempotency anahtarı olarak verilir. Aynı job iki kez çalışsa bile
  dış sistem tekrarı ayıklayabilir.
- Hata: `retries` azalır, backoff ile `due_at` ileri atılır; 0'a inince `incident` açılır, örnek bekler.
  API'den retry tetiklenebilir.
- *(Claude'un kararı)* Harici worker'ların HTTP üzerinden "fetch-and-lock" ile iş çekmesi
  (Camunda external task benzeri) **2. aşamaya** bırakıldı; mimari buna açık.

### 5.6 İfadeler (gateway koşulları vb.)

- `Engine.Core` sadece `IExpressionEvaluator` arayüzünü tanır.
- *(Claude'un kararı)* Implementasyon: sandbox'lı, derlenip önbelleğe alınan bir ifade dili
  (NCalc ailesinden bir kütüphane veya küçük kendi parser'ımız). Keyfi C#/JS çalıştırma **yok**
  (güvenlik + performans). İfadeler deploy anında derlenir; hatalı ifade deploy'u reddeder.
- Örnek: `amount > 1000 && department == "IT"`.
- *(Claude'un kararı)* İfadeler sadece koşullarda değil, `ext:assignee`, `ext:candidateGroups`
  ve timer değerlerinde de `${...}` ile kullanılabilir (ör. `ext:assignee="${initiator}"`).
  Deploy anında sözdizimi doğrulanır; çalışma anında değer üretilemezse incident açılır.

### 5.6.1 Değişken tipleri *(Claude'un kararı)*

- Değişkenler JSON değerleridir: string, bool, sayı, null, nesne, dizi.
- Sayılar motor içinde `decimal` olarak işlenir (para karşılaştırmalarında kayan nokta hatası yok).
- Tarihler ISO 8601 string; ifade dilinde tarih karşılaştırma fonksiyonları bulunur.
- Büyük/binary değerler (dosya vb.) motorda tutulmaz; çağıran sistem referans (id/URL) saklar.

### 5.7 BPMN kapsamı

**1. aşama (çekirdek):**
- Start Event (none, timer), End Event (none, terminate)
- User Task, Service Task, (opsiyonel) Script Task yok — ifade dili yeterli
- Exclusive Gateway (default flow dahil), Parallel Gateway (fork/join)
- Intermediate Timer Catch Event, Boundary Timer Event (interrupting + non-interrupting)
- Embedded Sub-Process
- Process değişkenleri, sequence flow koşulları

**2. aşama:**
- Inclusive Gateway, Message Start/Intermediate/Boundary + correlation API
- Error End Event + Error Boundary Event
- Call Activity, Multi-instance (sequential/parallel)
- Harici worker fetch-and-lock API

Timer ifadeleri: ISO 8601 (`PT5M`, `R3/PT1H`, tarih) — 1. aşamada; cron 2. aşamada.

**Deploy doğrulaması:** Parser desteklenmeyen her elemanı ve eksik zorunlu özniteliği
toplar, deploy'u hata listesiyle reddeder. Sessiz kabul yok.

### 5.8 Modeler (bpmn-js)

- Kendi moddle uzantımız (`ext:` ön eki; namespace URI ve ad builder'a / kullanıcıya bırakıldı):
  `ext:assignee`, `ext:candidateGroups`, `ext:formKey`, `ext:type` (service handler),
  `ext:retries`, gerekirse `ext:inputs/outputs`.
- Properties panel provider: sadece motorun desteklediği alanları gösterir.
- Basit bir sayfa: XML aç/kaydet, motora deploy et, deploy hatalarını göster.
- Modeler'daki eleman paleti 1. aşama kapsamına göre kısıtlanır (desteklenmeyen eleman çizilemez).

### 5.9 API (taslak)

```
POST   /deployments                      (multipart XML) -> definition key/version veya hata listesi
GET    /process-definitions/{key}        (son versiyon; ?version=)
GET    /process-definitions/{key}/xml
POST   /process-definitions/{key}/start  { businessKey, variables }
GET    /process-instances/{id}
POST   /process-instances/{id}/cancel
PATCH  /process-instances/{id}/variables
GET    /tasks?assignee=&candidateGroup=&page=
POST   /tasks/{id}/claim
POST   /tasks/{id}/complete              { variables }
GET    /incidents   POST /incidents/{id}/retry
```

- Komut endpoint'leri `Idempotency-Key` başlığını destekler (istemci tekrarına karşı).
- Kimlik doğrulama: JWT Bearer. Kullanıcı kimliği ve grupları token'dan alınır.
- *(Claude'un kararı)* Yetkilendirme, JWT'deki rollere göre:
  - `engine-admin`: her şey (deploy, cancel, değişken değiştirme, incident retry, task'i başkası adına tamamlama).
  - `engine-deployer`: deploy ve tanımları okuma.
  - normal kullanıcı: kendine atanan veya aday grubunda olduğu task'leri görür ve tamamlar;
    atanmamış bir task'i tamamlamak onu otomatik olarak claim eder.
  - Sistem istemcileri (diğer servisler): client-credentials token ile süreç başlatır ve okur.

### 5.10 Gözlemlenebilirlik

- OpenTelemetry: trace (komut → DB), metrikler (komut/sn, çakışma oranı, job gecikmesi,
  outbox birikimi, incident sayısı), yapılandırılmış log.
- Health check'ler: DB, job executor gecikmesi, outbox birikimi.

### 5.11 Yük varsayımları *(Claude'un kararı — kullanıcı "devam et" dedi; gerçek veri gelince güncellenir)*

- Tipik örnek durumu ≤ 8 KB (token + değişken), üst sınır 256 KB.
- Aynı anda en fazla ~2 milyon aktif süreç örneği.
- Aynı örneğe eşzamanlı paralel dal sayısı genelde ≤ 10.
- PostgreSQL: tek primary, ~16 vCPU / 64 GB RAM / NVMe; **asenkron** replica (senkron replica gecikme hedefini değiştirir).
- Komut karışımı (yük testi için): %25 start, %50 task complete, %20 timer/job, %5 diğer.

### 5.12 Performans hedefleri

- 4000 komut/sn sürdürülebilir zirve.
- Komut p99 gecikmesi < 50 ms (dış çağrı hariç).
- Timer tetiklenme sapması p99 < 2 sn.
- Bir adımda en fazla 3–4 satır yazma (history hariç).
- Süreç örneği durum boyutu üst sınırı (ör. 256 KB); aşılırsa komut reddedilir.

## 6. Kod kalitesi kuralları

- Core'da IO yok, statik durum yok, `DateTime.Now` yok (`TimeProvider` enjekte edilir).
- Her BPMN elemanı kendi `IFlowNodeBehavior` sınıfında; yeni eleman = yeni sınıf, mevcut kod değişmez.
- Hot path'te Dapper + Npgsql (EF Core yok); migration'lar düz SQL (DbUp veya benzeri).
  *(Claude'un kararı: performans ve SQL üzerinde tam kontrol)*
- Nullable referans tipleri açık, uyarılar hata, analyzer'lar açık.
- Testler: her eleman için semantik testleri, BPMN fixture senaryoları, Testcontainers ile
  entegrasyon, CI'da kısa bir yük testi (regresyon için).

## 7. Builder'a bırakılanlar
- Kesin klasör/namespace adları, ifade kütüphanesinin seçimi (kurallara uyduğu sürece).
- Retry/backoff sayıları, lease süreleri, batch boyutları (yük testine göre ayarlanır).
- `instance_search` projeksiyonunun gerekip gerekmediği.
- Modeler'ın UI detayları.
