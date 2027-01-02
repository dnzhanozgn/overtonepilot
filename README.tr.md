<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/Overtone-Pilot.png">
    <img src="assets/Overtone-Pilot-Light-UI.png" alt="Overtone Pilot" width="520">
  </picture>
</p>

<p align="center"><b>Ableton Live'da yanında oturan ses mühendisi.</b></p>

<p align="center"><a href="https://github.com/dnzhanozgn/overtonepilot/releases/latest/download/OvertonePilot-Setup.exe"><img src="assets/download.tr.svg" alt="Windows için indir" height="60"></a><br>
<sub>Ücretsiz ve açık kaynak · Windows 10 veya 11 · Ableton Live 11 veya 12 Suite</sub><br>
<a href="https://dnzhanozgn.github.io/overtone/"><b>Resmî siteden</b></a> de indirebilirsin.</p>

<p align="center"><a href="README.md">English</a> · <a href="https://dnzhanozgn.github.io/overtone/"><b>Site</b></a> · <a href="#çalıştırma">Çalıştırma</a> · <a href="CONTRIBUTING.md#türkçe">Katkı</a> · <a href="https://discord.gg/TgUDGkwETA"><b>Discord</b></a> · <a href="mailto:contact@beyondiqlabs.com">contact@beyondiqlabs.com</a></p>

Overtone Pilot, Ableton Live 11 ve 12 Suite için miks, mastering ve aranjman asistanıdır. Açık projeni okur, deneyimli bir ses mühendisi gibi seninle konuşur ve ne yapacağını bir plan olarak gösterir. Sen onaylarsan Live'da uygular ve sonucu denetler.

> "Nakarat fazla doldu. Kick'le bası biraz ayır, davulun groove'u kalsın. Önce ne yapacağını göster."

Kaptan sensin. Pilot istemediğin müzikal fikri eklemez, "aranje et" dediğinde yalnız senin kliplerinle çalışır.

- **Projeyi inceler:** kanallara, kliplere, notalara ve cihazlara bakar, neyin iyi çalıştığını ve önce neye el atacağını söyler.
- **Miks ve mastering yapar:** Live'ın cihazlarını yükler, ayarlar, zincir kurar.
- **Aranje eder:** kliplerini çoğaltır, taşır, susturur.
- **Dinler ve ölçer:** bölümü çalıp bir ses modeline dinletir; LUFS, true peak ve spektral dengeyi ölçer, iki hâli eşit yükseklikte karşılaştırır.
- **İstersen yeni parça ekler:** Suno bağlıysa ses üretir, değilse MIDI yazar.
- **Kitaplardan yararlanır:** kendi kitaplığında arama yapar, dayandığı kaynağı gösterir.

Pilot genç bir proje ve hâlâ test ediliyor. Büyük planları uygulamadan önce setini kaydet.

## Çalıştırma

