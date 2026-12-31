using System.Text.Json.Nodes;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Screen;

namespace Overtone.Pilot.Tests;

/// <summary>Şartnamedeki üç istek, uygulamanın gerçek görünüm modeli ve sahte Live ile.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class AcceptanceTests : IDisposable
{
    private sealed class Host(FakeLive l) : IServerHost
    {
        public Core.Mcp.IToolClient Client => l;
        public event Action? Closed { add { } remove { } }
        public ValueTask DisposeAsync() => default;
    }

    private sealed class Dialogs : IDialogs
    {
        public string? Audio;
        public string? PickAudio() => Audio;
        public string? PickServer() => null;
        public IReadOnlyList<string> PickDocuments() => [];
        public void OpenSettings() { }
        public void OpenScreen() { }
    }

    private readonly TempDir _d = new();
    private readonly FakeLive _live = new();
    private readonly FakeModel _model = new();
    private readonly Dialogs _dialogs = new();
    private readonly LockBook _locks = new();
    private readonly LiveConnection _c;
    private readonly MainViewModel _vm;
    private readonly PilotSettings _settings = new();

    public AcceptanceTests()
    {
        _c = new((_, _) => Task.FromResult<IServerHost>(new Host(_live)), () => "x", new PilotLog(null));
        var paths = new AppPaths(_d.Root);
        _vm = new(new(_settings, paths, new PilotLog(null), _c, _locks, new StopGate(), new Journal(paths.Journal), new McpAudioAnalysis(() => _c.Gateway), new AbPlayer(), new Library(paths.Library),
            _model, new NoKey(), new Win32ScreenHost(), _dialogs, a => a())) { BridgeListening = () => true };
        _live.Audio = (_, _) => (JsonObject)JsonNode.Parse("""{"start_seconds":0,"analyzed_seconds":10,"duration_seconds":10,"partial":false,"channels":[{"rms_dbfs":-14,"crest_factor_db":11,"sample_peak_dbfs":-3}],"loudness":{"integrated_lufs":-13.2,"true_peak_dbtp":-2.5}}""")!;
    }

    private sealed class NoKey : ICredentialStore { public string? Read() => null; public void Save(string s) { } public void Delete() { } }

    public void Dispose() { _vm.DisposeAsync().AsTask().Wait(); _d.Dispose(); }

    private async Task Send(string text) { _vm.Draft = text; await _vm.SendCommand.ExecuteAsync(null); }
    private T Last<T>() where T : ChatItem => _vm.Chat.OfType<T>().Last();

    [Fact]
    public async Task Nakarat_istegi_bolum_sorar_uc_oneri_verir_yalniz_onaylanani_uygular_ve_geri_alir()
    {
        await _c.RefreshAsync(default);
        _vm.Tracks[2].IsLocked = true;
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(
            FakeModel.Option("Bası kıs", new DraftStep("track_volume", "t2", 0.66, null)),
            FakeModel.Option("Kick'e yer aç", new DraftStep("device_parameter", "t1", -2, null, null, 0, 1, "1 Gain A"), new DraftStep("track_pan", "t2", 0.05, null)),
            FakeModel.Option("Gitarı kıs", new DraftStep("track_volume", "t3", 0.5, null))));

        await Send("Nakarat fazla doldu. Kick'le bası biraz ayır, gitarın karakteri ve davulun groove'u kalsın. Yeni katman ekleme. Önce ne yapacağını göster.");
        // Aynı adlı iki gitar ayırt edilir.
        var which = Last<ChoiceItem>();
        Assert.Equal(2, which.Choices.Count);
        Assert.NotEqual(which.Choices[0].Label, which.Choices[1].Label);
        await which.PickCommand.ExecuteAsync(which.Choices[0]);

        // Setde nakarat yok: mevcut loop önerilir, ölçü de seçilebilir.
        var section = Last<ChoiceItem>();
        Assert.True(section.AsksBars);
        Assert.Empty(_model.Sent);
        await section.PickCommand.ExecuteAsync(section.Choices.Single());
        Assert.Equal((32, 64), (_vm.Section!.StartBeat, _vm.Section.EndBeat));

        var cloud = Last<PayloadItem>();
        Assert.Empty(_model.Sent);
        Assert.Contains("KİLİTLİ", cloud.Preview);
        Assert.DoesNotContain(@"C:\", cloud.Preview);
        await cloud.SendCommand.ExecuteAsync(null);

        var cards = _vm.Chat.OfType<ProposalItem>().ToList();
        Assert.Equal(3, cards.Count);
        Assert.False(cards[2].ApplyCommand.CanExecute(null));
        Assert.Empty(_live.Writes);
        Assert.Equal("Kick ve bası ayır", _vm.Goal);
        Assert.Contains("Yeni katman ekleme", _vm.Constraints);
        Assert.Single(_vm.LockedTracks);
        Assert.True(_vm.HasContext);

        Assert.True(cards[1].ApplyCommand.CanExecute(null));
        await cards[1].ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ProposalState.Applied, cards[1].State);
        Assert.Equal((ProposalState.Superseded, ProposalState.Superseded), (cards[0].State, cards[2].State));
        Assert.Equal(2, _live.Writes.Count());
        Assert.Equal((-2, 0.05, 0.7123456789), (_live.Tracks[0].Devices[0].Parameters[1].Value, _live.Tracks[1].Pan, _live.Tracks[1].Volume));
        Assert.True(cards[1].CanDecide);

        await Send("geri al");
        Assert.Equal((0, 0), (_live.Tracks[0].Devices[0].Parameters[1].Value, _live.Tracks[1].Pan));
        Assert.Equal(ProposalState.Undone, cards[1].State);
    }

    [Fact]
    public async Task Mastering_istegi_dosya_yoksa_bounce_ister_varsa_yalniz_onu_olcer()
    {
        await _c.RefreshAsync(default);
        const string text = "Mastering öncesi headroom ve dinamikleri kontrol et, projeye dokunma.";
        await Send(text);
        Assert.Single(Last<ChoiceItem>().Choices);
        Assert.Empty(_live.Writes);
        Assert.Empty(_model.Sent);

        _dialogs.Audio = Wav.Sine(_d.File("bounce.wav"), 1, 0.3f);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Kıs", new DraftStep("track_volume", "t2", 0.5, null))));
        var ask = Last<ChoiceItem>();
        await ask.PickCommand.ExecuteAsync(ask.Choices[0]);
        Assert.Contains("2,50", Last<TextItem>().Text);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Contains("yazma: kapalı", _model.Sent[0].Preview);
        Assert.False(Last<ProposalItem>().ApplyCommand.CanExecute(null));
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Ikinci_verse_istegi_klipleri_okur_degistirmez()
    {
        _live.Locators = [("Verse 1", 0), ("Nakarat", 64), ("Verse 2", 128), ("Outro", 192)];
        _live.Tracks.RemoveAt(3);
        _live.Tracks[1].Clips = [("Bass A", 128, 160)];
        await _c.RefreshAsync(default);
        var clips = "";
        _model.Answer = async (_, tools) => { clips = await tools.ReadArrangementAsync(["t2", "t5"], default); return FakeModel.Reply(FakeModel.Option("Bası dört ölçü sustur")); };
        await Send("İkinci verse'ü sekiz ölçü boyunca nasıl sadeleştiririz?");
        Assert.Equal(128, _vm.Section!.StartBeat);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Contains("ölçü 33–40", clips);
        Assert.Contains("Arrangement klibi yok", clips);
        Assert.False(Last<ProposalItem>().ShowApply);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Anahtarsizken_elle_adim_calisir_model_cagrilmaz()
    {
        _model.HasKey = false;
        await _c.RefreshAsync(default);
        await Send("Bas biraz kısılsın");
        Assert.Empty(_model.Sent);
        _vm.ManualTrack = _vm.Tracks[1];
        _vm.ManualKind = 1;
        _vm.ManualValue = "-0,2";
        await _vm.ProposeManualCommand.ExecuteAsync(null);
        Assert.Equal("Senin seçtiğin değer.", Last<ProposalItem>().Basis);
        await Last<ProposalItem>().ApplyCommand.ExecuteAsync(null);
        Assert.Equal(-0.2, _live.Tracks[1].Pan);
        Assert.Contains("ses", Last<ProposalItem>().Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Okunamayan_otomasyonda_uygula_kullanici_onayina_kadar_kapali()
    {
        _live.SavedLanes = null;
        await _c.RefreshAsync(default);
        (_vm.ManualTrack, _vm.ManualKind, _vm.ManualValue) = (_vm.Tracks[0], 1, "0.2");
        await _vm.ProposeManualCommand.ExecuteAsync(null);
        var card = Last<ProposalItem>();
        Assert.False(card.ApplyCommand.CanExecute(null));
        card.Acknowledged = true;
        Assert.True(card.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Set_yeniden_yuklenince_kilit_kaybolmaz()
    {
        await _c.RefreshAsync(default);
        _vm.Tracks[0].IsLocked = true;
        _live.Scope = "s2";
        await _c.RefreshAsync(default);
        Assert.Equal("Kick", _vm.LockedTracks.Single().RawName);
        Assert.True(_locks.IsLocked("s2:1"));
    }

    [Fact]
    public async Task Ekran_karesi_ayar_kapali_olsa_da_onaysiz_gitmez()
    {
        _settings.ConfirmCloudSummary = false;
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        await _c.RefreshAsync(default);
        await Send("Bas biraz kısılsın");
        Assert.Single(_model.Sent);
        _vm.Frame = new AttachedFrame(new CapturedWindow(new(7, "Eklenti", 1), new(0, 0, 10, 10), new byte[400]), new ScreenFrame("Eklenti", [1], 10, 10), (_, _) => []);
        await Send("Bu eklentide ne görüyorsun?");
        Assert.Single(_model.Sent);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Equal(2, _model.Sent.Count);
    }

    [Fact]
    public async Task Iki_dosya_acilinca_karsilastir_A_ve_B_yapar()
    {
        await _c.RefreshAsync(default);
        await _vm.DropAudioAsync(Wav.Sine(_d.File("a.wav"), 1, 0.2f));
        await _vm.DropAudioAsync(Wav.Sine(_d.File("b.wav"), 1, 0.4f));
        _live.Audio = (_, _) => (JsonObject)JsonNode.Parse("""{"a":{"loudness":{"integrated_lufs":-20}},"b":{"loudness":{"integrated_lufs":-14}},"delta":{"lufs_delta_lu":6,"band_deltas":{}}}""")!;
        await _vm.Audio.CompareAsync();
        Assert.Equal(["A", "B"], _vm.Audio.Items.Select(i => i.Badge));
        Assert.True(_vm.Audio.HasPair);
        Assert.Equal((0, -6), (_vm.Audio.Comparison!.Match.GainADb, _vm.Audio.Comparison.Match.GainBDb));
    }
}
