using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NAudio.Wave;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Tests;

/// <summary>Kurulu sunucu yoksa test geçmiş sayılmaz, atlanmış görünür.</summary>
public sealed class ServerFactAttribute : FactAttribute
{
    public ServerFactAttribute() { if (!File.Exists(LiveInstallation.DefaultServerPath)) Skip = "mcp-server-ableton-live.exe kurulu değil"; }
}

public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute() { if (Environment.GetEnvironmentVariable("OVERTONE_LIVE") != "1") Skip = "OVERTONE_LIVE=1 değil"; }
}

public static class Wav
{
    public static string Sine(string path, double seconds, float gain, int channels = 2, int rate = 48000, double hz = 440)
    {
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(rate, channels));
        for (var i = 0; i < (int)(seconds * rate); i++)
            for (var c = 0; c < channels; c++) w.WriteSample(gain * (float)Math.Sin(2 * Math.PI * hz * i / rate));
        return path;
    }
}

[Trait("Kategori", "Adaptor")]
public sealed class MixerTests : IDisposable
{
    private readonly TempDir _d = new();
    public void Dispose() => _d.Dispose();

    private static float[] Read(AbMixer m, double seconds)
    {
        var b = new float[(int)(seconds * m.WaveFormat.SampleRate) * 2];
        Assert.Equal(b.Length, m.Read(b, 0, b.Length));
        return b;
    }

    [Fact]
    public void Eslenmis_ayni_kayitta_gecis_duyulmaz_ve_konum_korunur()
    {
        var a = Wav.Sine(_d.File("a.wav"), 2, 0.2f);
        var b = Wav.Sine(_d.File("b.wav"), 2, 0.4f);
        using var m = new AbMixer(new(a), new(b));
        m.SetMatch(LoudnessMatch.From(-20, -20 + 20 * Math.Log10(2)));
        Read(m, 0.5);
        m.PlayingB = true;
        var x = Read(m, 0.5);
        Assert.Equal(1.0, m.Position.TotalSeconds, 6);
        for (var i = 0; i < x.Length / 2; i++) Assert.Equal(0.2 * Math.Sin(2 * Math.PI * 440 * (i + 24000) / 48000), x[i * 2], 3);
    }

    [Fact]
    public void Eslenmemis_gecis_tiklama_uretmez_ve_ham_seviye_degismez()
    {
        var a = Wav.Sine(_d.File("a.wav"), 1, 0.1f);
        var b = Wav.Sine(_d.File("b.wav"), 1, 0.8f);
        using var m = new AbMixer(new(a), new(b));
        m.SetMatch(LoudnessMatch.None(""));
        Read(m, 0.2);
        m.PlayingB = true;
        var x = Read(m, 0.3);
        var step = Enumerable.Range(1, x.Length / 2 - 1).Max(i => Math.Abs(x[i * 2] - x[i * 2 - 2]));
        Assert.True(step < 0.8 * 2 * Math.PI * 440 / 48000 * 1.1, $"adım {step}");
        Assert.Equal(0.8, x[^9600..].Max(), 2);
    }

    [Fact]
    public void Yalniz_yuksek_olan_kisilir_sessizde_esleme_yoktur()
    {
        Assert.Equal((0, -6), (LoudnessMatch.From(-20, -14).GainADb, LoudnessMatch.From(-20, -14).GainBDb));
        Assert.Equal((-6, 0), (LoudnessMatch.From(-14, -20).GainADb, LoudnessMatch.From(-14, -20).GainBDb));
        Assert.False(LoudnessMatch.From(null, -14).Available);
        Assert.False(LoudnessMatch.From(-14, null).Available);
    }

    [Fact]
    public void Mono_ve_farkli_ornekleme_hizi_ayni_surede_okunur()
    {
        var a = Wav.Sine(_d.File("a.wav"), 2, 0.2f, 1);
        var b = Wav.Sine(_d.File("b.wav"), 2, 0.2f, 2, 44100);
        using var m = new AbMixer(new(a), new(b));
        Assert.Equal(2, m.Duration.TotalSeconds, 2);
        m.PlayingB = true;
        m.Position = TimeSpan.FromSeconds(1);
        var x = Read(m, 0.5);
        Assert.Equal(0.2, x[20000..].Max(), 2);
        Assert.Equal(1.5, m.Position.TotalSeconds, 3);
    }

