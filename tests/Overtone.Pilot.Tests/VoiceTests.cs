using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NAudio.Wave;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Tests;

/// <summary>Verilen düzeyleri arka arkaya gönderen sahte mikrofon. Gerçek mikrofon hiçbir denemede açılmaz.</summary>
public sealed class FakeMicrophone : IMicrophone
{
    /// <summary>50 ms'lik parçaların tepe değeri, 0 ile 1 arası.</summary>
    public IEnumerable<double> Frames = [];
    public Exception? Fails;
    public bool Drops;
    public int Opened, Closed;
    public bool IsOpen => Opened > Closed;

    public static IEnumerable<double> Of(params (double Peak, double Seconds)[] parts) => parts.SelectMany(p => Enumerable.Repeat(p.Peak, (int)Math.Round(p.Seconds / 0.05)));
    public static IEnumerable<double> Speech => Of((0.001, 0.4), (0.3, 1), (0.001, 2));

    public IDisposable Open(Action<ReadOnlyMemory<byte>> heard, Action lost)
    {
        if (Fails is { } e) throw new MicrophoneException(e);
        Opened++;
        var open = true;
        _ = Task.Run(async () =>
        {
            foreach (var peak in Frames)
            {
                if (!Volatile.Read(ref open)) return;
                var data = new byte[1600];
                for (var i = 0; i < 800; i++) BitConverter.TryWriteBytes(data.AsSpan(i * 2), (short)(peak * 32767 * (i % 2 == 0 ? 1 : -1)));
                heard(data);
                await Task.Yield();
            }
            if (Drops) lost();
        });
        return new Closer(() => { Volatile.Write(ref open, false); Closed++; });
    }

    private sealed class Closer(Action a) : IDisposable { public void Dispose() => a(); }
}

public sealed class FakeWriter : ITranscriber
{
    public List<byte[]> Heard = [];
    public Func<CancellationToken, Task<string>> Says = _ => Task.FromResult("");
    public Task<string> TranscribeAsync(byte[] wav, CancellationToken ct) { Heard.Add(wav); return Says(ct); }
}

[Trait("Kategori", "Adaptor")]
public sealed class VoiceTests
{
    private static (VoiceEnd? End, double At) Run(params (double Db, double Seconds)[] parts)
    {
        var gate = new SpeechGate();
        foreach (var db in FakeMicrophone.Of(parts)) if (gate.Add(db) is { } end) return (end, gate.Seconds);
        return (null, gate.Seconds);
    }

    [Fact]
    public void Konusma_bitince_durur_dusunme_arasinda_kesmez()
    {
        Assert.Equal(VoiceEnd.Finished, Run((-62, 0.5), (-20, 1.5), (-62, 3)).End);
        Assert.Equal(3.6, Run((-62, 0.5), (-20, 1.5), (-62, 3)).At, 1);
        // Bir saniyelik duraksama sözü bölmez.
        var (end, at) = Run((-62, 0.5), (-20, 1), (-62, 1), (-22, 1), (-62, 3));
        Assert.Equal(VoiceEnd.Finished, end);
        Assert.InRange(at, 5, 5.3);
        // Düğmeye basar basmaz söylenen tek sözcük de duyulur.
        Assert.Equal(VoiceEnd.Finished, Run((-20, 0.3), (-62, 3)).End);
    }

    [Fact]
    public void Ugultu_konusma_sanilmaz_sessizlikte_bekleyis_sinirlidir()
    {
        Assert.Equal((VoiceEnd.Nothing, 8.0), Round(Run((-62, 20))));
        Assert.Equal((VoiceEnd.Nothing, 8.0), Round(Run((-40, 20))));
        // Sürücünün açılışta gönderdiği sıfırlar eşiği düşürmez.
        Assert.Equal((VoiceEnd.Nothing, 8.0), Round(Run((-120, 0.3), (-40, 20))));
        // Gürültülü odada konuşma yine ayrılır.
        Assert.Equal(VoiceEnd.Finished, Run((-120, 0.2), (-42, 0.5), (-15, 1), (-42, 3)).End);
        // Arkada sabit düzeyde müzik çalarken de konuşma ve bitişi anlaşılır.
        Assert.Equal(VoiceEnd.Finished, Run((-26, 0.5), (-14, 1.5), (-26, 3)).End);
        // Tek bir tıkırtı konuşma değildir.
        Assert.Equal(VoiceEnd.Nothing, Run((-62, 1), (-15, 0.1), (-62, 20)).End);
        // Arkada hiç susmayan ses varsa süre sınırı keser.
        Assert.Equal((VoiceEnd.Limit, 60.0), Round(Run((-62, 0.5), (-20, 90))));
        static (VoiceEnd, double) Round((VoiceEnd? End, double At) x) => (x.End!.Value, Math.Round(x.At, 1));
    }

