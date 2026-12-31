# Overtone Pilot

BeyondIQ Labs'in Overtone serisinden, Ableton Live 11 Suite için Windows x64 masaüstü miks, mastering ve aranjman asistanı. Pilot açık seti okur, ses dosyalarını ölçer, en fazla üç öneri sunar ve yalnız onayladığını uygular. Kanal, klip, nota, cihaz, otomasyon ve aranjman işlerini AbletonMCP araçlarıyla yapar.

## Çalıştırma

`publish\win-x64\OvertonePilot.exe` dosyasını aç. .NET kurulumu gerekmez. Klasörü bir bütün olarak taşı; EXE yanındaki dosyalara ihtiyaç duyar.

Live bağlantısı için kurulu olması gerekenler:

- `%USERPROFILE%\ableton-mcp\venv\Scripts\mcp-server-ableton-live.exe` (2.0.1). Başka yerdeyse Ayarlar'dan seç.
- Live'da `AbletonMCP` Control Surface (Remote Script 2.0.1, protokol 2).

Live kapalıyken WAV açma, ölçüm ve A/B dinleme çalışır. Ölçüm için sunucu dosyası yine gerekir.

## Kullanım

- **Hazır mesajlar:** Açılışta "Projeyi aranje et", "Mix'i incele" ve "Mastering chain kur" tek dokunuşla gider.
- **Mesaj kutusu:** Ne duyduğunu ve neyin değişmesini istediğini yaz. "Projeye dokunma" gibi ifadeler o istekte yazmayı kapatır.
- **＋ menüsü:** WAV aç, ekran karesi ekle, elle adım hazırla.
- **Bölüm seç:** Locator, mevcut loop veya ölçü aralığı.
- **☰ menüsü:** Kanallar (kilit ve arama), Ses (ölçüm ve A/B), Geçmiş (Koru, Geri al), Kaynaklar, Yalnız incele, Üstte tut, Ayarlar.
- **Durdur:** Yeni yazmaları hemen keser.

### Planlar

Pilot büyük işlerde bütün adımları sırasıyla ve hedefiyle gösterir. **Planı uygula** dediğinde adımları tek tek yürütür, her adımdan önce seti yeniden denetler ve sonucu Live'dan okur. Bir adım kesinleşmezse kalanlar çalışmaz.

- **Geri al**, Pilot'un eklediği kanal, cihaz ve klipleri kaldırır, değiştirdiği değerleri eski hâline getirir. Sonradan elle değiştirdiğin parçaya dokunmaz.
- Silme, üstüne yazma ve otomasyon gibi geri alınamayan adımlar kartta yazar ve ayrıca onay ister.
- Live'ın ayrıca okutmadığı sonuçlar "Live işlemi tamamladığını bildirdi" diye gösterilir.

### Claude anahtarı

Ayarlar'a kendi Claude API anahtarını gir. Anahtar yalnız Windows Kimlik Bilgileri Yöneticisi'nde durur; ayar dosyasına ve günlüğe yazılmaz. Pilot ortam değişkenlerindeki anahtarları veya başka uygulamaların oturumunu kullanmaz. Anahtar yokken yalnız model özellikleri kapalıdır.

Varsayılan model `claude-opus-5-6`. Bu model API hesabında 30 günlük veri saklama ister; hesabın sıfır saklama kullanıyorsa Ayarlar'dan başka bir model seç.

### Buluta ne gider

Göndermeden önce özetin tamamını görürsün. İçinde mesajın, izinler, kanal adları ve değerleri, ölçümler, ilgili kısa pasajlar ve eklediysen tek ekran karesi bulunur. Model gerekirse kanalları, cihazları, klipleri, notaları ve Live tarayıcısını okuyabilir; bu okumalar sohbette görünür. Tarayıcı adresleri ve dosya yolları numarayla değiştirilir. Ham ses, dosya yolları ve belgelerin tamamı bilgisayarında kalır.

