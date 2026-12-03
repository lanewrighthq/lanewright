# Plan 2 (Persistence + Runtime) — Yönetici kararları

Tarih: 2026-11-29 · Branch: `feat/engine-runtime` (`c47fc3c..b7ccea1`) · Core 915 + Entegrasyon 393 test, 0 uyarı

Plan 2 sana sormadan yürütüldü. Plan metninde boşluk, çelişki ya da yanlış olan yerlerde verdiğim kararlar
aşağıda. Her satırda üç şey var: kararın kendisi, gerekçesi ve kararın yanlış çıkması durumunda maliyeti.
Değiştirmek istediğin bir karar olursa sonraki planlarda geri alırım. Plan 1 kararları (R1–R52) geçerliliğini
koruyor (P0).

## Süreç ve ortam

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| P1 | Tüm iş `feat/engine-runtime` üzerinde yapıldı. Branch değiştirilmedi, push edilmedi, main'e birleştirilmedi | Birleştirme ve push için senin onayın gerekiyor | Yok |
| P2 | Planın ön taramasından (pre-flight) çıkan 27 karar (F1–F27) yazıldığı gibi kabul edildi. Hepsi görev başlamadan önce plandaki boşluk ve çelişkileri kapatıyor | Planla spec ve görevler arasındaki çelişkiler kod yazılmadan çözülsün | Yok |
| P3 | Test fixture'ı Docker API sürümünü kendisi pazarlıkla belirliyor. Docker 24.0.6 en fazla 1.43 destekliyor, Testcontainers ise 1.44 istiyor | Düz `dotnet test` çalışsın | Docker güncellenince gereksiz kalır |
| P4 | `*.sql` dosyaları LF satır sonuyla saklanıyor | Migration checksum'ları platformdan bağımsız olsun | Yok |
| — | Kod hâlâ `net9.0` hedefliyor (R19) | .NET 10 SDK kurulu değil | Kurulunca tek bir retarget commit'i |

## Kalıcılık (PostgreSQL)

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| P5 | `SchemaMigrator`, veritabanında kendinden yeni ve tanımadığı migration'lar olsa da çalışıyor | Kesintisiz (rolling) deploy: eski düğüm yeni şemada çalışmaya devam eder | Eski düğüm yeni şemayı fark etmez; bu yüzden şema hep geriye uyumlu tutulmalı |
| P7 | Sürüm korumalı durum yazımı 0 satır etkilerse sonuç `Conflict` oluyor. Aynı batch'te sonra gelen bir komut (örneğin tekrar eden anahtar) başarısız olsa da bu böyle | Çakışma, yeniden denenebilen tek durum | Yok |
| P9 | Idempotency anahtarı `ON CONFLICT DO NOTHING` ile yazılıyor. 0 satır etkilenirse sonuç `DuplicateKey` olup transaction geri alınıyor | Hata kodu yakalamaya gerek kalmıyor | Yok |
| F5/P15 | Partition'lar ay ay, her biri kendi savepoint'iyle oluşturuluyor. Default partition'da satır olduğu için kurulamayan ay atlanıp loglanıyor, başlangıç durmuyor. Kilit beklemesi en fazla 500 ms | Dolu bir default partition host'un açılışını engellemesin | O ay için satırlar default partition'da kalır. Health check bunu gösteriyor |
| — | Migration `0002`: job tablosu iki partial indeks aldı. Önce yeni indeksler kuruluyor, eski indeks en son siliniyor (P19 N2) | Timer ve servis kuyrukları birbirini taramasın. Bu sırayla build sırasında okumalar bloklanmıyor | Büyük bir kuyrukta build sırasında yazmalar kısa süre bekler |
| — | Migration `0003`: `idempotency_key.fingerprint` alanı eklendi (M10) | Aynı anahtarın başka bir istek için yeniden kullanılması `InvalidInput` versin | Değişkenler parmak izine dahil değil (aşağıya bak) |