    private static Task<VoiceTake> Listen(FakeMicrophone m, CancellationToken finish = default, CancellationToken cancel = default, Action<double>? level = null) => VoiceCapture.ListenAsync(m, () => { }, level ?? (_ => { }), finish, cancel);

    [Fact]
    public async Task Kayit_bellekte_16_kilohertz_wav_olur_mikrofon_kapanir()
    {
        var m = new FakeMicrophone { Frames = FakeMicrophone.Speech };
        var levels = new List<double>();
        var take = await Listen(m, level: levels.Add);
        Assert.Equal(VoiceEnd.Finished, take.End);
        using var r = new WaveFileReader(new MemoryStream(take.Wav));
        Assert.Equal((16000, 1, 16), (r.WaveFormat.SampleRate, r.WaveFormat.Channels, r.WaveFormat.BitsPerSample));
        Assert.Equal(take.Seconds, r.TotalTime.TotalSeconds, 2);
        Assert.InRange(take.Seconds, 2.9, 3.1);
        Assert.True(levels.Max() > 0.8 && levels.Min() == 0);
        Assert.Equal((1, 1), (m.Opened, m.Closed));
    }

    [Fact]
    public async Task Bitir_vazgec_kapali_ve_kopan_mikrofon_ayirt_edilir()
    {
        static IEnumerable<double> Endless() { for (var i = 0; ; i++) { Thread.Sleep(5); yield return i < 5 ? 0.001 : 0.3; } }
        using var finish = new CancellationTokenSource(400);
        var m = new FakeMicrophone { Frames = Endless() };
        Assert.Equal(VoiceEnd.Finished, (await Listen(m, finish.Token)).End);
        Assert.False(m.IsOpen);

        using var cancel = new CancellationTokenSource(400);
        m = new() { Frames = Endless() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Listen(m, cancel: cancel.Token));
        Assert.Equal((1, 1), (m.Opened, m.Closed));

        Assert.Equal(VoiceEnd.Muted, (await Listen(new() { Frames = FakeMicrophone.Of((0, 20)) })).End);
        Assert.Equal(VoiceEnd.Lost, (await Listen(new() { Frames = FakeMicrophone.Of((0.3, 0.5)), Drops = true })).End);
        await Assert.ThrowsAsync<MicrophoneException>(() => Listen(new() { Fails = new IOException("yok") }));
    }

    private sealed class Key(string? k) : ICredentialStore { public string? Read() => k; public void Save(string s) { } public void Delete() { } }

    private sealed class Http(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<JsonObject> Sent = [];
        public List<HttpRequestMessage> Requests = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Requests.Add(r);
            Sent.Add((JsonObject)JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!);
            var (code, body) = answer((string)Sent[^1]["model"]!);
            return new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string? said) => new JsonObject { ["status"] = "completed", ["steps"] = new JsonArray { new JsonObject { ["type"] = "model_output", ["content"] = said is null ? [] : new JsonArray { new JsonObject { ["type"] = "text", ["text"] = said } } } } }.ToJsonString();
    private static GeminiListener Make(Http h, string? key = "gizli-deneme-anahtari", PilotLog? log = null) => new(new Key(key), () => new(), new HttpClient(h), log, _ => TimeSpan.Zero);

    [Fact]
    public async Task Yazi_istegi_saklanmaz_anahtar_baslikta_gider_proje_bilgisi_icermez()
    {
        var h = new Http(_ => (HttpStatusCode.OK, Reply(" Kick'e yer aç. ")));
        Assert.Equal("Kick'e yer aç.", await Make(h).TranscribeAsync([1, 2, 3], default));
        var sent = h.Sent.Single();
        Assert.Equal("gemini-transcribe-1", (string?)sent["model"]);
        Assert.False((bool)sent["store"]!);
        Assert.Equal(["audio"], sent["input"]!.AsArray().Select(x => (string?)x!["type"]));
        Assert.Equal(("AQID", "audio/wav"), ((string?)sent["input"]![0]!["data"], (string?)sent["input"]![0]!["mime_type"]));
        // Konuşulan dil arayüz dilinden farklı olabilir; dil dayatılmaz.
        var config = sent["generation_config"]!["transcription_config"]!.AsObject();
        Assert.Equal(["custom_vocabulary"], config.Select(x => x.Key));
        Assert.DoesNotContain("gizli-deneme", sent.ToJsonString());
        Assert.DoesNotContain("gizli-deneme", h.Requests[0].RequestUri!.ToString());
        Assert.Equal("gizli-deneme-anahtari", h.Requests[0].Headers.GetValues("x-goog-api-key").Single());
        // Konuşma yoksa yazı boştur; hata değildir.
        Assert.Equal("", await Make(new(_ => (HttpStatusCode.OK, Reply(null)))).TranscribeAsync([1], default));
    }