1. **[OvertonePilot-Setup.exe](https://github.com/dnzhanozgn/overtonepilot/releases/latest/download/OvertonePilot-Setup.exe)** dosyasını indir.
2. Açıp **Kur** de. Yalnız senin hesabına kurulur; yönetici izni ve .NET gerekmez.
3. Pilot artık Başlat menüsünde. Güncellemek için yeni kurulum dosyasını çalıştır, kaldırmak için Windows'ta **Ayarlar > Uygulamalar**'ı kullan. Ayarların, anahtarların ve kitaplığın ikisinde de kalır.

Kurmadan kullanmak istersen [sürüm sayfasında](https://github.com/dnzhanozgn/overtonepilot/releases/latest) ZIP de var. Tümünü ayıkla; EXE yanındaki dosyalara ihtiyaç duyar.

Uygulama henüz dijital olarak imzalı değil, bu yüzden Windows SmartScreen uyarabilir. Dosyayı sürüm sayfasından indirdiysen ve açmak istiyorsan **Ek bilgi**, sonra **Yine de çalıştır** de. Dosyanın SHA-256 özeti sürüm sayfasında yazar. Kendin derlemek istersen: [Derleme](#derleme).

### Live'ı bağla

Live'ın ihtiyacı olan her şey Pilot'la gelir ve kendiliğinden yerine konur. Sana bir kerelik tek iş kalır: Live'da **Ctrl+,** ile ayarları aç, MIDI bölümünde boş bir **Control Surface** satırında **OvertonePilot**'u seç. Pilot'u ilk açtığında Live zaten açıksa önce Live'ı kapatıp yeniden aç.

Sonra Pilot'ta **Bağlantılar**'dan Claude anahtarını ekle. Sıradaki adımı o pencere hep yazar.

Live kapalıyken ses dosyası açma, ölçüm ve A/B dinleme çalışır.

## Dil

Pilot İngilizce açılır. **Settings > Language** ile English, Türkçe, Deutsch, Español, Français, Italiano, Português (Brasil), Русский, 日本語, 한국어 ve 简体中文 arasında geçilir; değişiklik hemen görünür. Pilot arayüzün dilinde değil, senin yazdığın dilde yanıt verir. "Dur", "geri al", "projeye dokunma" gibi sözler arayüz dilinde, İngilizcede ve Türkçede her zaman anlaşılır. Aşağıdaki adlar Türkçe arayüze göredir.

Açılışta Pilot birkaç dilde selam verir. Tıklarsan veya bir tuşa basarsan hemen geçer. Windows'ta animasyonlar kapalıysa görünmez.

## Kullanım

- **Projeyi incele:** Pilot seni karşılar, projene bakar ve bir ses mühendisi gibi yorum yapar. Plan çıkarmaz, projeye yazmaz. Yorum için Claude anahtarı gerekir.
- **Hazır mesajlar:** Açılışta "Projeyi aranje et", "Mix'i incele" ve "Mastering chain kur" tek dokunuşla gider.
- **Mesaj kutusu:** Ne duyduğunu ve neyin değişmesini istediğini yaz. "Projeye dokunma" gibi ifadeler o istekte yazmayı kapatır.
- **＋ menüsü:** WAV aç, ekran karesi ekle, elle adım hazırla.
- **Bölüm seç:** Locator, mevcut loop veya ölçü aralığı.
- **Yeni sohbet** (kalem): üst şeritte, menünün yanında. Konuşmayı, hedefi ve kısıtları temizler; uygulanan işlemler Geçmiş'te kalır. Pilot çalışırken kapalıdır.
- **☰ menüsü:** Kanallar (kilit ve arama), Ses (ölçüm ve A/B), Geçmiş (Koru, Geri al), Kaynaklar, Yalnız incele, Üstte tut, Bağlantılar, Ayarlar.
- **Durdur:** Yeni yazmaları hemen keser.

### Pilot nasıl çalışır

- Çalışırken konuşur: ne anladığını, neye baktığını ve ne bulduğunu yazar. O an ne yaptığı sohbetin sonunda görünür.
- "Aranje et", "düzenle", "uzat" gibi isteklerde yalnız projedeki kendi parçalarınla çalışır. Yeni kanal açan plan bu isteklerde uygulanamaz.
- Pilot kendiliğinden beste yapmaz. Sen yeni bir parça istersen Suno bağlıyken sesi Suno'dan üretir, Suno yoksa ya da planın ses üretmeye yetmiyorsa parçayı kendisi MIDI olarak yazar. Hazır beat ve melodi üreteçleri hiçbir istekte kullanılamaz. Senin MIDI'lerini kopyalar ve düzeltir, kütüphanendeki hazır sesleri yerleştirebilir. Plan yeni kanal açacaksa kartta turuncu yazar.
- Pilot, yalnız Arrangement'ta duran kliplerini de çoğaltıp taşıyabilir. Bunu Pilot köprüsü yapar (aşağıda). Köprü bağlı değilse yalnız Session'daki klipleri dizer.

### Mono, küçültülmüş görünüm

Pilot'u küçültünce ekranda yalnız stüdyo kedisi Mono kalır.

- Bir kez tıkla: son yanıt ve tek satırlık mesaj alanı açılır. Aynı sohbet, aynı taslak. Enter gönderir, Esc kapatır ve odağı önceki pencereye verir.
- Çift tıkla veya balondaki büyütme düğmesine bas: ana pencere geri gelir. Görev çubuğundaki Pilot da aynı işi yapar.
- Sürükleyince yeri değişir ve saklanır.
- Onay bekleyen bir şey varsa balon bunu söyler; onay yalnız ana pencerede verilir.
- Fareyle üstüne gelince dans eder, fareyi çekince oturur. Müzik yoksa projenin temposunu kullanır. Otururken nefes alır, göz kırpar, kuyruğunu oynatır, arada bir bakınır. Windows'ta animasyonlar kapalıysa kımıldamaz.
- Live veya Pilot'un oynatıcısı çalarken ritme uyar. Konumu Live'dan saniyede bir okur; mikrofonu veya sistem sesini açmaz. Pilot'un oynatıcısında vuruş yalnız Live'dan alınmış kayıtta bilinir, diğer dosyalarda Mono dinler.
- ☰ menüsündeki **Küçültünce Mono'yu göster** işaretini kaldırırsan Mono çıkmaz; Pilot her zamanki gibi görev çubuğuna iner.
- Mono ve balonu hep üstte durur. **Üstte tut** ayarı yalnız ana pencereyi etkiler.

### Uzmanlık ve kitaplık

- Pakete gömülü uzmanlık dosyaları (kaynakta `skills` klasörü) Pilot'a bir işin nasıl yapılacağını anlatır: miks incelemesi, kick ve bas, EQ, vokal, davul, derinlik, seviyeler, aranjman, mastering öncesi denetim, mastering zinciri, ses yüksekliği, dinleme. Hepsi her konuşmada hazırdır; Pilot işe uyanı kullanır.
- Niş el kitapları (kaynakta `handbook` klasörü) türleri, 808 ve sub, groove, warp, yönlendirme, Live cihazları, faz, onarım, ses tasarımı, geçişler ve MIDI yazımını anlatır. Modele yalnız adları ve konuları gider; Pilot gereken bir ikisini o anda açar, böylece yanıtlar yavaşlamaz.
- Pilot ne yaptığını işlem günlüğünden bilir: açık sette uyguladığı planlar, dayanakları, eski ve yeni değerler ve geri alınanlar modele gider. Kitaplıktaki belgelerin adları da gider; içerikleri yalnız aranan kısa pasajlar olarak gider.
- Kitaplık, veri klasöründeki `Books` klasöründen okunur. `books.json` içinde künyesi olan PDF, Markdown ve TXT dosyaları açılışta bir kez dizinlenir. Biçimi: `[{"file":"kitap.pdf","title":"Ad","author":"Yazar","license":"Lisans","url":"Adres"}]`
- Kendi belgelerini **Kaynaklar** panelinden de ekleyebilirsin. Kullanma hakkın olduğunu onaylaman gerekir.
- Pilot aradığı kitabı ve yanıtın dayandığı kaynağı yazar. Belgenin tamamı buluta gitmez, yalnız bulunan kısa pasajlar gider.
- Kitaplar paketin içinde gelmez; her birinin lisansı ayrıdır.

### Planlar

Pilot büyük işlerde bütün adımları sırasıyla ve hedefiyle gösterir. **Planı uygula** dediğinde adımları tek tek yürütür, her adımdan önce seti yeniden denetler ve sonucu Live'dan okur. Bir adım kesinleşmezse kalanlar çalışmaz; yalnız locator gibi başka adımın dayanmadığı bir çağrının reddi planı durdurmaz.

- **Geri al**, Pilot'un eklediği kanal, cihaz ve klipleri kaldırır, değiştirdiği değerleri eski hâline getirir. Sonradan elle değiştirdiğin parçaya dokunmaz.
- Plan birden çok kanala dokunduysa **Kanalı geri al** yalnız o kanaldaki değişiklikleri kaldırır, gerisi kalır.
- **Ölçerek uygula**, tek izinle bölümü kaydeder, planı uygular, aynı bölümü yeniden kaydeder ve ikisini eşit yükseklikte karşılaştırır. Önceki hâl kaydedilemezse plan uygulanmaz. Kayıt bütün miksindir, tek kanalı ölçmez.
- Silme, üstüne yazma ve otomasyon gibi geri alınamayan adımlar **Planı uygula** düğmesinin hemen üstünde turuncu yazar. Onay tektir.
- Plan yarıda kalırsa veya iş aşamalıysa Pilot sıradaki planı kendisi hazırlar; "devam" yazman gerekmez. O plan da sen onaylamadan uygulanmaz.
- Denetimden geçmeyen plan sana gelmeden önce modele düzelttirilir.
- Live'ın ayrıca okutmadığı sonuçlar "Live işlemi tamamladığını bildirdi" diye gösterilir.

### Bağlantılar

Pilot'un tam çalışması için Ableton Live, Claude ve Gemini bağlı olmalı. Suno isteğe bağlıdır ve uyarıya girmez. Eksik varsa açılış ekranı hangisi olduğunu yazar; yanındaki **Bağlan** ya da ☰ menüsündeki **Bağlantılar** hepsini tek pencerede kurdurur. Hepsi bağlanınca uyarı kalkar.

### Suno

İsteğe bağlı. Suno yeni sesleri (riser, geçiş, perküsyon, doku) gerçek ses olarak üretir. Bağlamazsan Pilot istediğin yeni parçayı MIDI olarak yazar ve Live'ın sesleriyle çalar. Suno planın ses üretmeye yetmiyorsa Pilot bunu hatırlar ve aynı parçayı kendiliğinden MIDI planı olarak hazırlar; planını yükseltince yeniden bağlanman yeter.

**Bağlan** deyince tarayıcında Suno'nun giriş sayfası açılır, girişi orada yaparsın. Pilot parolanı görmez; yenileme anahtarı Windows Kimlik Bilgileri Yöneticisi'nde durur.

Projeye yeni bir şey istediğinde ("17. ölçüden önce bir riser koy") Pilot sohbete bir ses kartı koyar:

1. Kart Suno'ya gidecek tarifi, tempoyu, tonu ve sesin projedeki yerini gösterir. **Üret** demeden kredi harcanmaz.
2. Suno iki ses üretir, ikisini de karttan dinlersin. Karttaki kredi ikisinin toplamıdır.
3. **Projeye koy** sesi yeni bir kanala yerleştirir. Geri alma diğer planlardaki gibidir. İndirmek Suno indirme hakkı istiyorsa düğmede yazar.

Suno'ya yalnız tarif, ad, tempo ve ton gider; proje, kanal veya ses gitmez. Dosyalar `Müzik\Overtone Pilot\Suno` klasöründe durur ve Live onlara oradan bağlanır. Ses üretmek Suno Pro ya da Premier, yerleştirmek Live 12.0.5 ve sonrası ister. "Aranje et" gibi düzenleme işlerinde ses kartı çıkmaz. Kütüphaneni değiştirme izni istenmez. **Bağlantıyı kes** girişi bilgisayardan siler ve Suno'dan da geçersiz kılmasını ister.

### Claude anahtarı

**Bağlantılar** penceresine kendi Claude API anahtarını gir. Anahtar yalnız Windows Kimlik Bilgileri Yöneticisi'nde durur; ayar dosyasına ve günlüğe yazılmaz. Pilot ortam değişkenlerindeki anahtarları veya başka uygulamaların oturumunu kullanmaz. Anahtar yokken yalnız model özellikleri kapalıdır.

Varsayılan model `claude-opus-5-6`. Bu model API hesabında 30 günlük veri saklama ister; hesabın sıfır saklama kullanıyorsa Ayarlar'dan başka bir model seç.

### Çalışma hızı

İleti kutusunun solundaki **Hız** düğmesine her basışta sıradakine geçer, bir sonraki iletiden başlayarak geçerlidir. Ayarlar'da da durur.

- **Hızlı**: az okur, kısa yanıtlar. Sohbet, tek soru ve küçük değişiklikler için.
- **Dengeli**: günlük kullanım.
- **Özenli**: daha çok okur ve düşünür, daha uzun sürer. Büyük aranjman ve mastering için.

Hangi hızı seçersen seç, Pilot sen yazarken projeyi ve araç listesini önden okur; gönderince yalnız değişeni sorar. Okumaları model daha yazarken başlar. Uygulamayı açar açmaz yazdığın ilk ileti bağlantının kurulmasını bekler. Claude'a bağlantı yazmaya başlayınca açılır; gönderene kadar hiçbir metin gitmez.

Her yanıtın ne kadar sürdüğü, içeriği olmadan, günlük dosyasına `model:` satırı olarak yazılır.

Bölüm dinlemek her hızda gerçek zamanda sürer. Onay ve geri alma kuralları hızla değişmez; her yazmadan hemen önce set ve eski değer yeniden okunur.

Uygulama, açılışta hangi kodun hazırlandığını veri klasöründeki `startup` dosyasına not eder ve sonraki açılışta bunu öteki çekirdeklerde önden yapar. Kişisel bilgi içermez; silinirse yeniden oluşur.

#### Hızı ölçmek

`tests/olcum` hazır bir paketin kendi dosyalarıyla aynı işleri koşturur, böylece iki sürüm karşılaştırılabilir. EXE'yi görünmeyen ayrı bir masaüstünde, verinin bir kopyasıyla açar; Live'ı yalnız `canli` senaryosu ve açılış ölçümü okur, hiçbiri yazmaz ve Claude'a istek göndermez.

```powershell
dotnet build tests/olcum -c Release "-p:Pilot=$PWD\publish\win-x64" -o $env:TEMP\olcum
& $env:TEMP\olcum\Overtone.Pilot.Tests.exe acilis C:\veri-kopyasi "$PWD\publish\win-x64"
```

Senaryolar: `acilis`, `gonder`, `gonder-yazarak`, `plan`, `uygula`, `okuma`, `akis`, `kitaplik`, `pencere-oncesi`, `canli`. 0.2.19 ve öncesi `-p:DefineConstants=ONCE` ile derlenir.

### Pilot'un kulağı

Claude ses dinleyemez. Pilot sesi Google'ın Gemini modeline dinletir, duyduklarını projenle birlikte yorumlar.

1. Google AI Studio'dan bir Gemini API anahtarı al, **Bağlantılar** penceresinde Gemini satırına gir. Anahtar Windows Kimlik Bilgileri Yöneticisi'nde durur.
2. "Dinle" de ya da "miksim nasıl duyuluyor?" diye sor. Pilot ilgili ölçüleri Live'da çalıp dinler, kart çıkarmaz. Bir bölüm seçtiysen yalnız orayı dinler; bölümün yanındaki **Pilot'a dinlet** aynı işi tek dokunuşla yapar. WAV da bırakabilirsin.
3. Dinlerken çalan Live durur, açık kayıt kolları geçici olarak kapanıp sonunda geri açılır. Bölümün başında locator yoksa Pilot oraya bir an için locator koyup siler; Live başka türlü o noktadan çalmaya başlamaz. **Durdur** her an keser. Her seferinde sorulmasını istersen Ayarlar'dan **Ses Google'a gitmeden önce bana sor**'u aç.

- Google'a dosyanın kendisi değil, seçilen aralığın tek kanala indirilmiş bir kopyası gider. Yanında tempo ve soru gider; dosya adı, yol ve kanal listesi gitmez. Saklama kapalı istenir.
- Ücretsiz Gemini anahtarında Google gönderilen sesi ürünlerini geliştirmek için kullanabilir ve insanlar inceleyebilir. Faturalandırma açık projede kullanmaz. Yayınlanmamış müzik için faturalı anahtar kullan.
- Gemini sesi tek kanallı ve düşük çözünürlükte işler. Stereo genişlik, faz, kesin seviye ve en üst tizler için Pilot ölçümü esas alır.
- Bir dinleme en çok 400 saniye sürer. Önceki ve sonraki hâl birlikte, eşit yükseklikte dinletilir.
- Varsayılan model `gemini-helium`. Yoğunsa Pilot birkaç saniye arayla yeniden dener, olmazsa aynı anahtarla `gemini-3.8-flash` ve `gemini-3.5-flash-lite` modellerine geçer.

### Konuşarak kullanmak

İleti kutusundaki mikrofon düğmesine ya da **Ctrl+M**'ye bas ve konuş. Susunca sözün yazıya çevrilir ve yazmışsın gibi gider; düğmeye yeniden basarsan beklemeden bitirir, **Esc** vazgeçer. Gemini anahtarı ister.

- "Dur" ve "geri al" sesle de çalışır. Tek bir plan açıkken "uygula" demen onaydır. Birden fazla plan açıksa ya da planda geri alınamayan adım varsa Pilot kartın düğmesine basmanı ister.
- Mikrofon yalnız düğmeye basınca açılır; susunca, pencere küçülünce ve en geç bir dakikada kapanır. Ses yalnız bellekte tutulur, yazıya çevrilmesi için Google'a gider. İlk kullanımda bu bir kez söylenir.
- Yarım yazılmış bir iletin varsa sözün ona eklenir, sen göndermeden gitmez.
- Hoparlörden müzik çalarken bitişi anlayamayabilir; o zaman düğmeye yeniden bas.
- Yazıya çeviren model `gemini-transcribe-1`, yoğunsa `gemini-3.5-transcribe`.

### Buluta ne gider

İletin yazdığın anda gider. Gidenin tamamı sohbetteki **Modele gidenler** satırında durur. Göndermeden önce görüp onaylamak istersen Ayarlar'dan aç; ekran karesi bu ayardan bağımsız olarak her zaman sorulur. Özette mesajın, izinler, kanal adları ve değerleri, Arrangement klipleri, Live araç listesi, ölçümler, ilgili kısa pasajlar ve eklediysen tek ekran karesi bulunur. Model gerekirse kanalları, cihazları, klipleri, notaları ve Live tarayıcısını okuyabilir; bu okumalar sohbette görünür. Tarayıcı adresleri ve dosya yolları numarayla değiştirilir. Dosya yolları ve belgelerin tamamı bilgisayarında kalır. Ses Claude'a hiç gitmez; yalnız Gemini anahtarı ekleyip Pilot'a dinlettiğinde ya da mikrofon düğmesiyle konuştuğunda Google'a gider.

## Güvenlik kuralları

- Model çıktısı doğrudan çalışmaz. Uygulama hedefi, kilidi, aralığı ve eski değeri kendisi denetler.
- Yazmadan hemen önce set, kanal kimliği, sıra ve eski değer yeniden okunur. Biri değiştiyse işlem durur.
- Kayıtlı cihaz otomasyonu olan parametreye yazılmaz. Mikser otomasyonu okunamadığında senden onay ister.
- Zaman aşımında yazma tekrarlanmaz; önce Live'daki değer ve işlem kaydı okunur.
- Geri al, yalnız Pilot'un yazdığı ve sonradan değişmemiş değerleri geri yükler. Live'ın Ctrl+Z'sini kullanmaz.
- Klip aranjmana yerleştirilince Live imleci de oraya taşır. Geri al imleci eski yerine koyar; çalma sürüyorsa veya imleci sen taşıdıysan dokunmaz.
- Kilitli kanala hiçbir plan dokunamaz. Grup kanalı silinmez ve çoğaltılmaz.
- Toplu komut, genel geri alma ve seti kaydetme plana giremez.
- Bölüm kaydı gerçek zamanlıdır ve ayrıca izin ister. Transport çalıyorsa veya bir kanalın kayıt kolu açıksa başlamaz.

## Pilot köprüsü

Live'ın içinde çalışan küçük bir eklenti. Arrangement klibini warp, transpoze ve notalarıyla kopyalar, taşır, susturur; warp noktalarını ve Arrangement'taki MIDI notalarını düzenler; locator'ı siler, Live 12'de adını da yazar.

Pilot açılınca dosyaları Live'ın User Library'sinde `Remote Scripts\OvertonePilot` klasörüne kendisi koyar ve yeni sürümde yeniler. User Library'yi taşıdıysan yerini Live'ın ayarından okur.

Köprü yalnız bu bilgisayardan bağlanan ve anahtarı bilen programa yanıt verir; port ve anahtar her Live açılışında değişir. Pilot'u Windows'tan kaldırınca bu dosyalar da silinir. ZIP kullandıysan Live'da satırı "None" yap ve klasörü sil.

## Live sürümüne bağlı sınırlar

Pilot Live 11 Suite'te de çalışır; bağlanınca açılış ekranı bazı özelliklerin Live 12 istediğini yazar, Bağlantılar penceresi hangileri olduğunu sayar.

- Live 11'de cihazlar zincirin sonuna eklenir. Cihazı seçilen yere koyma, taşıma ve rack zinciri ekleme Live 12.3 ister.
- Dosyadan ses klibi oluşturma ve Suno sesini projeye koyma Live 12.0.5 ister. Live 11'de Suno bağlı olsa da kredi harcanmaz, yeni parçalar MIDI olarak yazılır.
- Simpler sesini değiştirme Live 12.4 ister.
- Live 11'de locator eklenir ama adı yazılamaz.
- Köprü yokken Arrangement'taki klip kopyalanamaz. Arrangement'ta doğrudan boş MIDI klibi açmak Live 12 ister.
- Klibin sıfırıncı vuruşuna otomasyon noktası yalnız Live bağlantısı bunu desteklediğini bildirdiğinde yazılır.
- Live seti dışarıdan kaydettirmez. Kaydetmek için Live'da Ctrl+S kullan.
- Fader dB karşılığı doğrulanamadığı için ses düzeyi 0–1 arasında ham değerle gösterilir ve dB ile değiştirilmez.

## Veriler

`%LOCALAPPDATA%\BeyondIQ Labs\Overtone Pilot` klasöründe ayarlar, işlem günlüğü, belge dizini ve uygulama günlüğü durur. Örnek ayar dosyası: `samples\settings.ornek.json`. Başka bir klasör kullanmak için `OVERTONE_PILOT_DATA` ortam değişkenini ver.

## Derleme

.NET SDK 10.0.4xx gerekir. Paket sürümleri `packages.lock.json` ile sabittir.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Betik testleri çalıştırır ve paketi `publish\win-x64` klasörüne üretir. `-SkipTests` yalnız paketler, `-Zip` paylaşılacak ZIP dosyasını, `-Setup` kurulum dosyasını da üretir. `installer\test.ps1` kurulumu gerçekten kurup güncelleyerek ve kaldırarak dener. `v0.2.30` gibi bir etiket gönderilince GitHub aynı betikle paketi derleyip Releases sayfasına koyar. `-Live`, açık Live setini salt okunur sınayan testi de ekler.

Yeni sürümden önce gerçek Live'da yazma denemesi: Live'da yeni, boş bir set aç (istersen `Pilot Deneme` adıyla kaydet), sonra `.\build.ps1 -LiveYazma` çalıştır. Deneme kanal, cihaz, klip, aranjman ve mastering zinciri kurup hepsini geri alır. Her yazmadan önce açık set yeniden okunur; başka bir kayıtlı proje, içi dolu bir set ya da deneme sürerken açılan yeni bir set ise hiçbir şey yazılmaz. Çalma, kayıt ve kaydetme kapalıdır.

## Testler

| Grup | Ne sınar | Nasıl çalışır |
|---|---|---|
| `Adaptor` | Yürütücü, araç planları, bağlantı, kayıt, model katmanı, bilgi tabanı, kabul senaryoları | Bellekte çalışan sahte Live ve sahte HTTP |
| `Kitaplik` | Gerçek kitaplıkta 40 İngilizce ve Türkçe soruyla aramanın doğru yeri bulması | `OVERTONE_BOOKS=<books.json bulunan klasör>` |
| `YerelWav` | Sessiz, mono, farklı seviyeli ve uzun dosya ölçümü | Kurulu sunucu, Live'a çağrı yok |
| `GercekLive` | Açık setin salt okunur incelemesi | `OVERTONE_LIVE=1` |
| `GercekLiveYazma` | Yalnız kaydedilmemiş ya da `Pilot Deneme` adlı boş sette kanal, cihaz, klip, aranjman ve mastering zinciri yazıp hepsini geri alma | `build.ps1 -LiveYazma` |
| `GercekEkran` | Test penceresinden tek kare ve tek tıklama | `OVERTONE_SCREEN=1`, kısa süre fareyi kullanır |

## Klasörler

- `src/Overtone.Pilot.Core`: bağlantı, ölçüm, yürütücü, model sağlayıcısı, bilgi tabanı, ekran.
- `src/Overtone.Pilot.App`: WPF arayüzü.
- `prompts`: sürüm takibindeki sistem talimatı ve yanıt kuralları. `skills`: temel uzmanlık dosyaları. `handbook`: istenince açılan niş el kitapları.
- `tests`: otomatik testler. `samples`: örnek ayar ve belge.

Metinler `src/Overtone.Pilot.Core/Localization` klasöründeki `strings.<dil>.json` dosyalarındadır. Yeni dil için aynı anahtarlarla bir dosya eklemek yeterlidir; ayarlarda kendiliğinden görünür. Mono'nun çizimleri `src/Overtone.Pilot.App/Assets/Mono` klasöründedir.

## Arkasındaki emek

Pilot basit bir istekle başladı: hazır beat basan bir robot değil, odada gerçekten bir ses mühendisi varmış hissi. Oraya varmak için gerçek müzik projelerinin başında neyin yanlış hissettirdiğine bakıldı ve sürüm sürüm düzeltildi.

Bugüne kadar içine girenler:

- **436 otomatik test** ve köprü için 19 test daha: yinelenen kanal adları, kilitli hedefler, yarım kalan planlar, zaman aşımı, seçici geri alma.
- Uygulama, köprü ve testlerle birlikte **yaklaşık 19 bin satır** kod.
- Kick ve bastan faza, groove'dan mastering'e ve Live kullanımına **49 uzmanlık kılavuzu**.
- **11 arayüz dili.**
- **Ölçülmüş hız.** Üç seçenekli planın denetimi gerçek bir Live setinde 1,15 saniyeden 0,37 saniyeye indi.
- Poz poz çizilmiş, kendi küçük hareketleri olan ve tempoya göre dans eden **Mono**.
- Belki hiç fark etmeyeceğin ayrıntılar için onlarca tur; yarım piksel kaymış bir artı işareti gibi.

Overtone Pilot'u BeyondIQ Labs'te Denizhan Özgün tasarlıyor ve yönetiyor; uygulama Claude Code ile birlikte geliştiriliyor. Başkalarının emeği de var: kullanılan bütün açık kaynak projeler [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.txt) dosyasında adlarıyla yazar.

## Katkı ve iletişim

Hata bildirimi, fikir, kod, çeviri ve ses mühendisliği bilgisi; hepsi hoş gelir. Programcı olman gerekmez. [CONTRIBUTING.md](CONTRIBUTING.md#türkçe) nasıl başlayacağını anlatır. Sohbet etmek, soru sormak ve fikir paylaşmak için **[Discord](https://discord.gg/TgUDGkwETA)** sunucumuza gel. Yazmak istersen: [contact@beyondiqlabs.com](mailto:contact@beyondiqlabs.com)

## Lisans

[MIT](LICENSE). Overtone Pilot'u BeyondIQ Labs geliştirir. Bağımsız bir projedir; Ableton, Anthropic, Google veya Suno ile bağlantısı yoktur.