## Runtime

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| P8 | Runtime `Now` değerini `Execute`'tan önce okuyor. Tekrar eden bir start, çağırana hiçbir zaman Npgsql hatası olarak dönmüyor | `started_at <= ended_at` garantisi; katmanlar ayrı kalsın | Yok |
| P10 | Commit sonucu belirsizse (örneğin `COMMIT` sırasında hata) aynı commit yeniden gönderilmiyor. Durum yeniden yüklenip komut yeniden çalıştırılıyor | Çift yazım riski olmasın | Bir okuma fazlası |
| P11 | Handler'ın değişkenleri durumu çok büyütürse bu, başarısız bir handler denemesi sayılıyor (retry, sonra incident). Hata metni temizleniyor. Timer start her denemede yeni bir instance id kullanıyor | Zehirli job döngüsü ve çift instance olmasın | Yok |
| P12 | Job executor sürekli iş alıyor, eşzamanlılık sınırı `MaxConcurrency`. Hiçbir tur en yavaş handler'ı beklemiyor | 4000 komut/sn hedefi | Yok |
| P13 | Tüketilen job'ın silinmesi lease'e (`locked_by`, `locked_until`) bağlı. Lease başkasına geçtiyse sonuç `JobGone` oluyor ve iş geri alınıyor | Geç kalan bir worker'ın sonucu yeni sahibin işini ezmesin | Yok |
| P14 | Tam deploy anında vadesi gelen tek seferlik timer start çalıştırılıyor. Yalnızca `DueAt < now` olan "geçmiş" sayılıyor | `PT0S` geçerli BPMN; "deploy olunca bir kez başla" makul bir niyet | Yok |
| P15 | `PollingLoop`, art arda gelen hatalarda bekleme süresini artırıyor (en fazla 60 sn). Yazılamayan geçmiş batch'i satır satır deneniyor; yalnızca bozuk satırlar kenara ayrılıyor (`history_failed`) | Tek bozuk satır tüm geçmişi durdurmasın, saniyede 4 hata logu basılmasın | Yok |
| P16 | Dispatcher'ın batch ortasında çökmesi testinde trigger ile `RAISE EXCEPTION` kullanılıyor | Planlanan test aslında hiçbir şeyi test etmiyordu | Yok |
| P17 | Timer'lar ayrı bir kuyruktan (lane) alınıyor ve kendi slotları var (`TimerConcurrency`, varsayılan 4) | Son inceleme I1: yavaş servis handler'ları timer'ları aç bırakıyordu | Bir ayar ve bir sorgu fazla |
| P19 | Kapanışta lease yalnızca handler'ı artık çalışmayan iş için geri veriliyor. Çalışan bir handler'a `ShutdownGrace` (varsayılan 2 sn) tanınıyor. O süre içinde bitmezse lease tutuluyor ve süresi dolunca kendiliğinden düşüyor | Kesintisiz deploy sırasında aynı servis işi iki düğümde aynı anda çalışmasın | Kapanışta takılan handler'ın işi lease süresi (60 sn) kadar gecikir |

## Son inceleme ve düzeltme turu

Plan 2'nin tamamını tek bir son inceleme gözden geçirdi; DRY kontrolü de buna dahildi. Sonuç "düzeltmelerle":
0 kritik, 4 önemli, 15 küçük bulgu ve 15 kod tekrarı (DRY) maddesi. Düzeltmeler beş commit'te yapıldı
(`a4d7696..e758993`). Yeniden inceleme her bulguyu "giderildi" olarak işaretledi. Düzeltmenin kendisinde
çıkan 1 önemli ve 3 küçük sorun da `b7ccea1` ile kapatıldı (P19).

| Bulgu | Ne yapıldı |
|---|---|
| I1 | Ayrı timer kuyruğu (P17) |
| I2 | Runtime artık Npgsql ve şema ayrıntısı bilmiyor. Bunu bir test koruyor (`LayeringTests`) |
| I3 | Geçmiş olay listesi tek yerde |
| I4 | `ext:` kontrolü 12 dalda tekrar edilmek yerine eleman başına bir kez yapılıyor (Core) |
| D1–D15 | Tekrarlanan mantık tek kaynağa indirildi. Bunların başlıcaları: tek `CommitAsync`, tek telemetri sarmalayıcı, tek lease filtresi, tek seçenek doğrulama ve başlangıçta doğrulama (`ValidateOnStart`), Dapper'a yalnızca `Pg` üzerinden erişim (bunu da bir test koruyor) |
| M4 | Kapanışta lease geri veriliyor (P19 ile sınırlandı) |
| M8 | İptal edilen komut `cancelled` olarak sayılıyor |
| M10 | Idempotency anahtarı parmak izi taşıyor |

## Sonraki planlara devredilenler

- **Plan 3 (API + Host):**
  - API istemcinin seçtiği instance id'yi asla kabul etmeyecek.
  - `InstanceAlreadyStarted` ve `InvalidInput` HTTP yanıtlarına eşlenecek.
  - API belgelerinde bir kural açıkça yazacak: aynı anahtar ve aynı hedefle, ama farklı değişkenlerle gelen istek "tekrar" sayılır.
  - Kenar kontrolleri (M9) yapılacak.
  - API kendi reddettiği istekleri sayacak (M8'in ikinci yarısı).
  - Okuma tarafının store'ları Persistence katmanına konacak.
  - Claim işlemi korumalı bir update olacak.
  - Bağlantı havuzu ile `max_connections` boyutlandırılacak.
  - Varsayılan tenant sabiti tanımlanacak.
  - İkinci bir tüketiciden önce M13 ele alınacak.
- **Plan 5 (yük testi):**
  - `engine.jobs.abandoned` metriği (M5) eklenecek.
  - Gauge'lar için dashboard'lar (M7) kurulacak.
  - Çökme döngüleri (M12) ele alınacak.
  - M11 ele alınacak.
  - Fallback yolu yük altında bir kez çalıştırılacak.
  - Deploy runbook'una migration kilitleri yazılacak.
- **Ortam:**
  - Kesilen test koşularından kalan, çıkmış (exited) Docker container'ları duruyor. Silme kararı sende: `docker container prune`.
  - .NET 10 SDK kurulunca `net10.0`'a geçilecek.