    [Fact]
    public async Task Yazi_modeli_yogunsa_digeri_denenir_soz_gunluge_yazilmaz()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".log");
        try
        {
            var h = new Http(m => m == "gemini-transcribe-1" ? (HttpStatusCode.ServiceUnavailable, "{}") : (HttpStatusCode.OK, Reply("gizli söz")));
            Assert.Equal("gizli söz", await Make(h, log: new PilotLog(file)).TranscribeAsync([1], default));
            Assert.Equal(["gemini-transcribe-1", "gemini-3.5-transcribe"], h.Sent.Select(s => (string?)s["model"]));
            Assert.DoesNotContain("gizli", File.ReadAllText(file));
        }
        finally { File.Delete(file); }
        // Geçersiz anahtar öteki modelle yeniden denenmez.
        var bad = new Http(_ => (HttpStatusCode.Forbidden, "{}"));
        Assert.Equal(ModelFailure.BadKey, (await Assert.ThrowsAsync<ModelException>(() => Make(bad).TranscribeAsync([1], default))).Failure);
        Assert.Single(bad.Sent);
        Assert.Equal(ModelFailure.NoKey, (await Assert.ThrowsAsync<ModelException>(() => Make(bad, null).TranscribeAsync([1], default))).Failure);
        Assert.Equal(ModelFailure.Server, (await Assert.ThrowsAsync<ModelException>(() => Make(new(_ => (HttpStatusCode.BadGateway, "x"))).TranscribeAsync([1], default))).Failure);
    }
}

public sealed partial class AcceptanceTests
{
    private readonly FakeMicrophone _mic = new() { Frames = FakeMicrophone.Speech };
    private readonly FakeWriter _writer = new();

    private async Task Speak(string words)
    {
        (_ears.HasKey, _settings.VoiceAllowed) = (true, true);
        _writer.Says = _ => Task.FromResult(words);
        await _vm.TalkCommand.ExecuteAsync(null);
        Assert.Equal((VoiceState.Off, false), (_vm.Voice, _mic.IsOpen));
    }

    [Fact]
    public Task Mikrofon_izinden_once_acilmaz_soylenen_yazilmis_gibi_gider() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        // Anahtar yoksa kart açılır; yinelenen basış kartı çoğaltmaz.
        await _vm.TalkCommand.ExecuteAsync(null);
        await _vm.TalkCommand.ExecuteAsync(null);
        Assert.Equal(L.T("voice.noKey"), _vm.Chat.OfType<ChoiceItem>().Single().Question);
        // Anahtar eklenince bir kez nereye gittiği söylenir.
        _dialogs.OnSettings = () => _ears.HasKey = true;
        await Last<ChoiceItem>().PickCommand.ExecuteAsync(Last<ChoiceItem>().Choices[0]);
        Assert.Equal(L.T("voice.consent"), Last<ChoiceItem>().Question);
        Assert.Contains("Google", Last<ChoiceItem>().Question);
        Assert.Equal(0, _mic.Opened);

        _writer.Says = _ => Task.FromResult("Miksi dengele.");
        await Last<ChoiceItem>().PickCommand.ExecuteAsync(Last<ChoiceItem>().Choices[0]);
        Assert.True(_settings.VoiceAllowed);
        Assert.Equal((1, 1), (_mic.Opened, _mic.Closed));
        Assert.Contains(_vm.Chat.OfType<TextItem>(), t => t is { Kind: TextKind.User, Text: "Miksi dengele." });
        Assert.Single(_model.Sent);
        Assert.Equal("", _vm.Draft);