    [Fact]
    public void Eksik_deger_sifir_sayilmaz_kismi_LUFS_entegre_denmez()
    {
        var r = AudioReport.Parse(new() { ["partial"] = true, ["channels"] = new JsonArray(new JsonObject { ["rms_dbfs"] = null }), ["loudness"] = new JsonObject { ["integrated_lufs"] = null } });
        Assert.Null(r.FileSeconds);
        Assert.Null(r.Lufs);
        Assert.Null(r.TruePeak);
        Assert.Null(r.Rms);
        Assert.Null(r.Correlation);
        Assert.NotEqual(r.LufsLabel, (r with { Partial = false }).LufsLabel);
        Assert.NotEqual("0,00", AudioViewModel.Num(null));
    }

    [Fact]
    public void Dogrulanmis_araliklar_uyusmazsa_AB_kurulmaz()
    {
        var a = new MusicalRange(32, 64, 120, "x");
        Assert.True(AudioViewModel.RangesAgree(a, a with { }));
        Assert.False(AudioViewModel.RangesAgree(a, a with { EndBeat = 60 }));
        Assert.False(AudioViewModel.RangesAgree(a, a with { Tempo = 121 }));
        Assert.False(AudioViewModel.RangesAgree(a, null));
    }
}

[Trait("Kategori", "Adaptor")]
public sealed class RecordingTests
{
    private readonly FakeLive _live = new();
    private readonly LiveGateway _g;
    private readonly Section _s = new("Loop", 32, 64, SectionSource.Loop);
    public RecordingTests() => _g = new(_live);
    private async Task<IReadOnlyList<FeatureState>> F() => FeatureTable.Evaluate(_live, await _g.GetSessionAsync(default));
    private static JsonObject Recording => new() { ["status"] = "recording", ["job_id"] = "j", ["progress"] = 0.2 };

