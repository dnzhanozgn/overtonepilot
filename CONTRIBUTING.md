# Contributing to Overtone Pilot

[Türkçe](#türkçe)

Thank you for wanting to help. Questions and ideas: [Discord](https://discord.gg/TgUDGkwETA). Private reports: [contact@beyondiqlabs.com](mailto:contact@beyondiqlabs.com).

## Ways to help

- **Report a problem.** Open an issue with your Live version, Pilot version, what you asked, what you expected and what happened. Never paste API keys, and remove private project names from logs and screenshots.
- **Share what you know.** `skills` holds the core engineering guides and `handbook` the specialised ones. They are short Markdown files. Write in your own words, use numbers you can stand behind, and don't copy from books or manuals.
- **Translate.** Interface texts are in `src/Overtone.Pilot.Core/Localization/strings.<language>.json`. Corrections from native speakers are especially welcome. A new language is one new file with the same keys.
- **Write code.** For anything larger than a small fix, open an issue first so we can agree on the direction.

## Working on the code

You need Windows and the .NET 10 SDK.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This runs the tests and creates `publish\win-x64`. Most tests use a simulated Live, so you need neither Live nor an API key. The WAV measurement tests are skipped when no local Live server is installed.

1. Fork the repository and create a branch.
2. Keep the change focused and add a test for new behaviour.
3. Run the tests.
4. Open a pull request that says what changes for the user and how you checked it.

## Rules we don't bend

- Nothing changes in the user's set without an approved plan, except the temporary recording track Pilot uses to listen.
- Model output is never executed directly. The app checks target, lock, range and old value.
- Pilot doesn't claim to have heard, read or done something it hasn't.
- Keys are never logged, and project audio never leaves the computer without the user connecting a listening service.
- Never test writing on a real music project. Use the simulated Live or an empty, unsaved set.
- Keep the interface simple.

Found a security problem? Please email us instead of opening a public issue.

By contributing, you agree that your work is released under the [MIT License](LICENSE).

---

## Türkçe

Yardım etmek istediğin için teşekkürler. Soru ve fikirler için: [Discord](https://discord.gg/TgUDGkwETA). Özel bildirimler için: [contact@beyondiqlabs.com](mailto:contact@beyondiqlabs.com)

- **Sorun bildir:** Live ve Pilot sürümünü, ne istediğini, ne beklediğini ve ne olduğunu yazıp issue aç. API anahtarı paylaşma, özel proje adlarını sil.
- **Bildiğini paylaş:** `skills` ve `handbook` klasörlerindeki kılavuzlar kısa Markdown dosyalarıdır. Kendi cümlelerinle yaz, kitaplardan kopyalama.
- **Çevir:** Arayüz metinleri `src/Overtone.Pilot.Core/Localization` klasöründedir. Ana dili olanların düzeltmeleri çok değerli.
- **Kod yaz:** Küçük düzeltmeden büyük işler için önce issue aç. Fork'la, dal aç, test ekle, `build.ps1` ile testleri çalıştır ve pull request gönder.

Değişmeyen kurallar: onaysız yazma yok (dinlerken açılan geçici kayıt kanalı dışında), model çıktısı doğrudan çalışmaz, anahtarlar günlüğe yazılmaz, yazma denemeleri gerçek projede yapılmaz. Güvenlik sorunlarını herkese açık issue yerine e-postayla bildir.
