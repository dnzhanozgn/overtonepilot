using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Screen;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Overtone.Pilot.Tests;

[Trait("Kategori", "Adaptor")]
public sealed class LibraryTests : IDisposable
{
    private readonly TempDir _d = new();
    private readonly Library _l;
    public LibraryTests() => _l = new(_d.File("k.db"));
    public void Dispose() { _l.Dispose(); _d.Dispose(); }

    [Fact]
    public async Task Markdown_txt_ve_pdf_bolum_ve_sayfayla_bulunur()
    {
        File.WriteAllText(_d.File("mix.md"), "# Giriş\nMerhaba.\n\n## Kick ve bas\nKick ile bası ayırmak için önce seviyeyi dengele. İkisini birlikte dinle.\n\n## Vokal\nSibilansı azalt.");
        File.WriteAllText(_d.File("not.txt"), "Reverb kuyruğu nakaratta kısa kalsın.");
        var b = new PdfDocumentBuilder();
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        b.AddPage(PageSize.A4).AddText("Cover page.", 12, new PdfPoint(50, 700), font);
        b.AddPage(PageSize.A4).AddText("Sidechain compression opens room for the kick.", 12, new PdfPoint(50, 700), font);
        File.WriteAllBytes(_d.File("kitap.pdf"), b.Build());
        foreach (var f in new[] { "mix.md", "not.txt", "kitap.pdf" }) await _l.AddAsync(_d.File(f), true, default);

        var kick = _l.Search("KICK'le bası ayır")[0];
        Assert.Equal(("mix.md", "Kick ve bas"), (kick.Document, kick.Heading));
        Assert.Contains("Kick ve bas", kick.Citation);
        Assert.Equal(2, _l.Search("sidechain")[0].Page);
        Assert.Equal("not.txt", _l.Search("nakarat kuyruk")[0].Document);
        Assert.Equal(3, _l.Documents().Count);

        // Aynı dosya yeniden eklenince ikiye katlanmaz; silinen belge aramadan düşer.
        await _l.AddAsync(_d.File("not.txt"), true, default);
        Assert.Equal(3, _l.Documents().Count);
        _l.Remove(_l.Documents().Single(x => x.Title == "mix.md").Id);
        Assert.DoesNotContain(_l.Search("kick bası"), p => p.Document == "mix.md");
        Assert.True(File.Exists(_d.File("mix.md")));
    }

    [Fact]
    public async Task Hak_beyani_metin_ve_bicim_denetlenir()
    {
        File.WriteAllText(_d.File("a.txt"), "metin");
        File.WriteAllText(_d.File("bos.txt"), "");
        File.WriteAllText(_d.File("a.docx"), "x");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _l.AddAsync(_d.File("a.txt"), false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => _l.AddAsync(_d.File("bos.txt"), true, default));
        await Assert.ThrowsAsync<NotSupportedException>(() => _l.AddAsync(_d.File("a.docx"), true, default));
        Assert.Empty(_l.Documents());
    }

    [Theory]
    [InlineData("\"; DROP TABLE passages; --")]
    [InlineData("kick* OR (bas NEAR")]
    [InlineData("???")]
    public void Arama_sozdizimi_calistirilmaz(string q) => Assert.Empty(_l.Search(q));

    [Fact]
    public void Proje_tercihi_duzenlenir_silinir_ve_projeye_ozeldir()
    {
        _l.SavePreference("p1", "Davulu kısma");
        _l.SavePreference("p2", "Başka");
        var p = Assert.Single(_l.Preferences("p1"));
        _l.SavePreference("p1", "Davulu sıkıştırma", p.Id);
        Assert.Equal("Davulu sıkıştırma", _l.Preferences("p1")[0].Text);
        _l.DeletePreference(p.Id);
        Assert.Empty(_l.Preferences("p1"));
        Assert.Single(_l.Preferences("p2"));
    }
}

[Trait("Kategori", "Adaptor")]
public sealed class ScreenTests
{
    private sealed class Host : IScreenHost
    {
        public WindowBounds? Now = new(100, 100, 800, 600);
        public nint Front = 7, Hit = 7;
        public bool CanActivate = true;
        public List<(int, int)> Clicks = [];
        public Action? OnActivate;
        public IReadOnlyList<WindowRef> Windows() => [];
        public CapturedWindow Capture(WindowRef w) => new(w, Now!.Value, []);
        public WindowBounds? Bounds(nint w) => Now;
        public bool Activate(nint w) { OnActivate?.Invoke(); return CanActivate; }
        public nint Foreground() => Front;
        public nint WindowAt(int x, int y) => Hit;
        public void Click(int x, int y) => Clicks.Add((x, y));
    }

    private static Task<ScreenActionResult> Click(Host h, int x = 10, int y = 20, bool approved = true, Func<bool>? stopped = null)
    {
        var frame = new CapturedWindow(new(7, "Eklenti", 1), new(100, 100, 800, 600), []);
        return new ScreenActions(h) { SettleDelay = TimeSpan.Zero }.ClickAsync(frame, x, y, approved, stopped ?? (() => false), default);
    }

    [Fact]
    public async Task Onayli_tek_tiklama_pencere_konumuna_cevrilir()
    {
        var h = new Host();
        Assert.True((await Click(h)).Done);
        Assert.Equal((110, 120), Assert.Single(h.Clicks));
    }

