**Download [OvertonePilot-Setup.exe](https://github.com/dnzhanozgn/overtonepilot/releases/latest/download/OvertonePilot-Setup.exe), open it and choose Install.** It installs for your account only. No administrator rights and no .NET needed.

**Windows may warn you.** The app is not code-signed yet, so SmartScreen can say "Windows protected your PC". If you downloaded it from this page and want to run it, choose **More info**, then **Run anyway**. You can check the file against the SHA-256 below first.

**New in 0.2.31**
- Fixed: undoing a plan that routed your existing tracks to a new bus could leave them on "Sends Only", so they no longer reached the main output. They now go back to their old output before the bus is removed.
- Fixed: a track used as a sidechain source could not be undone.
- A bus that another track still sends its sound to is no longer removed by Undo.
- A MIDI track without an instrument makes no sound to route. Pilot now says so before the plan starts instead of stopping halfway.
- When you undo a clip whose automation stays in the Arrangement, Pilot names the lane.
- The new controls were tried in Ableton Live 12.4.17, then undone, and the set was compared with its starting state.

Since 0.2.30, ten guides teach Pilot how to work in Live. It can add returns with their effect and sends, and undo sidechain, routing, device moves and new automation.

Since 0.2.29 you can talk to Pilot. Press the microphone or Ctrl+M. Needs a Gemini key.

Since 0.2.28, Live 11 Suite is supported too. Pilot tells you which features need Live 12.

Since 0.2.27, everything Live needs comes with Pilot; you only select **OvertonePilot** once in Live's MIDI settings.

**You also need** Windows 10 or 11 x64, Ableton Live 11 or 12 Suite (some features need 12) and your own Claude API key. Gemini and Suno are optional. API usage is billed to you by each provider.

This is an early version in active testing. Work on a copy of your set. The ZIP below is the same app as a portable folder.

Questions and bugs: [Discord](https://discord.gg/TgUDGkwETA) or [Issues](https://github.com/dnzhanozgn/overtonepilot/issues).

---

### Türkçe

**[OvertonePilot-Setup.exe](https://github.com/dnzhanozgn/overtonepilot/releases/latest/download/OvertonePilot-Setup.exe) dosyasını indir, aç ve Kur de.** Yalnız senin hesabına kurulur. Yönetici izni ve .NET gerekmez.

**Windows uyarabilir.** Uygulama henüz dijital olarak imzalı değil, bu yüzden SmartScreen "Windows kişisel bilgisayarınızı korudu" diyebilir. Dosyayı bu sayfadan indirdiysen ve açmak istiyorsan **Ek bilgi**, sonra **Yine de çalıştır** de. Önce aşağıdaki SHA-256 ile dosyayı doğrulayabilirsin.

**0.2.31 ile gelenler**
- Düzeltildi: mevcut kanallarını yeni bir bus'a yönlendiren plan geri alınınca kanallar "Sends Only"da kalabiliyor, ana çıkışa ses vermiyordu. Artık bus silinmeden önce eski çıkışlarına dönüyorlar.
- Düzeltildi: sidechain kaynağı olan kanal geri alınamıyordu.
- Başka bir kanalın hâlâ ses gönderdiği bus, Geri al ile silinmiyor.
- Çalgısı olmayan MIDI kanalından yönlendirilecek ses çıkmaz. Pilot bunu artık plan başlamadan söylüyor, yarıda durmuyor.
- Geri alınan klibin otomasyonu Arrangement'ta kalıyorsa Pilot hangi çizgi olduğunu söylüyor.
- Yeni kontroller Ableton Live 12.4.17'de denendi, geri alındı ve set başlangıç hâliyle karşılaştırıldı.

0.2.30'dan beri on kılavuz Pilot'a Live'ı kullanmayı öğretiyor. Pilot return'ü efekti ve send'leriyle kurar; sidechain, yönlendirme, cihaz taşıma ve yeni otomasyon geri alınabilir.

0.2.29'dan beri Pilot'la konuşabilirsin. Mikrofona ya da Ctrl+M'ye bas. Gemini anahtarı ister.

0.2.28'den beri Live 11 Suite de destekleniyor. Pilot hangi özelliklerin Live 12 istediğini söyler.

0.2.27'den beri Live'ın ihtiyacı olan her şey Pilot'la gelir; yalnız bir kez Live'ın MIDI ayarlarında **OvertonePilot**'u seçersin.

**Ayrıca gerekenler:** Windows 10 veya 11 x64, Ableton Live 11 veya 12 Suite (bazı özellikler 12 ister) ve kendi Claude API anahtarın. Gemini ve Suno isteğe bağlı. API kullanımını her sağlayıcı sana faturalar.

Bu, hâlâ test edilen erken bir sürüm. Setinin bir kopyasında çalış. Aşağıdaki ZIP aynı uygulamanın kurulmadan çalışan hâli.
