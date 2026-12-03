# Plan 1 (Engine.Core) — Yönetici kararları

Tarih: 2026-11-29 · Branch: `feat/engine-core` (`011b169..9e221e2`) · 912 test, 0 uyarı

Plan 1 sen sormadan yürütülürken plan metninde boşluk, çelişki ya da yanlış olan yerlerde verdiğim kararlar
aşağıda. Her satırda kararın kendisi, gerekçesi ve kararın yanlış çıkması durumunda maliyeti var. Değiştirmek
istediğin bir karar olursa sonraki planlarda geri alırım.

## Kurulum ve süreç

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| R1 | Task 1'deki `git init` atlandı | Repo zaten kurulmuştu | Yok |
| R19 | Kod geçici olarak `net9.0` hedefliyor (SDK 9.0.203) | .NET 10 SDK kurulu değil; kurmak şifreni, indirmek açık onayını gerektiriyor | Kurulunca tek retarget commit'i, yeni analyzer uyarıları çıkabilir |
| R20 | Git kimliği yalnızca bu repo için `salihbicakci` + hesap e-postan | Sormamamı istedin | İstersen yazar bilgisi yeniden yazılır |
| R21 | Her görev ayrı bir oturumda | Senin isteğin | (R22 ve R35 ile değişti) |
| R22 | İnceleme ayrı bir oturumda yapılıyor | Oturum içindeki alt ajan oturumun turunu erken bitiriyordu | Görev başına bir oturum fazla |
| R35 | İki kalıcı oturum: "uygulayıcı" ve "inceleyici", görevler mesajla veriliyor | Uygulama otomatik turlarda (zamanlayıcı) yeni oturum açmayı reddediyor | Oturumlarda bağlam birikiyor (otomatik sıkıştırma var) |

## Test ve kod düzeni

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| R2 | Smoke test, iki assembly'nin yüklendiğini doğruluyor | `Assert.True(true)` hiçbir şey doğrulamıyordu | Önemsiz |
| R3 | Namespace'ler klasör yapısını izliyor | Planda belirtilmemişti | Yeniden adlandırma |
| R4 | Plan imzasıyla çakışan bir analyzer kuralı gerekçesiyle kapatılabilir | Plan imzaları bağlayıcı | `src/` altında hiçbir kural kapatılmadı (son incelemede doğrulandı) |
| R5 | Plandaki alan kısaltmaları property demek: model `init`, durum `get/set` | Klonlama ve STJ source-gen | Küçük refactor |
| R8 | `Fixtures.Read` ortak test yardımcısı | Tekrarı önlemek | Yok |
| R10 | Döngü koruması testi Task 9'a taşındı | Exclusive gateway gerekiyordu | Koruma Task 9'a kadar testsizdi |
| R11 | Serializer testi elle kurulmuş, her alanı dolu bir durumla yapılıyor | User task'ler henüz yoktu | Yok |
| R12 | `ExecutionContext` → `RunContext` | `System.Threading.ExecutionContext` ile isim çakışması | İsim değişikliği |
| R45 | `ActiveElementIds`, sub-process'i bekleyen üst token'ı da listeliyor | Token gerçekten bekliyor | Senaryo beklentileri |