    [Fact]
    public async Task Onay_odak_konum_ve_durdur_tiklamayi_engeller()
    {
        var h = new Host();
        Assert.False((await Click(h, approved: false)).Done);
        Assert.False((await Click(h, x: 800)).Done);
        Assert.False((await Click(h, stopped: () => true)).Done);
        Assert.False((await Click(new Host { Front = 9 })).Done);
        Assert.False((await Click(new Host { Hit = 9 })).Done);
        Assert.False((await Click(new Host { CanActivate = false })).Done);
        Assert.False((await Click(new Host { Now = null })).Done);
        h.OnActivate = () => h.Now = new(0, 0, 800, 600);
        Assert.False((await Click(h)).Done);
        Assert.Empty(h.Clicks);
    }

    [Fact]
    public void Kare_modelin_kucultmeyecegi_boyuta_iner()
    {
        Assert.Equal((800, 600), ImageFit.Fit(800, 600));
        var (w, h) = ImageFit.Fit(2560, 1440);
        Assert.True(w <= 1568 && (w + 27) / 28 * ((h + 27) / 28) <= 1568);
        Assert.Equal(16.0 / 9, (double)w / h, 1);
    }
}

[Trait("Kategori", "Adaptor")]
public sealed partial class InfrastructureTests
{
    [Fact]
    public void Anahtar_yalniz_kimlik_yoneticisinde_durur_ve_silinir()
    {
        var store = new WindowsCredentialStore("BeyondIQ Labs/Overtone Pilot/otomatik test");
        try
        {
            store.Save("test-degeri-ı");
            Assert.Equal("test-degeri-ı", store.Read());
        }
        finally { store.Delete(); }
        Assert.Null(store.Read());
        store.Delete();
    }

    [Fact]
    public void Gunluk_anahtari_maskeler()
    {
        using var d = new TempDir();
        new PilotLog(d.File("l.log")).Write("hata sk-ant-api03-ABC_def-123 son");
        var t = File.ReadAllText(d.File("l.log"));
        Assert.DoesNotContain("ABC_def", t);
        Assert.Contains("sk-ant-***", t);
    }

    [Fact]
    public void Ayar_dosyasinda_anahtar_alani_yoktur_ve_bozuk_dosya_acilisi_engellemez()
    {
        using var d = new TempDir();
        new PilotSettings { Model = "claude-sonnet-5-6" }.Save(d.File("s.json"));
        Assert.Equal("claude-sonnet-5-6", PilotSettings.Load(d.File("s.json")).Model);
        Assert.DoesNotContain("key", File.ReadAllText(d.File("s.json")), StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(d.File("s.json"), "{bozuk");
        Assert.Equal("claude-opus-5-6", PilotSettings.Load(d.File("s.json")).Model);
    }

    [GeneratedRegex("""(?:L\.[TF]\(|s:T |LocKey = )"?([a-z]+\.[A-Za-z0-9]+)(?=["}, ])""")] private static partial Regex Key();
    [GeneratedRegex("""(?<=")(?:ui|status|track|section|feature|kind|step|unit|proposal|plan|exec|undo|measure|record|role|ab|model|kb|screen|metric|band|basis|journal|inspect|live|mcp)\.[A-Za-z]\w+(?=")""")] private static partial Regex Quoted();

    /// <summary>Eksik anahtar ekranda [anahtar] diye görünürdü.</summary>
    [Fact]
    public void Kullanilan_her_metin_anahtari_dil_dosyasinda_var()
    {
        var src = Path.GetFullPath(Path.Combine(FakeLive.SourceDir(), "..", "..", "src"));
        var used = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(p => p.EndsWith(".cs") || p.EndsWith(".xaml")).Where(p => !p.Contains(@"\obj\") && !p.Contains(@"\bin\"))
            .SelectMany(p => { var t = File.ReadAllText(p); return Key().Matches(t).Select(m => m.Groups[1].Value).Concat(Quoted().Matches(t).Select(m => m.Value)); }).ToHashSet();
        // Ön ekler aşağıda enum adlarıyla tamamlanır; diğer üçü dosya ve alan adı.
        used.ExceptWith(["ui.start", "ui.state", "a.Range", "source.Range", "journal.jsonl"]);
        Assert.True(used.Count > 200, used.Count.ToString());
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Execution.JournalStatus>()) used.Add("journal." + x);
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Execution.StepKind>()) used.Add("kind." + x);
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Live.Feature>()) used.Add("feature." + x);
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Audio.AudioRole>()) used.Add("role." + x);
        foreach (var x in Enum.GetNames<App.ViewModels.StartAction>()) used.Add("ui.start" + x);
        foreach (var x in Enum.GetNames<App.ViewModels.ProposalState>().Where(x => x != "Open")) used.Add("ui.state" + x);
        foreach (var x in new[] { "sub", "bass", "low_mid", "mid", "upper_mid", "highs", "air" }) used.Add("band." + x);
        foreach (var x in new[] { "session_data", "measurement", "user_heard", "source_quote", "hypothesis" }) used.Add("basis." + x);
        Assert.Empty(used.Where(k => !L.BaseStrings.ContainsKey(k)).Order());
    }
}
