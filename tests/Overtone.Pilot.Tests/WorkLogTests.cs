using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Tests;

[Trait("Kategori", "Adaptor")]
public sealed class WorkLogTests
{
    private static readonly SetIdentity Now = new("s2", @"C:\setler\parca.als", "parca");

    private static ActionRecord Did(int minute, string plan, SetIdentity set, JournalStatus status = JournalStatus.Verified, string? note = null) =>
        new(Guid.NewGuid().ToString("N"), plan, new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero).AddMinutes(minute), set, plan, "set_device_parameter", new JsonObject(), "Pad süz", "Hi Pass 37.9 Hz → 110 Hz", [], status, note) { Basis = "kitap. Pad altı kalabalık. Kitap: Mixing Audio, s. 29." };

    [Fact]
    public void Yalniz_bu_setin_kaydi_gider_onceki_oturum_ve_hata_belli_olur()
    {
        var log = WorkLog.For(Now, [], [
            Did(0, "Eski iş", new("s1", @"c:\SETLER\parca.als", "parca")),
            Did(1, "Başka proje", new("s1", @"C:\setler\baska.als", "baska")),
            Did(60, "Yeni iş", Now), Did(60, "Yeni iş", Now, JournalStatus.NotApplied, "cihaz yok")]);
        Assert.Contains("\"Eski iş\"", log);
        Assert.Contains("1 adım, önceki oturumda", log);
        Assert.DoesNotContain("Başka proje", log);
        Assert.Contains("2 adım | dayanak: kitap. Pad altı kalabalık. Kitap: Mixing Audio, s. 29.", log);
        Assert.Contains("| uygulanmadı: cihaz yok", log);
        // Kaydedilmemiş iki ayrı set birbirine karışmaz.
        Assert.Equal("Bu sette henüz hiçbir şey değiştirmedin.", WorkLog.For(new("s9", null, null), [], [Did(0, "Eski iş", new("s1", null, null))]));
    }

    [Fact]
    public void Uzun_gecmis_kisalir_ama_hicbir_plan_kaybolmaz()
    {
        var log = WorkLog.For(Now, [], [.. Enumerable.Range(0, 20).SelectMany(p => Enumerable.Range(0, 30).Select(_ => Did(p * 60, $"Plan {p:00}", Now, p == 3 ? JournalStatus.Undone : JournalStatus.Verified)))]);
        Assert.All(Enumerable.Range(0, 20), p => Assert.Contains($"\"Plan {p:00}\"", log));
        Assert.Contains("30 geri alındı", log);
        Assert.InRange(log.Split('\n').Count(l => l.StartsWith("- ")), 60, 90);
    }

    [Fact]
    public void Gunluk_dayanagi_diskte_korur_eski_kayitlar_da_okunur()
    {
        using var d = new TempDir();
        var path = d.File("eylem.jsonl");
        new ActionJournal(path).Record(Did(0, "Plan", Now));
        Assert.StartsWith("kitap.", new ActionJournal(path).Items.Single().Basis);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Basis\"", "\"Bilinmeyen\""));
        Assert.Null(new ActionJournal(path).Items.Single().Basis);
    }

    [Theory]
    [InlineData("3:1", "3.00 : 1", true)]
    [InlineData("inf:1", "inf : 1", true)]
    [InlineData("1:2", "1 : 2.00", true)]
    [InlineData("4:1", "3.00 : 1", false)]
    [InlineData("3:1", "1 : 3.00", false)]
    [InlineData("3:1", "3 dB", false)]
    [InlineData("-inf dB", "-inf dB", true)]
    [InlineData("250 Hz", "0.25 kHz", true)]
    public void Ayni_deger_farkli_yazilsa_da_aynidir(string want, string live, bool same) => Assert.Equal(same, DisplayValue.Close(want, live));

    [Fact]
    public async Task Istek_sozu_kitapta_konu_sanilmaz()
    {
        using var d = new TempDir();
        using var l = new Overtone.Pilot.Core.Knowledge.Library(d.File("k.db"));
        File.WriteAllText(d.File("a.txt"), "The cinema projector and its projection lamp are described here in some detail for theatre owners and their staff.");
        File.WriteAllText(d.File("b.txt"), "Mixing is about balance. Set the levels first and only then reach for an equalizer or a compressor on the tracks.");
        await l.AddAsync(d.File("a.txt"), true, default);
        await l.AddAsync(d.File("b.txt"), true, default);
        Assert.Equal(["b.txt"], l.Search("projenin mixini değerlendir").Select(p => p.Document));
        Assert.Contains("a.txt", l.Search("projector lamp").Select(p => p.Document));
    }

    [Fact]
    public void Talimat_gonderilen_butun_bolumleri_anlatir()
    {
        foreach (var tag in (string[])["araclar", "sen", "hedef", "izinler", "inceleme", "proje_verisi", "notalar", "olcumler", "yaptiklarin", "son_islem", "kaynak_alintilari", "dil", "ekran", "plan_denetimi", "yanitsiz_mesaj", "uygulama_notu", "kullanici_mesaji"])
            Assert.Contains($"<{tag}>", SystemPrompt.Protocol);
    }
}
