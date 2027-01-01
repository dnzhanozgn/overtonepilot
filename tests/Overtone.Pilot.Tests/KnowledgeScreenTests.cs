using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Execution;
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
        Assert.Equal(("mix.md", "Giriş › Kick ve bas"), (kick.Document, kick.Heading));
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

    /// <summary>Hazır kitaplık bir kez dizinlenir; silinen kitap geri gelmez, künyesi klasörün dışını gösteremez, okunamayan dosya atlanır.</summary>
    [Fact]
    public async Task Hazir_kitaplik_kunyesiyle_dizinlenir()
    {
        var folder = Directory.CreateDirectory(_d.File("Books")).FullName;
        void Book(string f, string text) => File.WriteAllText(Path.Combine(folder, f), text);
        Book("eq.md", "# Equalizer\nCutting low mids removes mud from a dense mix. Boost gently and compare at matched loudness.");
        Book("comp.md", "# Compression\nA slow attack lets the transient through while a fast release brings up the body.");
        File.WriteAllText(_d.File("disarida.md"), "# Outside\nThis file must never be indexed by the shelf.");
        Book(Library.Manifest, """[{"file":"eq.md","title":"EQ Handbook","author":"A. Writer","license":"CC BY 4.0"},{"file":"comp.md","title":"Compression Notes"},{"file":"../disarida.md","title":"X"},{"file":"yok.pdf","title":"Y"}]""");
        Assert.Equal(2, await _l.SyncBooksAsync(folder, null, default));
        Assert.Equal(("EQ Handbook", "A. Writer", "CC BY 4.0"), _l.Documents().Select(x => (x.Title, x.Author, x.License)).Last());
        Assert.Equal(0, await _l.SyncBooksAsync(folder, null, default));
        // Türkçe sorgu İngilizce kitabı bulur.
        Assert.Equal("EQ Handbook", _l.Search("çamurlu alt orta frekansları temizle")[0].Document);
        _l.Remove(_l.Documents().First(x => x.Title == "EQ Handbook").Id);
        Assert.Equal(0, await _l.SyncBooksAsync(folder, null, default));
        Assert.Single(_l.Documents());
        // Elle yeniden eklenirse silinmiş sayılmaz.
        await _l.AddAsync(Path.Combine(folder, "eq.md"), true, default);
        Assert.Equal(2, _l.Documents().Count);
        Assert.Equal(0, await new Library(_d.File("bos.db")).SyncBooksAsync(_d.File("yok"), null, default));
    }

    /// <summary>Önceki sürümün dosyası açılınca belgeler ve tercihler durur, arama yeni dizinde çalışır.</summary>
    [Fact]
    public void Eski_kitaplik_dosyasi_yukseltilir()
    {
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_d.File("eski.db")};Pooling=False"))
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = """
                CREATE TABLE documents(id INTEGER PRIMARY KEY, title TEXT NOT NULL, path TEXT NOT NULL UNIQUE, added TEXT NOT NULL);
                CREATE TABLE passages(id INTEGER PRIMARY KEY, document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE, heading TEXT NOT NULL, page INTEGER, body TEXT NOT NULL);
                CREATE TABLE preferences(id INTEGER PRIMARY KEY, project TEXT NOT NULL, body TEXT NOT NULL);
                INSERT INTO documents VALUES(1,'eski.txt','C:\eski.txt','2026-01-01T00:00:00+00:00');
                INSERT INTO passages VALUES(1,1,'Reverb',3,'Use a short predelay to keep the vocal in front.');
                INSERT INTO preferences VALUES(1,'p','Vokal önde');
                """;
            c.ExecuteNonQuery();
        }
        for (var i = 0; i < 2; i++)
        {
            using var l = new Library(_d.File("eski.db"));
            Assert.Equal(("eski.txt", 3), (l.Search("predelay vocal")[0].Document, l.Search("predelay vocal")[0].Page));
            Assert.Equal("Vokal önde", l.Preferences("p").Single().Text);
        }
    }

    [Fact]
    public void Uzmanlik_dosyalari_okunur_ve_ne_zaman_acilacagini_soyler()
    {
        Assert.Equal(12, Skills.All.Count);
        Assert.All(Skills.All, s => { Assert.True(s.When.Length > 20, s.Name); Assert.True(s.Text.Length > 800, s.Name); });
        // Hepsi sistem talimatının önbellekli kısmında gider; model dosya açmak için ayrı bir tur harcamaz.
        Assert.All(Skills.All, s => Assert.Contains(s.Text, Overtone.Pilot.Core.Assistant.SystemPrompt.Expertise));
    }

    /// <summary>El kitaplarının yalnız adı ve konusu her iletiyle gider; metni istenince, kitaplık olmadan ve beklemeden açılır.</summary>
    [Fact]
    public void El_kitaplari_istenince_acilir_talimati_sisirmez()
    {
        var prompt = Overtone.Pilot.Core.Assistant.SystemPrompt.Expertise;
        Assert.True(Skills.Guides.Count >= 27);
        Assert.Empty(Skills.Guides.Select(g => g.Name).Intersect(Skills.All.Select(s => s.Name)));
        Assert.All(Skills.Guides, g =>
        {
            Assert.True(g.When.Length > 20, g.Name);
            Assert.InRange(g.Text.Length, 1200, 4000);
            Assert.Contains($"- {g.Name}: {g.When}", prompt);
            Assert.DoesNotContain(g.Text, prompt);
            Assert.Contains(g.Text, Skills.Open([g.Name]));
        });
        var two = Skills.Open(["808-and-sub", " Midi-Writing ", "yok-boyle"]);
        Assert.Contains("[808-and-sub]", two);
        Assert.Contains("[midi-writing]", two);
        Assert.Contains("[yok-boyle] adında el kitabı yok", two);
        Assert.Contains("midi-writing", Skills.Open([]));
        Assert.Equal(4, Skills.Open([.. Skills.Guides.Take(6).Select(g => g.Name)]).Split("\n\n[").Length);
    }

    /// <summary>Pencere kitaplığı ve günlükleri beklemeden açılır; ilk isteyen eksiksiz sonucu alır.</summary>
    [Fact]
    public async Task Kitaplik_ve_gunlukler_arkada_acilir()
    {
        File.WriteAllText(_d.File("a.txt"), "Sidechain compression clears the low end for the kick drum in a dense mix.");
        using (var l = new Library(_d.File("arka.db"))) await l.AddAsync(_d.File("a.txt"), true, default);
        using (var l = new Library(_d.File("arka.db"), true))
        {
            Assert.Equal(1, Assert.Single(l.Documents()).Passages);
            Assert.Single(l.Search("sidechain kick"));
        }
        var e = new JournalEntry("1", DateTimeOffset.Now, new("s", null, null), new(StepKind.TrackPan, "s1:1", 0, "Kick"), "p", 0, null, 0.1, null, JournalStatus.Verified, 0.1);
        new Journal(_d.File("g.jsonl")).Record(e);
        var j = new Journal(_d.File("g.jsonl"), true);
        j.Record(e with { Id = "2" });
        Assert.Equal(["1", "2"], j.Entries.Select(x => x.Id));
        new Library(_d.File("arka.db"), true).Dispose();
    }

    [Fact]
    public void Yarim_kalan_gunluk_satiri_sonraki_kaydi_bozmaz()
    {
        var e = new JournalEntry("1", DateTimeOffset.Now, new("s", null, null), new(StepKind.TrackPan, "s1:1", 0, "Kick"), "p", 0, null, 0.1, null, JournalStatus.Verified, 0.1);
        new Journal(_d.File("g.jsonl")).Record(e);
        // Bilgisayar yazarken kapandı.
        File.AppendAllText(_d.File("g.jsonl"), "{\"Id\":\"yar");
        new Journal(_d.File("g.jsonl")).Record(e with { Id = "2" });
        Assert.Equal(["1", "2"], new Journal(_d.File("g.jsonl")).Entries.Select(x => x.Id));

        File.WriteAllText(_d.File("a.jsonl"), "{\"Id\":\"yar");
        new ActionJournal(_d.File("a.jsonl")).Record(new("3", "b", DateTimeOffset.Now, new("s", null, null), "t", "set_track_settings", [], "t", "d", []));
        Assert.Equal("3", Assert.Single(new ActionJournal(_d.File("a.jsonl")).Items).Id);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Bozuk_kitaplik_silinmeden_kenara_alinir(bool background)
    {
        File.WriteAllText(_d.File("bozuk.db"), new string('x', 9000));
        File.WriteAllText(_d.File("a.txt"), "Sidechain compression clears the low end.");
        using var l = new Library(_d.File("bozuk.db"), background);
        Assert.Empty(l.Documents());
        Assert.True(l.Replaced);
        Assert.Equal(9000, new FileInfo(_d.File("bozuk.db.bozuk")).Length);
        await l.AddAsync(_d.File("a.txt"), true, default);
        Assert.Single(l.Search("sidechain"));
    }

    [Fact]
    public void Acilis_kaydi_surume_bagli_tutulur_ve_paketten_alinir()
    {
        var paths = new Core.Infrastructure.AppPaths(_d.File("veri"));
        var app = Directory.CreateDirectory(_d.File("paket")).FullName;
        var name = "pilot-" + typeof(App.App).Assembly.GetName().Version!.ToString(3);
        File.WriteAllText(Path.Combine(app, name), "bozuk kayıt");
        Directory.CreateDirectory(paths.Startup);
        File.WriteAllText(Path.Combine(paths.Startup, "pilot-0.0.1"), "eski");
        App.App.LearnStartup(paths, app);
        Assert.Equal([name], Directory.GetFiles(paths.Startup).Select(Path.GetFileName));
        // Klasör açılamazsa uygulama yine açılır.
        File.WriteAllText(_d.File("dosya"), "");
        Directory.CreateDirectory(_d.File("veri2"));
        File.WriteAllText(Path.Combine(_d.File("veri2"), "startup"), "");
        App.App.LearnStartup(new(_d.File("veri2")), app);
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

    [Theory]
    [InlineData("kick ile bas birbirini boğuyor", "maske.txt")]
    [InlineData("yüksek geçiren filtre", "filtre.txt")]
    public async Task Gunluk_studyo_sozleri_ingilizce_kitapta_bulunur(string soru, string belge)
    {
        using var d = new TempDir();
        using var l = new Library(d.File("soz.db"));
        foreach (var (ad, metin) in new[] { ("maske.txt", "Frequency masking happens when two sources compete in the same low range. Separate them with a short duck or a narrow cut."), ("filtre.txt", "A pass filter removes everything under its corner. Use it on guitars and keys to clean the low range."), ("davul.txt", "The kick drum pattern is flexible and often loud in footwork, where the kick drum leads the rhythm.") })
        {
            await File.WriteAllTextAsync(d.File(ad), metin);
            await l.AddAsync(d.File(ad), true, default);
        }
        Assert.Contains(l.Search(soru), p => p.Document == belge);
    }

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
    [GeneratedRegex("""(?<=")(?:ui|status|track|section|feature|kind|step|unit|proposal|plan|exec|undo|measure|record|role|ab|model|kb|screen|metric|band|basis|journal|inspect|live|mcp|mono|cmd|look|lang|bridge)\.[A-Za-z]\w+(?=")""")] private static partial Regex Quoted();

    /// <summary>Eksik anahtar ekranda [anahtar] diye görünürdü.</summary>
    [Fact]
    public void Kullanilan_her_metin_anahtari_dil_dosyasinda_var()
    {
        var src = Path.GetFullPath(Path.Combine(FakeLive.SourceDir(), "..", "..", "src"));
        var used = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(p => p.EndsWith(".cs") || p.EndsWith(".xaml")).Where(p => !p.Contains(@"\obj\") && !p.Contains(@"\bin\"))
            .SelectMany(p => { var t = File.ReadAllText(p); return Key().Matches(t).Select(m => m.Groups[1].Value).Concat(Quoted().Matches(t).Select(m => m.Value)); }).ToHashSet();
        // Ön ekler aşağıda enum adlarıyla tamamlanır; kalanı dosya ve alan adı.
        used.ExceptWith(["ui.start", "ui.state", "a.Range", "source.Range", "journal.jsonl", "bridge.json"]);
        Assert.True(used.Count > 200, used.Count.ToString());
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Execution.JournalStatus>()) used.Add("journal." + x);
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Execution.StepKind>()) used.Add("kind." + x);
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Live.Feature>()) used.Add("feature." + x);
        foreach (var x in Enum.GetNames<Overtone.Pilot.Core.Audio.AudioRole>()) used.Add("role." + x);
        foreach (var x in Enum.GetNames<App.ViewModels.StartAction>()) used.Add("ui.start" + x);
        foreach (var x in Enum.GetNames<App.ViewModels.ProposalState>().Where(x => x != "Open")) used.Add("ui.state" + x);
        foreach (var x in new[] { "sub", "bass", "low_mid", "mid", "upper_mid", "highs", "air" }) used.Add("band." + x);
        foreach (var x in new[] { "session_data", "measurement", "listening", "user_heard", "source_quote", "hypothesis" }) used.Add("basis." + x);
        Assert.Empty(used.Where(k => !L.BaseStrings.ContainsKey(k)).Order());
    }
}