    [Fact]
    public async Task Izinsiz_kayit_baslamaz()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await new RecordingService(_g).RecordAsync(_s, AudioRole.Before, await F(), false, null, default));
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Calan_transport_ve_acik_kol_engeldir_Pilot_duzeltmez()
    {
        (_live.Playing, _live.Tracks[1].Arm) = (true, true);
        var r = await new RecordingService(_g).RecordAsync(_s, AudioRole.Before, await F(), true, null, default);
        Assert.Equal(RecordingStatus.Failed, r.Status);
        Assert.Contains("Bass", r.Message);
        Assert.Empty(_live.Writes);
        Assert.True(_live.Playing && _live.Tracks[1].Arm);
    }

    [Fact]
    public async Task Kayit_dogru_araligi_ister_ve_dogrulanmis_araligi_tasir()
    {
        var n = 0;
        _live.Record = _ => n++ == 0 ? Recording : new() { ["status"] = "completed", ["file_path"] = @"C:\r\a.wav", ["raw_file_path"] = @"C:\r\ham.wav", ["capture"] = new JsonObject { ["cropped"] = true } };
        var r = await new RecordingService(_g).RecordAsync(_s, AudioRole.Before, await F(), true, null, default);
        Assert.Equal(RecordingStatus.Completed, r.Status);
        Assert.Empty(r.CleanupProblems);
        Assert.Equal(new MusicalRange(32, 64, 120, _live.Path), r.Source!.Range);
        Assert.Equal(@"C:\r\ham.wav", r.RawPath);
        var first = _live.Writes.First().Args;
        Assert.Equal((32, 64), (LiveGateway.D(first["start_beat"]), LiveGateway.D(first["end_beat"])));

        n = 0;
        _live.Record = _ => n++ == 0 ? Recording : new() { ["status"] = "completed", ["file_path"] = @"C:\r\a.wav", ["capture"] = new JsonObject { ["cropped"] = false } };
        Assert.Null((await new RecordingService(_g).RecordAsync(_s, AudioRole.Before, await F(), true, null, default)).Source!.Range);
    }

    [Fact]
    public async Task Iptal_sunucuya_gider_ham_kayit_ve_temizlik_bildirilir()
    {
        using var cts = new CancellationTokenSource();
        _live.Record = a =>
        {
            if (a["cancel"] is not null)
            {
                // Temizlik yarım kaldı: loop değişmiş ve geçici kanal duruyor.
                _live.LoopStart = 0;
                _live.Tracks.Add(new(99, "Pilot Resample"));
                return new() { ["status"] = "cancelled", ["recording_recovery"] = new JsonObject { ["raw_file_path"] = @"C:\r\ham.wav", ["cleanup_errors"] = new JsonArray("kanal silinemedi") } };
            }
            cts.Cancel();
            return Recording;
        };
        var r = await new RecordingService(_g).RecordAsync(_s, AudioRole.After, await F(), true, null, cts.Token);
        Assert.Equal((RecordingStatus.Cancelled, @"C:\r\ham.wav"), (r.Status, r.RawPath));
        Assert.Null(r.Source);
        Assert.Equal(3, r.CleanupProblems.Count);
        Assert.Equal("j", (string?)_live.Writes.Last().Args["job_id"]);
    }

    private void WithBridge() => _live.Tools = _live.Tools.Append(new("edit_locator", PilotBridge.Definitions["edit_locator"])).ToDictionary();

    /// <summary>Sunucunun gerçek davranışı: konumu taşır ama Live kendi işaretinden çalar; bölümü kapsamayan kaydı kırpamaz ve kanalı bırakır.</summary>
    private void RealRecorder(bool crops = true) => _live.Record = a =>
    {
        var (start, end) = (LiveGateway.D(a["start_beat"])!.Value, LiveGateway.D(a["end_beat"])!.Value);
        var from = _live.PlayStart;
        if (crops && from <= start) return new() { ["status"] = "completed", ["file_path"] = @"C:\r\a.wav", ["raw_file_path"] = @"C:\r\ham.wav", ["capture"] = new JsonObject { ["cropped"] = true } };
        var bounce = new FakeTrack(77, "Bounce") { Clips = [("Bounce", from, Math.Max(end, from + 4.5))] };
        _live.Tracks.Add(bounce);
        return new() { ["status"] = "completed", ["track_id"] = _live.Id(bounce), ["file_path"] = @"C:\r\ham.wav", ["raw_file_path"] = @"C:\r\ham.wav", ["capture"] = new JsonObject { ["cropped"] = false } };
    };

    private async Task<RecordingResult> Listen() => await new RecordingService(_g).ListenAsync(_s, await F(), new HashSet<string>(), null, default);

    [Fact]
    public async Task Isaret_baska_yerdeyken_bolumun_basindaki_locatora_atlanir()
    {
        (_live.PlayStart, _live.Locators) = (384, [("1", 0), ("2", 32), ("3", 96)]);
        RealRecorder();
        var r = await Listen();
        Assert.Equal((RecordingStatus.Completed, 32), (r.Status, _live.PlayStart));
        Assert.NotNull(r.Source!.Range);
        Assert.Empty(r.CleanupProblems);
        Assert.Equal(["transport", "record_section"], _live.Writes.Select(w => w.Tool));
    }

    [Fact]
    public async Task Locator_yoksa_gecici_konur_ve_kayittan_once_silinir()
    {
        (_live.PlayStart, _live.Locators) = (384, [("Son", 96)]);
        WithBridge();
        RealRecorder();
        var r = await Listen();
        Assert.Equal((RecordingStatus.Completed, 32), (r.Status, _live.PlayStart));
        Assert.Equal([("Son", 96)], _live.Locators);
        Assert.Equal(["edit_locator", "transport", "edit_locator", "record_section"], _live.Writes.Select(w => w.Tool));
        Assert.Empty(r.CleanupProblems);
    }

    [Fact]
    public async Task Gecici_locator_silinemezse_soylenir()
    {
        WithBridge();
        RealRecorder();
        _live.OnWrite = (tool, a) => tool == "edit_locator" && (string?)a["op"] == "delete" ? new(false, () => null, new("PilotBridgeError", "olmadı")) : null;
        Assert.Contains((await Listen()).CleanupProblems, p => p.Contains("locator"));
    }

    [Theory]
    [InlineData(false, 16)]  // loop 48'de bitiyor, araya girmiyor: önceki locator'dan çalınır
    [InlineData(true, 384)]  // loop 24'te sarardı: atlanmaz
    public async Task Kopru_yokken_onceki_locatordan_calinir_loop_araya_giriyorsa_calinmaz(bool wraps, double expected)
    {
        (_live.PlayStart, _live.Locators) = (384, [("A", 16)]);
        (_live.LoopEnabled, _live.LoopStart, _live.LoopLength) = (true, 0, wraps ? 24 : 48);
        RealRecorder();
        var r = await Listen();
        Assert.Equal(expected, _live.PlayStart);
        Assert.Equal(wraps ? RecordingStatus.Failed : RecordingStatus.Completed, r.Status);
    }

    [Fact]
    public async Task Yanlis_yeri_kaydettiyse_o_dosya_dinlenmez_gecici_kanal_kalmaz()
    {
        _live.PlayStart = 384;
        RealRecorder();
        var r = await Listen();
        Assert.Equal(RecordingStatus.Failed, r.Status);
        Assert.Null(r.Source);
        Assert.Contains("locator", r.Message);
        Assert.Empty(r.CleanupProblems);
        Assert.DoesNotContain(_live.Tracks, t => t.Name == "Bounce");
        // A/B kaydı da yanlış yeri bölüm diye almaz; oradaki ham kanal ise durur.
        var ab = await new RecordingService(_g).RecordAsync(_s, AudioRole.Before, await F(), true, null, default);
        Assert.Equal(RecordingStatus.Failed, ab.Status);
        Assert.Contains(_live.Tracks, t => t.Name == "Bounce");
    }

    [Fact]
    public async Task Kirpilamayan_ama_bolumu_kapsayan_kayitta_bolumun_yeri_bulunur()
    {
        _live.Locators = [("A", 24)];
        RealRecorder(crops: false);
        var r = await Listen();
        Assert.Equal(RecordingStatus.Completed, r.Status);
        Assert.Null(r.Source!.Range);
        Assert.Equal(4, r.Offset!.Value, 6); // 8 vuruş, 120 BPM
    }

    [Fact]
    public async Task Temiz_iptalde_sorun_bildirilmez()
    {
        using var cts = new CancellationTokenSource();
        _live.Record = a => { cts.Cancel(); return a["cancel"] is null ? Recording : new() { ["status"] = "cancelled" }; };
        Assert.Empty((await new RecordingService(_g).RecordAsync(_s, AudioRole.After, await F(), true, null, cts.Token)).CleanupProblems);
    }
}