        // İzin bir kezdir; yarım yazılmış ileti sesle tamamlanır ama kendiliğinden gitmez.
        _vm.Draft = "Nakaratta";
        await Speak("bası kıs.");
        Assert.Equal("Nakaratta bası kıs.", _vm.Draft);
        Assert.Single(_model.Sent);
        Assert.Empty(_live.Writes);
    });

    [Fact]
    public Task Sesle_onay_yalniz_tek_ve_geri_alinabilir_planda_gecer() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks }, FakeModel.Option("Öteki") with { Actions = TwoTracks }));
        await Speak("miksi dengele");
        await Speak("Uygula.");
        Assert.Equal(L.T("voice.several"), Last<TextItem>().Text);
        Assert.Empty(_live.Writes);

        // Geri alınamayan adım düğmeyle onaylanır.
        _vm.NewChatCommand.Execute(null);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Sil") with { Actions = [new("delete_track", (JsonObject)JsonNode.Parse("""{"track_index":2}""")!, "")] }));
        await Speak("fazla kanalı sil");
        Assert.NotEqual("", Last<ProposalItem>().PermanentText);
        await Speak("uygula");
        Assert.Equal(L.T("voice.needsCard"), Last<TextItem>().Text);
        Assert.Empty(_live.Writes);

        _vm.NewChatCommand.Execute(null);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks }));
        await Speak("miksi dengele");
        var sent = _model.Sent.Count;
        // İçinde geçmesi yetmez; söz yalnız onaydan ibaret olmalı.
        Assert.False(Phrases.Is("cmd.apply", "uygulamadan önce anlat"));
        await Speak("Uygula!");
        Assert.Equal(ProposalState.Applied, Last<ProposalItem>().State);
        Assert.Equal(3, _live.Writes.Count(w => w.Tool == "set_track_settings"));
        await Speak("Geri al.");
        Assert.Equal(ProposalState.Undone, Last<ProposalItem>().State);
        Assert.True(_model.Sent.Count >= sent);
    });

    [Fact]
    public Task Konusmaktan_vazgecilir_sorunlar_soylenir() => Sta.RunAsync(async () =>
    {
        (_ears.HasKey, _settings.VoiceAllowed, _settings.AskBeforeSending) = (true, true, false);
        await _c.RefreshAsync(default);
        var said = 0;
        IEnumerable<double> Endless() { for (var i = 0; ; i++) { Thread.Sleep(5); Volatile.Write(ref said, i); yield return i < 5 ? 0.001 : 0.3; } }
        // Esc yalnız konuşmayı keser: not yazılmaz, hiçbir şey gönderilmez.
        _mic.Frames = Endless();
        var talking = _vm.TalkCommand.ExecuteAsync(null);
        await Until(() => _vm.IsListening);
        Assert.Equal((L.T("voice.listening"), L.T("voice.done")), (_vm.VoiceText, _vm.TalkText));
        _vm.StopCommand.Execute(null);
        await talking;
        Assert.Empty(_vm.Chat);
        Assert.Empty(_writer.Heard);
        Assert.False(_mic.IsOpen);

        // İkinci basış susmayı beklemez; yazıya çevrilirken de vazgeçilebilir.
        _mic.Frames = Endless();
        _writer.Says = async ct => { await Task.Delay(Timeout.Infinite, ct); return ""; };
        said = 0;
        talking = _vm.TalkCommand.ExecuteAsync(null);
        // Söz gerçekten başlamadan basılırsa yazıya çevrilecek bir şey olmaz.
        await Until(() => _vm.IsListening && Volatile.Read(ref said) > 12);
        await _vm.TalkCommand.ExecuteAsync(null);
        await Until(() => _vm.Voice == VoiceState.Writing);
        Assert.False(_mic.IsOpen);
        Assert.True(_vm.CancelVoice());
        await talking;
        Assert.Empty(_vm.Chat);
        Assert.Empty(_model.Sent);

        _mic.Frames = FakeMicrophone.Speech;
        await Speak("");
        Assert.Equal(L.T("voice.nothing"), Last<TextItem>().Text);
        _mic.Frames = FakeMicrophone.Of((0, 20));
        await Speak("uydurma");
        Assert.Equal(L.T("voice.muted"), Last<TextItem>().Text);
        _mic.Fails = new IOException("yok");
        await Speak("uydurma");
        Assert.Equal(L.T("voice.noMic"), Last<TextItem>().Text);
        Assert.Empty(_model.Sent);
        Assert.False(_vm.IsBusy);
    });

    [Fact]
    public Task Is_surerken_sesle_durdurulur() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Cancel = new();
        _model.Answer = (_, _) => _model.Cancel.Task;
        var work = Send("miksi dengele");
        await Until(() => _model.Sent.Count == 1);
        await Speak("Dur.");
        await work;
        Assert.False(_vm.IsBusy);
        Assert.Contains(_vm.Chat.OfType<TextItem>(), t => t.Text == L.T("ui.stopped"));
    });
}
