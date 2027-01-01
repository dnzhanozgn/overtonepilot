using System.Net;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.Tests;

/// <summary>Suno'dan ses: sahte Suno ve sahte dosya sunucusu. Gerçek hesaba, ağa ve krediye dokunmaz.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class SoundTests : IDisposable
{
    /// <summary>Her adrese aynı dosyayı verir; gelen isteğin anahtar taşımadığını denetler.</summary>
    public sealed class Files(byte[] body) : HttpMessageHandler
    {
        public List<string> Asked = [];
        public string? Redirect;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Assert.Null(r.Headers.Authorization);
            lock (Asked) Asked.Add(r.RequestUri!.AbsoluteUri);
            if (Redirect is { } to) { Redirect = null; var m = new HttpResponseMessage(HttpStatusCode.Redirect); m.Headers.Location = new(to); return Task.FromResult(m); }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    public static readonly SoundDraft Riser = new("dark noise riser", "Karanlık: yükseliş", false, null, true, 32, true, null);

    private readonly TempDir _d = new();
    private readonly SunoTests.FakeSuno _net = new();
    private readonly SunoTests.Vault _vault = new() { Secret = """{"Client":"istemci","Secret":null,"Refresh":"yenileme"}""" };
    private readonly Files _files;
    private readonly SunoSounds _s;
    public SoundTests()
    {
        _files = new(File.ReadAllBytes(Wav.Sine(_d.File("kaynak.wav"), 2, 0.2f)));
        var log = new PilotLog(_d.File("log"));
        _s = new(new SunoAccount(_vault, new HttpClient(_net), log), _d.File("Suno"), new HttpClient(_files), log) { Pause = TimeSpan.FromMilliseconds(5), Patience = TimeSpan.FromSeconds(3) };
    }
    public void Dispose() => _d.Dispose();

    [Fact]
    public async Task Ses_uretilir_beklenir_ve_indirilir()
    {
        Assert.Equal(10, await _s.PriceAsync(default));
        var ids = await _s.CreateAsync(Riser with { Key = "Am" }, 149.6, default);
        var asked = _net.Called.Single(c => c.Tool == "sounds-create").Args;
        Assert.Equal((150, "Am", false, "dark noise riser"), ((int)asked["tempo"]!, (string)asked["key"]!, (bool)asked["loop"]!, (string)asked["description"]!));
        var ready = await _s.WaitAsync(ids, default);
        Assert.Equal(["aaaa-1", "bbbb-2"], ready.Select(r => r.Id));
        Assert.Equal("https://suno.com/song/aaaa-1", ready[0].Page!.AbsoluteUri);

        _files.Redirect = "https://baska.example.net/dosya";
        var f = await _s.FetchAsync(ids[0], Riser.Title, false, default);
        Assert.False(f.NeedsCredit);
        Assert.Equal(2, f.Seconds, 2);
        Assert.Equal("Karanlık yükseliş aaaa1.wav", Path.GetFileName(f.Path));
        Assert.DoesNotContain(_net.Called, c => c.Args["confirm"] is not null);
        Assert.Empty(Directory.GetFiles(_d.File("Suno"), "*.part"));
        // İmzalı adres ve anahtar günlüğe yazılmaz.
        var log = File.ReadAllText(_d.File("log"));
        foreach (var secret in new[] { "gizli", "erisim", "yenileme", "riser" }) Assert.DoesNotContain(secret, log);
        Assert.Contains("clip_ids", log);
    }

    [Fact]
    public async Task Yaniti_kaybolan_uretim_ayni_anahtarla_bir_kez_yinelenir()
    {
        _net.Lost = 1;
        await _s.CreateAsync(Riser, 120, default);
        var calls = _net.Called.Where(c => c.Tool == "sounds-create").ToList();
        Assert.Equal(2, calls.Count);
        Assert.Single(calls.Select(c => (string)c.Args["idempotency_key"]!).Distinct());
        _net.Lost = 9;
        await Assert.ThrowsAsync<SunoException>(() => _s.CreateAsync(Riser, 120, default));
        Assert.Equal(4, _net.Called.Count(c => c.Tool == "sounds-create"));
    }

    [Theory]
    [InlineData("""{"error":"no","code":"feature_not_on_plan"}""", "Pro ya da Premier")]
    [InlineData("""{"error":{"code":"insufficient_credits","message":"x"}}""", "kredin yetmedi")]
    [InlineData("""{"error":"x","code":"rate_limited"}""", "daha fazla istek")]
    public async Task Ret_nedeni_soylenir_ve_yinelenmez(string answer, string says)
    {
        _net.Reply = (_, _) => (false, answer);
        Assert.Contains(says, (await Assert.ThrowsAsync<SunoException>(() => _s.CreateAsync(Riser, 120, default))).Message);
        Assert.Single(_net.Called);
    }

    [Fact]
    public async Task Indirme_hakki_onaysiz_harcanmaz_wav_yoksa_mp3_istenir()
    {
        var usual = _net.Reply;
        _net.Reply = (t, a) => t != "audio-download" ? usual(t, a) : a["confirm"] is null ? (true, """{"status":"requires_credit"}""") : usual(t, a);
        Assert.True((await _s.FetchAsync("aaaa-1", "x", false, default)).NeedsCredit);
        Assert.Empty(_files.Asked);
        Assert.NotNull((await _s.FetchAsync("aaaa-1", "x", true, default)).Path);

        var n = 0;
        _net.Reply = (t, a) => (string?)a["format"] == "wav" ? (false, """{"error":"x","code":"feature_not_on_plan","reason":"plan_required"}""") : ++n < 3 ? (true, """{"status":"processing"}""") : usual(t, a);
        await _s.FetchAsync("cccc-3", "x", false, default);
        Assert.EndsWith(".mp3?imza=gizli", _files.Asked[^1]);
    }

    [Theory]
    [InlineData("http://cdn.example.net/a.wav")]
    [InlineData("https://127.0.0.1/a.wav")]
    [InlineData("https://localhost/a.wav")]
    [InlineData("file:///C:/x.wav")]
    public async Task Guvensiz_adresten_dosya_alinmaz(string url)
    {
        _net.Reply = (_, _) => (true, $$"""{"url":"{{url}}"}""");
        await Assert.ThrowsAsync<SunoException>(() => _s.FetchAsync("aaaa-1", "x", false, default));
        Assert.Empty(_files.Asked);
    }

    [Fact]
    public async Task Uretilemeyen_ses_duser_izinsiz_arac_cagrilamaz()
    {
        _net.Reply = (_, _) => (true, """{"clips":[{"id":"a","status":"error","error":"x"},{"id":"b","status":"complete"}]}""");
        Assert.Equal("b", Assert.Single(await _s.WaitAsync(["a", "b"], default)).Id);
        _net.Reply = (_, _) => (true, """{"clips":[{"id":"a","status":"streaming"}]}""");
        Assert.Contains("hâlâ bitirmedi", (await Assert.ThrowsAsync<SunoException>(() => _s.WaitAsync(["a"], default))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SunoAccount(_vault, new HttpClient(_net)).CallAsync("audio-create", [], default));
    }

    [Fact]
    public void Ses_yerine_hazirlanir()
    {
        // 120 BPM'de 2 saniye = 4 vuruş = 1 ölçü.
        var bar = Wav.Sine(_d.File("bar.wav"), 2, 0.2f);
        Assert.Equal(new PlacedSound(bar, 28, false), SoundFit.Prepare(bar, false, 32, true, null, 120, 4));
        Assert.Equal(new PlacedSound(bar, 32, false), SoundFit.Prepare(bar, false, 32, false, null, 120, 4));
        // Başa sığmayan riser baştan kısalır, sonu yerinde kalır.
        var cut = SoundFit.Prepare(bar, false, 2, true, null, 120, 4);
        Assert.Equal((0, 1.0), (cut.Beat, Math.Round(AudioFiles.Seconds(cut.Path)!.Value, 2)));
        // Loop sekiz ölçü boyunca tek dosyada tekrarlanır.
        var loop = SoundFit.Prepare(Wav.Sine(_d.File("uzun.wav"), 2.03, 0.2f), true, 32, false, 64, 120, 4);
        Assert.True(loop.Looped);
        Assert.Equal(16, AudioFiles.Seconds(loop.Path)!.Value, 3);
        Assert.NotEqual(loop.Path, SoundFit.Prepare(_d.File("uzun.wav"), true, 32, false, 64, 120, 4).Path);
        // Ölçüye oturmayan loop olduğu gibi bir kez konur.
        Assert.False(SoundFit.Prepare(Wav.Sine(_d.File("egri.wav"), 2.6, 0.2f), true, 32, false, 64, 120, 4).Looped);
    }
}