public sealed class ServerFixture : IAsyncLifetime
{
    public LiveConnection Connection { get; } = new((p, ct) => McpProcessHost.StartAsync(p, new PilotLog(null), ct), () => LiveInstallation.FindServer(null), new PilotLog(null));
    public Task InitializeAsync() => File.Exists(LiveInstallation.DefaultServerPath) ? Connection.EnsureServerAsync(default) : Task.CompletedTask;
    public async Task DisposeAsync() => await Connection.DisposeAsync();
}

/// <summary>Kurulu sunucunun ölçüm araçları, üretilen WAV dosyalarıyla. Live'a çağrı yapmaz.</summary>
[Trait("Kategori", "YerelWav")]
public sealed class LocalWavTests(ServerFixture f) : IClassFixture<ServerFixture>, IDisposable
{
    private readonly TempDir _d = new();
    private readonly McpAudioAnalysis _a = new(() => f.Connection.Gateway);
    public void Dispose() => _d.Dispose();

    [ServerFact]
    public async Task Sessiz_dosyada_LUFS_ve_tepe_uydurulmaz()
    {
        var r = await _a.AnalyzeAsync(Wav.Sine(_d.File("sessiz.wav"), 3, 0), 0, 30, default);
        Assert.True(r.IsSilent);
        Assert.Null(r.Lufs);
        var c = await _a.CompareAsync(_d.File("sessiz.wav"), Wav.Sine(_d.File("ses.wav"), 3, 0.2f), 0, 0, 30, default);
        Assert.False(c.Match.Available);
        Assert.All(c.Bands, b => Assert.Null(b.Matched));
    }