## BPMN okuma ve deploy doğrulama

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| R6 | Kökte en az 1 start event, en fazla 1 none start; `NoneStartEventId` boş olabilir | Sadece timer ile başlayan süreçler desteklensin | Arayüz değişimi |
| R7 | `definitions` altında yalnızca `process` okunur; yabancı namespace'li elemanlar yok sayılır | Plan cümlesi bozuktu | Yabancı bir eleman sessizce yok sayılır |
| R23 | Tek ISO 8601 tarih ayrıştırıcı (`IsoDateTime`), hem timer'lar hem `date()` kullanıyor | Tekrarı önlemek | Yok |
| R24 | Timer, koşul ve `ext:` değerlerinin baştaki/sondaki boşlukları kırpılıyor | bpmn-js metni biçimlendirebiliyor | Yok |
| R25 | Tekrarlayan timer aralığı en az 1 saniye | Sıcak döngü; PostgreSQL mikrosaniyenin altını tutmuyor | Saniye altı tekrar yok |
| R26 | Şablon hata konumu ham değere göre | Deploy hata mesajları doğru karakteri göstersin | Yok |
| R27 | Exclusive gateway dışındaki `default` flow'u parser reddediyor | Sessiz kabul yasak; doğrulayıcı kaybolan özniteliği göremezdi | Kullanıcı seçimi gateway ile modeller |
| R28 | `MissingId` ve `InvalidAttribute` hata tablosunda | Parser bu kodları eklemişti | Yok |
| R29 | `BpmnParser.MaxElementDepth = 256` | İç içe derinlik saldırısı (430 KB'lık dosya 6 sn sürüyordu) | Aşırı derin diyagram reddedilir |
| R30 | Id ve referanslarda boşluk → `InvalidAttribute` | `xsd:ID` boşluğa izin vermiyor | Yok |
| R31 | `InvalidExpression` konumu ham metne göre | R24 ile R26'nın tutarlılığı | Yok |
| R32 | `MissingId` kapsayıcının id'sini taşıyor; koşul/timer metninin içindeki eleman → hata | Teşhis kolaylığı, sessiz kabul yasak | Yok |
| R33 | Start/boundary'e giren ya da end'den çıkan akış → `InvalidFlowConnection` | Sessiz kabul yasak | Yok |

## Çalıştırma (executor)

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| R9 | Genel "çıkış" kuralı gateway'ler hariç tüm düğümlere uygulanıyor | Plan metninde yazım hatası | Yok |
| R13 | FIFO iş kuyruğu, bölünmede XML çıkış sırası | Deterministik geçmiş ve testler | Kırılgan testler |
| R14 | End event'te tüketilen token `ElementCompleted` yazıyor | Geçmiş testi | Yok |
| R15 | Komutun kendi job'ı çağıran (runtime) tarafından siliniyor; executor sadece diğer job'lar için efekt üretiyor | Efekt listesinde "JobCompleted" yok | Plan 2 buna uymak zorunda |
| R16 | Tek `CancelToken` rutini: iptal, kesen boundary ve terminate hep onu kullanıyor | Tutarlı iptal | Yok |
| R17 | Durum JSON'u camelCase, enum'lar string | JSONB'de okunabilirlik | Format değişimi |
| R34 | Döngü sınırı aşılınca kuyruktaki her token kendi incident'ini alıyor | Her biri ayrı retry edilebilsin | Bir döngü için çok incident |
| R36 | Her komut hedefini klondan önce çözüyor; bayat komut → değişiklik yok | En-az-bir-kez teslimde tekrarlar sık | Yok |
| R37 | `IncidentRecord.ResumeAt` (Enter/Leave) | Çıkış aşamasındaki incident retry'ında ikinci görev açılmasın | Durumda bir alan |
| R38 | Değişkenler tek yardımcıyla değişiyor; token düğümden yalnızca `LeaveVia` ile çıkıyor | Tutarlılık, boundary temizliği tek yerde | Yok |
| R39 | Bitmiş instance'a gelen job/timer komutu bayat sayılıyor; kullanıcı komutları hata veriyor | En-az-bir-kez teslim | Yok |
| R40 | Boundary timer'lar retry'da tekrar kurulmuyor | Çift timer | Yok |
| R41 | Join geçmişi token başına eşleşiyor (tetikleyen token devam ediyor) | Plan 2'nin geçmiş tablosu | Yok |
| R42 | Aktivite girişinde önce boundary değerleri çözülüyor, hata varsa görev/job açılmıyor | Retry'da çift görev | Yok |
| R43 | `Token.BoundariesScheduled` | Tek seferlik timer retry'dan sonra tekrar kurulmasın | Durumda bir alan |
| R44 | `BoundaryTimerRef` `DueAt` ve `Cycle` taşıyor (son düzeltmede `Interval` yerine) | Tekrar hesabı, R47 | Yok (henüz saklanan durum yok) |
| R46 | Terminate önce kendi tamamlanmasını, sonra iptalleri yazıyor | Neden → sonuç sırası | Yok |

## Son inceleme düzeltmeleri

| # | Karar | Gerekçe | Yanlışsa maliyeti |
|---|---|---|---|
| R47 | Timer kaçırma politikası "birleştir ve hizala": kaçırılan tetiklemeler tek tetiklemede birleşir, sonraki tetikleme takvimde şu andan sonraki ilk noktaya hizalanır, kaçırılanlar `Rn` sayısından düşer | Geç oluşturulan görevde 180 hatırlatıcı e-postası gibi fırtınalar | Kaçırılan tetiklemeler tek tek teslim edilmez |
| R48 | Instance başına en fazla 1.000 token; aşan bölünme tek bir `TokenLimitExceeded` incident'i açar | 27 KB'lık model 248 bin token üretiyordu | 1.000'den fazla paralel dal mümkün değil |
| R49 | Gelen değişkenler klondan önce doğrulanıyor: tekrar eden anahtar, sonsuz sayı, 32'den derin iç içelik → `InvalidVariables` | Zehirli job ve ilerleyemeyen instance | Çağıranın işleyeceği yeni bir hata kodu |
| R50 | Geçmiş kayıtlarında `TokenId`; retry ikinci aktivasyon yazmıyor | Eşleşebilir geçmiş | Efekt imzası değişti (Plan 2 öncesi) |
| R51 | Son incelemenin küçük bulguları M1–M9: kısmi `${` reddi, bilinmeyen `ext:` özniteliği reddi, `ext:retries` 1–100, start timer'da ifade yasak, yanlış sürüm kontrolü, durum şema sürümü, zengin başlangıç geçmişi, hata mesajı 4.000 karakter, girişi olmayan düğüm reddi, harness'ta JSON gidiş-dönüşü | Sessiz kabul yasak, Plan 2 ihtiyaçları | Daha katı deploy |
| R52 | Runtime için çağıran sözleşmesi: `src/Engine.Core/CONTRACT.md` | Plan 2'nin uyması gerekenler tek yerde | Yok |

## Plan 2'ye devredilenler

- `CONTRACT.md` içinde `MaxCalendarSteps` satırı düzeltilecek: ilk tetikleme hesaplanamazsa `TimerError` incident'i açılıyor, sonraki tetiklemelerde ise tekrar duruyor.
- Desteklenmeyen elemandaki `ext:` özniteliği ikinci bir hata üretmeyecek.
- `CONTRACT.md`'ye iki not eklenecek: komut değişkenleri yalnızca `JsonNode.Parse` ile oluşturulmalı; kesmeyen boundary token'ları da 1.000 token sınırına sayılıyor.
- Plan 2, `TimerOccurrence.Cycle` kullanacak (`Interval` alanı gereksiz).
- Bekleyen küçük konular:
  - Uzun hata mesajları.
  - Bozuk yüklemede O(G×M) default-flow kontrolü.
  - Erişilemeyen düğümler.
  - Plan 4'te modeler'dan yeniden üretilecek fixture'lar.
- Kurulmayı bekleyen .NET 10 SDK; kurulunca `net10.0`'a geçilecek.