## Güvenlik kuralları

- Model çıktısı doğrudan çalışmaz. Uygulama hedefi, kilidi, aralığı ve eski değeri kendisi denetler.
- Yazmadan hemen önce set, kanal kimliği, sıra ve eski değer yeniden okunur. Biri değiştiyse işlem durur.
- Kayıtlı cihaz otomasyonu olan parametreye yazılmaz. Mikser otomasyonu okunamadığında senden onay ister.
- Zaman aşımında yazma tekrarlanmaz; önce Live'daki değer ve işlem kaydı okunur.
- Geri al, yalnız Pilot'un yazdığı ve sonradan değişmemiş değerleri geri yükler. Live'ın Ctrl+Z'sini kullanmaz.
- Kilitli kanala hiçbir plan dokunamaz. Grup kanalı silinmez ve çoğaltılmaz.
- Toplu komut, genel geri alma ve seti kaydetme plana giremez.
- Bölüm kaydı gerçek zamanlıdır ve ayrıca izin ister. Transport çalıyorsa veya bir kanalın kayıt kolu açıksa başlamaz.

## Live 11 sınırları

- Yerleşik cihazlar Live tarayıcısından yüklenir ve zincirin sonuna gelir. Cihaz taşıma ve rack zinciri ekleme Live 12.3 ister.
- Dosyadan ses klibi oluşturma Live 12.0.5, Simpler sesini değiştirme 12.4 ister.
- Klibin sıfırıncı vuruşuna otomasyon noktası yazılamaz.
- Live 11 seti dışarıdan kaydettirmez. Kaydetmek için Live'da Ctrl+S kullan.
- Fader dB karşılığı doğrulanamadığı için ses düzeyi 0–1 arasında ham değerle gösterilir ve dB ile değiştirilmez.

## Veriler

`%LOCALAPPDATA%\BeyondIQ Labs\Overtone Pilot` klasöründe ayarlar, işlem günlüğü, belge dizini ve uygulama günlüğü durur. Örnek ayar dosyası: `samples\settings.ornek.json`. Başka bir klasör kullanmak için `OVERTONE_PILOT_DATA` ortam değişkenini ver.

## Derleme

.NET SDK 10.0.4xx gerekir. Paket sürümleri `packages.lock.json` ile sabittir.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Betik testleri çalıştırır ve paketi `publish\win-x64` klasörüne üretir. `-SkipTests` yalnız paketler. `-Live`, açık Live setini salt okunur sınayan testi de ekler.

## Testler

| Grup | Ne sınar | Nasıl çalışır |
|---|---|---|
| `Adaptor` | Yürütücü, araç planları, bağlantı, kayıt, model katmanı, bilgi tabanı, kabul senaryoları | Bellekte çalışan sahte Live ve sahte HTTP |
| `YerelWav` | Sessiz, mono, farklı seviyeli ve uzun dosya ölçümü | Kurulu sunucu, Live'a çağrı yok |
| `GercekLive` | Açık setin salt okunur incelemesi | `OVERTONE_LIVE=1` |
| `GercekEkran` | Test penceresinden tek kare ve tek tıklama | `OVERTONE_SCREEN=1`, kısa süre fareyi kullanır |

## Klasörler

- `src/Overtone.Pilot.Core`: bağlantı, ölçüm, yürütücü, model sağlayıcısı, bilgi tabanı, ekran.
- `src/Overtone.Pilot.App`: WPF arayüzü.
- `prompts`: sürüm takibindeki sistem talimatı ve yanıt kuralları.
- `tests`: otomatik testler. `samples`: örnek ayar ve belge.

Metinler `src/Overtone.Pilot.Core/Localization/strings.tr.json` dosyasındadır; yeni dil için aynı anahtarlarla `strings.<dil>.json` eklenir.

Lisans ve dağıtım koşulları henüz belirlenmedi.