    /// <summary>Pilot'la gelen sunucu yalnız WAV okur. Öbür biçimler çevrilince sonuç, dosyayı doğrudan okuyan sunucununkiyle aynı olmalı.</summary>
    [ServerFact]
    public async Task WAV_disindaki_dosya_cevrilince_olcum_ayni_kalir()
    {
        var wave = _d.File("kaynak.wav");
        using (var w = new WaveFileWriter(wave, new WaveFormat(44100, 16, 2)))
            for (var i = 0; i < 44100 * 6; i++) for (var c = 0; c < 2; c++) w.WriteSample((i < 44100 * 3 ? 0.2f : 0.6f) * (float)Math.Sin(2 * Math.PI * (330 + 200 * c) * i / 44100));
        var aiff = _d.File("ses.aiff");
        using (var r = new WaveFileReader(wave)) AiffFileWriter.CreateAiffFile(aiff, r);
        var converted = new McpAudioAnalysis(() => f.Connection.Gateway, () => true);
        var temp = Directory.GetFiles(Path.GetTempPath(), "overtone-*.wav").Length;
        foreach (var (start, seconds) in new[] { (0d, 30d), (2.5, 2) })
        {
            var (x, y) = (await _a.AnalyzeAsync(aiff, start, seconds, default), await converted.AnalyzeAsync(aiff, start, seconds, default));
            Assert.Equal((x.StartSeconds, x.AnalyzedSeconds, x.FileSeconds, x.Partial, x.SampleRate, x.Channels), (y.StartSeconds, y.AnalyzedSeconds, y.FileSeconds, y.Partial, y.SampleRate, y.Channels));
            Assert.Equal(x.Lufs!.Value, y.Lufs!.Value, 3);
            Assert.Equal(x.TruePeak!.Value, y.TruePeak!.Value, 3);
        }
        var cmp = await converted.CompareAsync(aiff, wave, 2.5, 0, 2, default);
        Assert.Equal((2.5, 0, 6), (cmp.A.StartSeconds, cmp.B.StartSeconds, Math.Round(cmp.A.FileSeconds!.Value, 2)));
        Assert.Equal(temp, Directory.GetFiles(Path.GetTempPath(), "overtone-*.wav").Length);
        Assert.True(AudioFiles.IsPlainWave(wave));
        Assert.False(AudioFiles.IsPlainWave(aiff));
    }

    [ServerFact]
    public async Task Mono_dosya_olculur()
    {
        var r = await _a.AnalyzeAsync(Wav.Sine(_d.File("mono.wav"), 3, 0.5f, 1), 0, 30, default);
        Assert.Equal(1, r.Channels);
        Assert.Equal(-6.02, r.TruePeak!.Value, 1);
        Assert.Equal(-9.03, r.Rms!.Value, 1);
        Assert.Equal(7, r.Bands.Count);
    }

    [ServerFact]
    public async Task Ayni_kayit_farkli_seviyede_eslenince_fark_kalmaz_dosyalar_degismez()
    {
        var (a, b) = (Wav.Sine(_d.File("a.wav"), 4, 0.2f), Wav.Sine(_d.File("b.wav"), 4, 0.4f));
        var before = (Hash(a), Hash(b));
        var c = await _a.CompareAsync(a, b, 0, 0, 30, default);
        Assert.Equal(6.02, c.LufsDelta!.Value, 1);
        Assert.Equal((0, -6.02), (c.Match.GainADb, Math.Round(c.Match.GainBDb, 2)));
        Assert.Equal(0, c.Bands.Single(x => x.Name == "low_mid").Matched!.Value, 1);
        Assert.Equal(before, (Hash(a), Hash(b)));

        static string Hash(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
    }

    [ServerFact]
    public async Task Uzun_dosya_bolum_bolum_taranir_ve_kismi_olcum_isaretlenir()
    {
        var p = Wav.Sine(_d.File("uzun.wav"), 130, 0.1f, 1, 44100);
        var part = await _a.AnalyzeAsync(p, 0, McpAudioAnalysis.DefaultSeconds, default);
        Assert.True(part.Partial);
        Assert.Equal(30, part.AnalyzedSeconds, 1);
        var s = await _a.ScanAsync(p, null, default);
        Assert.True(s is { Sections.Count: 2, CoversWholeFile: true }, string.Join(" | ", s.Sections.Select(x => $"{x.StartSeconds}+{x.AnalyzedSeconds}/{x.FileSeconds}")));
        Assert.All(s.Sections, x => Assert.True(x.Partial));
        Assert.Equal(130, s.Sections[0].FileSeconds!.Value, 1);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _a.AnalyzeAsync(p, 0, 121, default));
    }
}
