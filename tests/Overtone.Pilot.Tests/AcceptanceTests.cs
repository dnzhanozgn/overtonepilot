using System.Text.Json.Nodes;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.App.Views;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Screen;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.Tests;

/// <summary>Şartnamedeki üç istek, uygulamanın gerçek görünüm modeli ve sahte Live ile.</summary>
[Trait("Kategori", "Adaptor")]
public sealed partial class AcceptanceTests : IDisposable
{
    private readonly Xunit.Abstractions.ITestOutputHelper output;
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
        public Action? OnSettings;
        public void OpenSettings() => OnSettings?.Invoke();
        public void OpenConnections() => OnSettings?.Invoke();
        public void OpenScreen() { }
        public Action<Uri>? OnBrowser;
        public void OpenBrowser(Uri address) => OnBrowser?.Invoke(address);
    }

    private readonly TempDir _d = new();
    private readonly FakeLive _live = new();
    private readonly FakeModel _model = new();
    private readonly FakeListener _ears = new();
    private readonly Dialogs _dialogs = new();
    private readonly SunoTests.Vault _sunoVault = new();
    private readonly SunoTests.FakeSuno _sunoNet = new();
    private SoundTests.Files _sunoFiles = null!;
    private readonly LockBook _locks = new();
    private readonly LiveConnection _c;
    private Task _serverStarts = Task.CompletedTask;
    private readonly MainViewModel _vm;
    private readonly PilotSettings _settings = new() { AskBeforeSending = true };

    public AcceptanceTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        this.output = output;
        _c = new(async (_, _) => { await _serverStarts; return new Host(_live); }, () => "x", new PilotLog(null));
        var paths = new AppPaths(_d.Root);
        // 120 BPM'de 2 saniye tam bir ölçüdür.
        _sunoFiles = new(File.ReadAllBytes(Wav.Sine(_d.File("suno-kaynak.wav"), 2, 0.2f)));
        var suno = new SunoAccount(_sunoVault, new HttpClient(_sunoNet));
        _vm = new(new(_settings, paths, new PilotLog(null), _c, _locks, new StopGate(), new Journal(paths.Journal), new McpAudioAnalysis(() => _c.Gateway), new AbPlayer(), new Library(paths.Library),
            _model, new NoKey(), _ears, new NoKey(), new Win32ScreenHost(), suno, new(suno, _d.File("Suno"), new HttpClient(_sunoFiles)) { Pause = TimeSpan.FromMilliseconds(5), Patience = TimeSpan.FromSeconds(3) }, _dialogs, a => a()) { Microphone = _mic, Transcriber = _writer }) { BridgeListening = () => true };
        _live.Audio = (_, _) => (JsonObject)JsonNode.Parse("""{"start_seconds":0,"analyzed_seconds":10,"duration_seconds":10,"partial":false,"channels":[{"rms_dbfs":-14,"crest_factor_db":11,"sample_peak_dbfs":-3}],"loudness":{"integrated_lufs":-13.2,"true_peak_dbtp":-2.5}}""")!;
    }

    private sealed class NoKey : ICredentialStore { public string? Read() => null; public void Save(string s) { } public void Delete() { } }

    public void Dispose() { _vm.DisposeAsync().AsTask().Wait(); _d.Dispose(); }

    private async Task Send(string text) { _vm.Draft = text; await _vm.SendCommand.ExecuteAsync(null); }
    private T Last<T>() where T : ChatItem => _vm.Chat.OfType<T>().Last();

    [Fact]
    public Task Nakarat_istegi_bolum_sorar_uc_oneri_verir_yalniz_onaylanani_uygular_ve_geri_alir() => Sta.RunAsync(async () =>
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
    });

    [Fact]
    public Task Kitap_sorusu_bolum_sanilmaz_gecilen_kartin_iletisi_kaybolmaz() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(new ModelReply("Evet, iki kitaptan yararlandım.", "", [], null, [], null));
        await Send("ben developerın, pilot. sana yüklediğim kitaplardan faydalandın mı?");
        Assert.Empty(_vm.Chat.OfType<ChoiceItem>());
        Assert.Contains("kitaplardan faydalandın mı?", _model.Sent.Single().Preview);

        // Kart açıkken yeni bir şey yazılırsa kart kapanır, yanıtsız ileti yenisiyle birlikte ve yalnız bir kez gider.
        await Send("Nakarat fazla doldu, projeye dokunma.");
        Assert.True(Last<ChoiceItem>().IsOpen);
        Assert.Single(_model.Sent);
        await Send("?");
        Assert.False(Last<ChoiceItem>().IsOpen);
        Assert.Equal(["Nakarat fazla doldu, projeye dokunma.", "?"], _model.Sent[1].Parts.TakeLast(2).Select(p => p.Text));
        Assert.Contains("yazma: kapalı", _model.Sent[1].Preview);
        await Send("teşekkürler");
        Assert.DoesNotContain(_model.Sent[2].Parts, p => p.Tag == "yanitsiz_mesaj");
    });

    private void FakeRecorder(List<string> order, Func<int, bool>? works = null)
    {
        var n = 0;
        _live.Record = a =>
        {
            if (a["job_id"] is null) { order.Add("kayıt"); return new() { ["status"] = "recording", ["job_id"] = "j", ["progress"] = 0.5 }; }
            if (works?.Invoke(n) == false || a["cancel"] is not null) return new() { ["status"] = "cancelled" };
            return new() { ["status"] = "completed", ["file_path"] = Wav.Sine(_d.File($"k{n}.wav"), 1, n++ == 0 ? 0.2f : 0.4f), ["capture"] = new JsonObject { ["cropped"] = true } };
        };
        _live.Audio = (_, _) => (JsonObject)JsonNode.Parse("""{"a":{"loudness":{"integrated_lufs":-20}},"b":{"loudness":{"integrated_lufs":-14}},"delta":{"lufs_delta_lu":6,"band_deltas":{}}}""")!;
        _live.OnWrite = (tool, _) => { order.Add(tool); return null; };
    }

    private static readonly DraftAction[] TwoTracks =
    [
        new("set_track_settings", new JsonObject { ["track_index"] = 0, ["pan"] = 0.25 }, "Yer açar"),
        new("set_track_settings", new JsonObject { ["track_index"] = 1, ["volume"] = 0.5 }, "Yer açar"),
        new("set_track_settings", new JsonObject { ["track_index"] = 1, ["pan"] = -0.25 }, "Yer açar"),
    ];

    [Fact]
    public Task Olcerek_uygula_tek_izinle_once_kaydeder_uygular_sonra_kaydeder_ve_sonucu_modele_verir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var order = new List<string>();
        FakeRecorder(order);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks }));
        await Send("miksi dengele");
        var card = Last<ProposalItem>();
        Assert.True(card.ShowMeasure);
        await card.MeasureCommand.ExecuteAsync(null);
        var ask = Last<RecordItem>();
        // İzinden önce ne kayıt ne yazma olur.
        Assert.Empty(order);
        Assert.Equal(ProposalState.Open, card.State);
        await ask.AllowCommand.ExecuteAsync(null);
        Assert.Equal(["kayıt", "set_track_settings", "set_track_settings", "set_track_settings", "kayıt"], order);
        Assert.Equal(ProposalState.Applied, card.State);
        Assert.Equal(["A", "B"], _vm.Audio.Items.Select(i => i.Badge));
        Assert.Equal(-6, _vm.Audio.Comparison!.Match.GainBDb);
        Assert.Equal(2, _model.Sent.Count);
        Assert.Contains("A/B ham fark (B−A): LUFS 6", _model.Sent[1].Parts.Single(p => p.Tag == "olcumler").Text);
    });

    [Fact]
    public Task Onceki_hal_kaydedilemezse_plan_uygulanmaz_engel_zorlanmaz() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var order = new List<string>();
        FakeRecorder(order, _ => false);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks }));
        await Send("miksi dengele");
        var card = Last<ProposalItem>();
        await card.MeasureCommand.ExecuteAsync(null);
        await Last<RecordItem>().AllowCommand.ExecuteAsync(null);
        Assert.Equal(["kayıt"], order);
        Assert.Equal(ProposalState.Open, card.State);
        Assert.Contains("Plan uygulanmadı", Last<RecordItem>().Message);

        _live.Tracks[2].Arm = true;
        await card.MeasureCommand.ExecuteAsync(null);
        Assert.False(Last<RecordItem>().AllowCommand.CanExecute(null));
        Assert.True(_live.Tracks[2].Arm);
        // Ölçüm olmadan uygulamak hâlâ mümkün.
        Assert.True(card.ApplyCommand.CanExecute(null));
    });

    // ---- Dinleme ----

    private string Tone(string name = "miks.wav", float gain = 0.3f) => Wav.Sine(_d.File(name), 4, gain);

    [Fact]
    public Task Sorulsun_ayari_aciksa_once_sorar_izinle_duyar_ve_bir_daha_sormaz() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        (_ears.HasKey, _settings.AskBeforeListening) = (true, true);
        await _c.RefreshAsync(default);
        await _vm.DropAudioAsync(Tone());
        var got = "";
        _model.Answer = async (_, tools) =>
        {
            got = await tools.ListenAsync(new(["S1"], null, null, "Bas vuruşu örtüyor mu?"), default);
            return FakeModel.Reply(FakeModel.Option("Bası kıs", new DraftStep("track_volume", "t2", 0.66, null)) with { BasisKind = "listening" });
        };
        var turn = Send("miks nasıl duyuluyor");
        await Until(() => _vm.Chat.OfType<ListenItem>().Any());
        // İzin verilmeden hiçbir ses gitmez.
        Assert.Empty(_ears.Heard);
        // Mono küçükken de yanıt beklediği görünür.
        Assert.True(_vm.NeedsMain);
        var card = Last<ListenItem>();
        Assert.Contains("0:04", card.What);
        card.AlwaysCommand.Execute(null);
        await turn;
        Assert.Contains("Bas vuruşu örtüyor.", got);
        Assert.Contains("sahte-kulak", got);
        Assert.Contains("Bas vuruşu örtüyor mu?", _ears.Heard.Single().Context);
        Assert.DoesNotContain("miks.wav", _ears.Heard[0].Context);
        Assert.Equal("listening", Last<ProposalItem>().P.BasisKind);
        Assert.Contains("S1", _model.Sent[0].Parts.Single(p => p.Tag == "dinleme").Text);
        Assert.False(_settings.AskBeforeListening);

        await Send("bir daha dinle");
        Assert.Equal(2, _ears.Heard.Count);
        Assert.Single(_vm.Chat.OfType<ListenItem>());
        // Araç sonucu olarak görülen dinleme ayrıca yinelenmez.
        Assert.DoesNotContain(_model.Sent[1].Parts, p => p.Tag == "duyulanlar");
    });

    [Fact]
    public Task Dinletilmezse_ses_gitmez_ve_duyuma_dayanan_plan_varsayim_sayilir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        (_ears.HasKey, _settings.AskBeforeListening) = (true, true);
        await _c.RefreshAsync(default);
        await _vm.DropAudioAsync(Tone());
        var got = "";
        _model.Answer = async (_, tools) =>
        {
            got = await tools.ListenAsync(new([], null, null, "?"), default);
            return FakeModel.Reply(FakeModel.Option("Bası kıs", new DraftStep("track_volume", "t2", 0.66, null)) with { BasisKind = "listening" });
        };
        var turn = Send("miks nasıl duyuluyor");
        await Until(() => _vm.Chat.OfType<ListenItem>().Any());
        Last<ListenItem>().DeclineCommand.Execute(null);
        await turn;
        Assert.Contains("dinletmek istemedi", got);
        Assert.Empty(_ears.Heard);
        Assert.True(_settings.AskBeforeListening);
        Assert.Equal("hypothesis", Last<ProposalItem>().P.BasisKind);

        // Durdur, açık duran izin kartını kapatır ve hiçbir şey göndermez.
        turn = Send("miks nasıl duyuluyor");
        await Until(() => _vm.Chat.OfType<ListenItem>().Count() == 2);
        _vm.StopCommand.Execute(null);
        await turn.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(Last<ListenItem>().IsOpen);
        Assert.Empty(_ears.Heard);
        Assert.False(_vm.IsBusy);
    });

    [Fact]
    public Task Pilota_dinlet_dugmesi_duyulanlari_bir_kez_modele_verir_yarim_turda_kaybetmez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _ears.HasKey = true;
        await _c.RefreshAsync(default);
        await _vm.DropAudioAsync(Tone());
        _model.Answer = (_, _) => throw new ModelException(ModelFailure.Offline, "yok");
        await _vm.LetListenCommand.ExecuteAsync(null);
        Assert.Contains("Bas vuruşu örtüyor.", _model.Sent[0].Parts.Single(p => p.Tag == "duyulanlar").Text);
        _model.Answer = (_, _) => Task.FromResult(new ModelReply("Dinledim.", "", [], null, [], null));
        await Send("ne duydun");
        Assert.Contains(_model.Sent[1].Parts, p => p.Tag == "duyulanlar");
        await Send("peki");
        Assert.DoesNotContain(_model.Sent[2].Parts, p => p.Tag == "duyulanlar");
        Assert.Single(_ears.Heard);

        // Sessiz dosya boşuna gönderilmez.
        await _vm.DropAudioAsync(Tone("sus.wav", 0));
        await _vm.LetListenCommand.ExecuteAsync(null);
        Assert.Single(_ears.Heard);
    });

    /// <summary>Gerçek sunucu gibi: Live çalıyorken ya da kol açıkken kayda girmez.</summary>
    private void StrictRecorder(List<string> order)
    {
        FakeRecorder(order);
        var inner = _live.Record!;
        _live.Record = a =>
        {
            Assert.False(_live.Playing);
            Assert.DoesNotContain(_live.Tracks, t => t.Arm);
            return inner(a);
        };
    }

    [Fact]
    public Task Dinle_denince_kart_cikmaz_calan_durur_kol_gecici_kapanir_ayni_turda_duyulur() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _ears.HasKey = true;
        await _c.RefreshAsync(default);
        var order = new List<string>();
        StrictRecorder(order);
        (_live.Tracks[2].Arm, _live.Playing) = (true, true);
        var got = "";
        _model.Answer = async (_, tools) =>
        {
            got = await tools.ListenAsync(new([], null, null, "Denge nasıl?", 5, 8), default);
            // Aynı ölçüler aynı turda ikinci kez çalınmaz.
            await tools.ListenAsync(new([], null, null, "Alt uç nasıl?", 5, 8), default);
            return new ModelReply("Dinledim.", "", [], null, [], null);
        };
        await Send("projemi dinle");
        Assert.DoesNotContain(_vm.Chat, x => x is RecordItem or ListenItem or ChoiceItem);
        Assert.Contains("Bas vuruşu örtüyor.", got);
        Assert.Equal(1, order.Count(x => x == "kayıt"));
        var rec = _live.Calls.First(c => c.Tool == "record_section").Args;
        Assert.Equal((16, 32), ((double)rec["start_beat"]!, (double)rec["end_beat"]!));
        Assert.Equal(2, _ears.Heard.Count);
        // Kol geri açılır, başka hiçbir ayara dokunulmaz.
        Assert.True(_live.Tracks[2].Arm);
        Assert.All(_live.Writes.Where(w => w.Tool == "set_track_settings"), w => Assert.NotNull(w.Args["arm"]));
        Assert.All(_live.Writes, w => Assert.Contains(w.Tool, new[] { "record_section", "set_track_settings", "transport" }));
        Assert.DoesNotContain(_vm.Chat, x => x is ThinkingItem);
        Assert.Single(_model.Sent);
    });

    [Fact]
    public Task Eksik_baglanti_acilista_soylenir_hepsi_tek_pencereden_kurulur() => Sta.RunAsync(async () =>
    {
        _live.LiveVersion = "12.1.0";
        // Live'a daha bakılmadı; eksik diye yazılmaz.
        _vm.OpenLinksCommand.Execute(null);
        Assert.DoesNotContain("Live", _vm.MissingLinks);
        Assert.Contains("Gemini", _vm.MissingLinks);
        await _c.RefreshAsync(default);
        Assert.Contains("tam performansla", _vm.MissingLinks);
        // Suno isteğe bağlıdır; bağlı değilken uyarı verilmez, ne olacağı satırında yazar.
        Assert.DoesNotContain("Suno", _vm.MissingLinks);

        using var links = new ConnectionsViewModel(_vm);
        Assert.True(links.Live.IsOn);
        Assert.Equal("", links.Live.Button);
        Assert.False(links.Claude.Save("yanlış anahtar"));
        Assert.Contains("sk-ant-", links.Claude.Status);
        Assert.False(links.Gemini.Save("kısa"));

        // Suno: bağlan, beklerken vazgeç, yeniden bağlan, kes.
        Assert.Equal((false, "Bağlan"), (links.Suno.IsOn, links.Suno.Button));
        Assert.Contains("MIDI olarak yazar", links.Suno.Text);
        var opened = new TaskCompletionSource<Uri>();
        _dialogs.OnBrowser = u => opened.TrySetResult(u);
        var waiting = links.Suno.Act.ExecuteAsync(null);
        await opened.Task;
        Assert.Contains("bekliyor", links.Suno.Status);
        await links.Suno.Act.ExecuteAsync(null);
        await waiting;
        Assert.Equal((false, "Bağlan", "Bağlı değil."), (links.Suno.IsOn, links.Suno.Button, links.Suno.Status));
        _dialogs.OnBrowser = u => _ = SunoTests.Return(u);
        await links.Suno.Act.ExecuteAsync(null);
        Assert.Equal((true, "Bağlantıyı kes"), (links.Suno.IsOn, links.Suno.Button));
        Assert.Contains("2 araç", links.Suno.Status);
        Assert.True(_vm.CanUseSuno);
        // Hesabın planı ses üretmeye yetmiyorsa bağlı görünür ama iş MIDI'ye döner; yeniden bağlanınca baştan denenir.
        _vm.SunoPlan(true);
        Assert.False(_vm.CanUseSuno);
        await links.CheckSunoAsync();
        Assert.Contains("yetmiyor", links.Suno.Status);
        _vm.SunoPlan(false);
        _vm.OpenLinksCommand.Execute(null);
        Assert.DoesNotContain("Suno", _vm.MissingLinks);

        _dialogs.OnSettings = () => _ears.HasKey = true;
        _vm.OpenLinksCommand.Execute(null);
        Assert.DoesNotContain("Gemini", _vm.MissingLinks);
        await links.Suno.Act.ExecuteAsync(null);
        Assert.False(links.Suno.IsOn);
        Assert.Null(_sunoVault.Secret);
    });

    [Fact]
    public Task Yeni_sohbet_konusmayi_temizler_is_surerken_kapalidir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var gate = new TaskCompletionSource<ModelReply>();
        _model.Answer = (_, _) => gate.Task;
        var turn = Send("Bası biraz kıs");
        Assert.False(_vm.NewChatCommand.CanExecute(null));
        gate.SetResult(FakeModel.Reply(FakeModel.Option("x")));
        await turn;
        Assert.True(_vm.NewChatCommand.CanExecute(null));
        Assert.True(_vm.HasContext);
        _vm.NewChatCommand.Execute(null);
        Assert.Empty(_vm.Chat);
        Assert.True(_vm.IsEmpty);
        Assert.False(_vm.HasContext);
    });

    private const string SunoLogin = """{"Client":"istemci","Secret":null,"Refresh":"yenileme"}""";
    private static ModelReply WithSound(SoundDraft d) => FakeModel.Reply() with { Sound = d };

    [Fact]
    public Task Istenen_ses_sunodan_uretilir_dinlenir_ve_onayla_yerine_konur() => Sta.RunAsync(async () =>
    {
        _live.LiveVersion = "12.1.0";
        _sunoVault.Secret = SunoLogin;
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(WithSound(new("crisp hat loop, no melody", "Hat loop", true, "Am", true, 32, false, 64)));
        await Send("9. ölçüye bir hat loop'u ekle");
        Assert.Contains("Suno'dan ses: bağlı", _model.Sent[^1].Preview);
        var card = Assert.IsType<SoundItem>(_vm.Chat[^1]);
        await Until(() => card.Price.Contains("10"));
        Assert.Equal("Loop  ·  120 BPM  ·  Am  ·  ölçü 9 → ölçü 17", card.Facts);
        Assert.DoesNotContain(_sunoNet.Called, c => c.Tool == "sounds-create");

        await card.MakeCommand.ExecuteAsync(null);
        Assert.Equal(2, card.Takes.Count);
        Assert.False(card.IsOpen);
        Assert.Empty(_live.Writes);

        await card.Takes[1].PlaceCommand.ExecuteAsync(null);
        var plan = _vm.Chat.OfType<ProposalItem>().Single();
        Assert.True(plan.State == ProposalState.Applied, string.Join(" | ", plan.Issues) + plan.Message);
        var made = _live.Tracks[^1];
        Assert.Equal("Hat loop", made.Name);
        Assert.False(made.Slots[0].Warping);
        var clip = Assert.Single(made.Clips);
        Assert.Equal((32, 64), (clip.Start, Math.Round(clip.End, 3)));
        Assert.Single(_sunoNet.Called, c => c.Tool == "sounds-create");

        await plan.UndoCommand.ExecuteAsync(null);
        Assert.DoesNotContain(_live.Tracks, t => t.Name == "Hat loop");
    });

    /// <summary>Live 11 dosyadan ses klibi açtırmaz. Suno bağlı olsa da kredi harcanmaz; kullanıcı da neyin Live 12 istediğini görür.</summary>
    [Fact]
    public Task Live_11de_suno_kredisi_harcanmaz_ve_sinirlar_soylenir() => Sta.RunAsync(async () =>
    {
        _sunoVault.Secret = SunoLogin;
        _settings.AskBeforeSending = false;
        Assert.False(_vm.IsOlderLive);
        await _c.RefreshAsync(default);
        Assert.True(_vm.IsOlderLive);
        Assert.Contains("Live 12", new ConnectionsViewModel(_vm).Live.Status);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        await Send("9. ölçüye bir hat loop'u ekle");
        Assert.Contains("Suno'dan ses: kullanılamıyor", _model.Sent[^1].Preview);
        Assert.Contains("sıfırdan nota yazma: açık", _model.Sent[^1].Preview);
        Assert.Empty(_sunoNet.Called);
        _live.LiveVersion = "12.1.0";
        await _c.RefreshAsync(default);
        Assert.False(_vm.IsOlderLive);
        Assert.True(_vm.CanUseSuno);
        Assert.DoesNotContain("Live 12", new ConnectionsViewModel(_vm).Live.Status);
    });

    [Fact]
    public Task Yarida_kalan_uretim_yeniden_kredi_harcamaz_indirme_hakki_dugmede_yazar() => Sta.RunAsync(async () =>
    {
        _live.LiveVersion = "12.1.0";
        _sunoVault.Secret = SunoLogin;
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(WithSound(SoundTests.Riser));
        await Send("9. ölçüden önce bir riser ekle");
        var card = Assert.IsType<SoundItem>(_vm.Chat[^1]);
        var usual = _sunoNet.Reply;
        _sunoNet.Reply = (t, a) => t == "audio-wait" ? (false, """{"error":"x","code":"server_error"}""") : usual(t, a);
        await card.MakeCommand.ExecuteAsync(null);
        Assert.True(card.IsOpen);
        Assert.Equal("Yeniden bak", card.MakeText);
        _sunoNet.Reply = (t, a) => t == "audio-download" && a["confirm"] is null ? (true, """{"status":"requires_credit"}""") : usual(t, a);
        await card.MakeCommand.ExecuteAsync(null);
        Assert.Single(_sunoNet.Called, c => c.Tool == "sounds-create");
        Assert.Empty(_sunoFiles.Asked);
        Assert.Contains("indirme hakkı", card.Takes[0].PlaceText);
        // Dosya inmeden dinlemek Suno'nun sayfasını açar.
        Uri? opened = null;
        _dialogs.OnBrowser = u => opened = u;
        card.Takes[0].PlayCommand.Execute(null);
        Assert.Equal("https://suno.com/song/aaaa-1", opened!.AbsoluteUri);
        await card.Takes[0].PlaceCommand.ExecuteAsync(null);
        // Riser 9. ölçünün başında biter.
        Assert.Equal((28, 32), (_live.Tracks[^1].Clips[0].Start, Math.Round(_live.Tracks[^1].Clips[0].End, 3)));
    });

    /// <summary>Suno planı yetmeyen kullanıcı yeniden yazmak zorunda kalmaz; sonraki istekte de Suno kartı çıkmaz.</summary>
    [Fact]
    public Task Suno_plani_yetmeyince_parca_midi_olarak_hazirlanir() => Sta.RunAsync(async () =>
    {
        _live.LiveVersion = "12.1.0";
        _sunoVault.Secret = SunoLogin;
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(WithSound(SoundTests.Riser));
        await Send("9. ölçüden önce bir riser ekle");
        var card = Assert.IsType<SoundItem>(_vm.Chat[^1]);
        _sunoNet.Reply = (_, _) => (false, """{"error":"no","code":"feature_not_on_plan"}""");
        await card.MakeCommand.ExecuteAsync(null);
        Assert.Contains("MIDI olarak yazar", card.Message);
        Assert.False(card.IsOpen);
        Assert.Equal(2, _model.Sent.Count);
        Assert.Contains("sıfırdan nota yazma: açık", _model.Sent[1].Preview);
        Assert.Contains(card.Title, _model.Sent[1].Preview);
        Assert.Single(_vm.Chat.OfType<SoundItem>());
        Assert.Empty(_live.Writes);
        Assert.True(_settings.SunoPlanTooSmall);
    });

    [Theory]
    [InlineData("Projeyi aranje et", SunoLogin)]
    [InlineData("9. ölçüye bir riser ekle", null)]
    public Task Duzenleme_isinde_ve_suno_bagli_degilken_ses_karti_cikmaz(string text, string? login) => Sta.RunAsync(async () =>
    {
        _sunoVault.Secret = login;
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(WithSound(SoundTests.Riser));
        await Send(text);
        Assert.DoesNotContain(_vm.Chat, x => x is SoundItem);
        Assert.DoesNotContain(_sunoNet.Called, c => c.Tool == "sounds-create");
    });

    [Fact]
    public Task Hiz_dugmesi_basildikca_degisir_saklanir_ve_modele_soylenir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(new ModelReply("x", "", [], null, [], null));
        string? Told() => _model.Sent[^1].Parts.FirstOrDefault(p => p.Tag == "hiz")?.Text;
        Assert.Equal("Hız: Dengeli", _vm.SpeedText);
        await Send("merhaba");
        Assert.Null(Told());
        var seen = new List<string>();
        for (var k = 0; k < 3; k++) { _vm.NextSpeedCommand.Execute(null); seen.Add(_settings.Effort); }
        Assert.Equal(["high", "low", "medium"], seen);
        _vm.NextSpeedCommand.Execute(null);
        _vm.NextSpeedCommand.Execute(null);
        Assert.Equal(("low", "Hız: Hızlı"), (_settings.Effort, _vm.SpeedText));
        await Send("selam");
        Assert.Equal("hızlı", Told());
        // Eski sürümden kalan en derin düzey özenli görünür, değeri kendiliğinden değişmez.
        _settings.Effort = "max";
        Assert.Equal("Hız: Özenli", _vm.SpeedText);
        Assert.Equal("max", _settings.Effort);
        await Send("bir daha bak");
        Assert.Equal("özenli", Told());
    });

    [Fact]
    public Task Kirpilamayan_kayitta_yalniz_bolum_dinlenir_olmayan_kayit_yinelenmez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _ears.HasKey = true;
        await _c.RefreshAsync(default);
        var (from, count) = (0.0, 0);
        var raw = Tone();
        _live.Record = _ =>
        {
            count++;
            var bounce = new FakeTrack(77, "Bounce") { Clips = [("Bounce", from, from + 200)] };
            _live.Tracks.Add(bounce);
            return new() { ["status"] = "completed", ["track_id"] = _live.Id(bounce), ["file_path"] = raw, ["raw_file_path"] = raw, ["capture"] = new JsonObject { ["cropped"] = false } };
        };
        var got = "";
        _model.Answer = async (_, tools) =>
        {
            for (var i = 0; i < 2; i++) got = await tools.ListenAsync(new([], null, null, "Nasıl?", 2, 2), default);
            return new ModelReply("x", "", [], null, [], null);
        };
        await Send("dinle");
        Assert.Equal((1, 2), (count, _ears.Heard.Count));
        Assert.All(_ears.Heard, h => Assert.Equal(4 * 60 / _live.Tempo, h.Clips[0].StartSeconds, 3));
        // Live başka bir yeri kaydettiyse o ses hiçbir yere gitmez, bölüm de boşuna yeniden çalınmaz.
        from = 384;
        await Send("yine dinle");
        Assert.Equal((2, 2), (count, _ears.Heard.Count));
        Assert.Contains("Kayıt alınamadı", got);
        Assert.DoesNotContain(_live.Tracks, t => t.Name == "Bounce");
    });

    [Fact]
    public Task Secilen_bolum_acik_ses_olsa_da_calinip_dinlenir_dugmesi_de_vardir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        StrictRecorder([]);
        await _vm.DropAudioAsync(Tone());
        var part = Core.Live.BarMath.FromBars(3, 4, 4);
        _vm.PickSectionCommand.Execute(part);
        Assert.False(_vm.CanListenSection);
        _ears.HasKey = true;
        Assert.True(_vm.CanListenSection);
        _model.Answer = async (_, tools) => { if (_model.Sent.Count == 1) await tools.ListenAsync(new([], null, null, "Nasıl?"), default); return new ModelReply("Dinledim.", "", [], null, [], null); };
        await Send("burası nasıl duyuluyor");
        var rec = _live.Calls.First(c => c.Tool == "record_section").Args;
        Assert.Equal((part.StartBeat, part.EndBeat), ((double)rec["start_beat"]!, (double)rec["end_beat"]!));
        Assert.Contains(part.Label, _model.Sent[0].Parts.Single(p => p.Tag == "dinleme").Text);
        await _vm.ListenSectionCommand.ExecuteAsync(null);
        Assert.Equal(2, _ears.Heard.Count);
        Assert.Contains(_model.Sent[1].Parts, p => p.Tag == "duyulanlar");
        Assert.DoesNotContain(_vm.Chat, x => x is RecordItem or ListenItem);
    });

    [Fact]
    public Task Durdur_kaydi_keser_kolu_geri_acar_hicbir_ses_gitmez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _ears.HasKey = true;
        await _c.RefreshAsync(default);
        _live.Tracks[2].Arm = true;
        var recording = false;
        _live.Record = a => { recording = true; return a["cancel"] is not null ? new() { ["status"] = "cancelled" } : new() { ["status"] = "recording", ["job_id"] = "j", ["progress"] = 0.1 }; };
        _live.Before = (tool, _) => { if (tool == "record_section") Thread.Sleep(5); };
        _model.Answer = async (_, tools) => { await tools.ListenAsync(new([], null, null, "?", 1, 4), default); return new ModelReply("x", "", [], null, [], null); };
        var turn = Task.Run(() => Sta.RunAsync(() => Send("dinle")));
        await Until(() => recording);
        _vm.StopCommand.Execute(null);
        await turn.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(_live.Tracks[2].Arm);
        Assert.Empty(_ears.Heard);
        Assert.False(_vm.IsBusy);
    });

    [Fact]
    public Task Projeye_dokunma_kilit_ve_suren_kayitta_live_a_dokunulmaz() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _ears.HasKey = true;
        await _c.RefreshAsync(default);
        StrictRecorder([]);
        var got = "";
        _model.Answer = async (_, tools) => { got = await tools.ListenAsync(new([], null, null, "?", 1, 4), default); return new ModelReply("x", "", [], null, [], null); };
        await Send("projeye dokunma, nasıl duyuluyor");
        Assert.Contains("dokunulmasını istemedi", got);
        // Kullanıcı o an kayıttaysa Live durdurulmaz.
        (_live.RecordMode, _live.Playing) = (true, true);
        await Send("dinle");
        Assert.Contains("Kayıt alınamadı", got);
        Assert.True(_live.Playing);
        (_live.RecordMode, _live.Playing) = (false, false);
        _live.Tracks[2].Arm = true;
        _vm.Tracks[2].IsLocked = true;
        await Send("dinle");
        Assert.Contains("Kayıt alınamadı", got);
        Assert.True(_live.Tracks[2].Arm);
        Assert.Empty(_live.Writes);
        Assert.Empty(_ears.Heard);
    });

    [Fact]
    public Task Once_ve_sonra_esit_yukseklikte_birlikte_dinletilir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _ears.HasKey = true;
        await _c.RefreshAsync(default);
        FakeRecorder([]);
        var got = "";
        _model.Answer = async (_, tools) =>
        {
            if (_model.Sent.Count == 2) got = await tools.ListenAsync(new(["A", "B"], null, null, "Açıldı mı?"), default);
            return FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks });
        };
        await Send("miksi dengele");
        await Last<ProposalItem>().MeasureCommand.ExecuteAsync(null);
        await Last<RecordItem>().AllowCommand.ExecuteAsync(null);
        Assert.Contains("fark: İkincisi daha açık.", got);
        Assert.Equal(2, _ears.Heard.Single().Clips.Count);
        Assert.Contains("equal loudness", _ears.Heard[0].Context);
    });

    [Fact]
    public Task Gemini_anahtari_yoksa_dinleme_kapali_gider_dugme_anahtar_ister() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        await _vm.DropAudioAsync(Tone());
        _model.Answer = (_, _) => Task.FromResult(new ModelReply("Tamam.", "", [], null, [], null));
        await Send("merhaba");
        Assert.StartsWith("kapalı", _model.Sent[0].Parts.Single(p => p.Tag == "dinleme").Text);
        await _vm.LetListenCommand.ExecuteAsync(null);
        Assert.Single(Last<ChoiceItem>().Choices);
        _dialogs.OnSettings = () => _ears.HasKey = true;
        await Last<ChoiceItem>().PickCommand.ExecuteAsync(Last<ChoiceItem>().Choices[0]);
        Assert.Single(_ears.Heard);
    });

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25); Assert.True(done()); }

    [Fact]
    public Task Tek_kanal_geri_alinir_digerleri_kalir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var (pan, volume, bassPan) = (_live.Tracks[0].Pan, _live.Tracks[1].Volume, _live.Tracks[1].Pan);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks }));
        await Send("miksi dengele");
        var card = Last<ProposalItem>();
        Assert.DoesNotContain(card.Actions, a => a.CanUndo);
        await card.ApplyCommand.ExecuteAsync(null);
        Assert.Equal([true, true, false], card.Actions.Select(a => a.CanUndo));
        await card.Actions[1].UndoCommand.ExecuteAsync(null);
        Assert.Equal((volume, bassPan), (_live.Tracks[1].Volume, _live.Tracks[1].Pan));
        Assert.Equal(0.25, _live.Tracks[0].Pan, 6);
        Assert.Equal(["✓", "↩", "↩"], card.Actions.Select(a => a.Mark));
        Assert.Equal(ProposalState.Applied, card.State);
        await card.Actions[0].UndoCommand.ExecuteAsync(null);
        Assert.Equal(pan, _live.Tracks[0].Pan);
        Assert.Equal(ProposalState.Undone, card.State);
    });

    [Fact]
    public Task Kisitlar_birikmez_yenilenir_bos_liste_silmez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        void Says(params string[] limits) => _model.Answer = (_, _) => Task.FromResult(new ModelReply("Tamam.", "", limits, null, [], null));
        Says("Yeni kanal yok", "Fader dengesi korunur");
        await Send("miksi toparla");
        Says("Yeni kanal yok", "Bas sabit kalır");
        await Send("bası toparla");
        Assert.Equal(["Yeni kanal yok", "Bas sabit kalır"], _vm.Constraints);
        Says();
        await Send("teşekkürler");
        Assert.Equal(2, _vm.Constraints.Count);
    });

    [Fact]
    public Task Muzik_calarken_bolum_isareti_plani_yarida_kalmaz_bastan_soylenir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("İşaretler") with { Actions = [new("create_locator", new JsonObject { ["time"] = 16, ["name"] = "Verse" }, "Yerini belli eder")] }));
        await Send("bölümleri işaretle");
        var card = Last<ProposalItem>();
        _live.Playing = true;
        await card.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ProposalState.Open, card.State);
        Assert.Contains("Müzik çalıyor", card.Message);
        Assert.Empty(_live.Writes);
        _live.Playing = false;
        await card.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ProposalState.Applied, card.State);
    });

    [Fact]
    public Task Pilot_ne_yaptigini_nedenini_ve_sonucunu_bilir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        string Part(string tag) => _model.Sent[^1].Parts.SingleOrDefault(p => p.Tag == tag)?.Text ?? "";
        var plan = FakeModel.Option("Bası yana al", new DraftStep("track_pan", "t2", 0.05, null));
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(plan));
        await Send("bası biraz yana al");
        Assert.Equal("Bu sette henüz hiçbir şey değiştirmedin.", Part("yaptiklarin"));
        Assert.Contains("Overtone Pilot ", Part("sen"));
        Assert.Contains("Kitaplığın boş", Part("sen"));

        // Yalnız ayar değiştiren planın sonucu, eski ve yeni değeri ve dayanağı da gider.
        await Last<ProposalItem>().ApplyCommand.ExecuteAsync(null);
        _model.Answer = (_, _) => Task.FromResult(new ModelReply("Bası yana aldım.", "", [], null, [], null));
        await Send("ne yaptın?");
        Assert.Contains("Bası yana al", Part("son_islem"));
        Assert.Contains("0 → 0.05 | uygulandı, Live'dan doğrulandı", Part("yaptiklarin"));
        Assert.Contains("kullanıcının duyduğu. Kick ve bas üst üste biniyor Kitap kullanılmadı.", Part("yaptiklarin"));

        // Değişmeyen kayıt yinelenmez; geri alınca yeni hâli gider.
        await Send("neden?");
        Assert.Equal(("", "", ""), (Part("yaptiklarin"), Part("sen"), Part("son_islem")));
        await Send("geri al");
        await Send("şimdi durum ne?");
        Assert.Contains("0 → 0.05 | geri alındı", Part("yaptiklarin"));

        // Yeni sohbette de kayıttan bilir.
        _vm.NewChatCommand.Execute(null);
        await Send("bu projede daha önce ne yaptın?");
        Assert.Contains("geri alındı", Part("yaptiklarin"));
        Assert.Contains("Overtone Pilot ", Part("sen"));
    });

    [Fact]
    public Task Mastering_istegi_dosya_yoksa_bounce_ister_varsa_yalniz_onu_olcer() => Sta.RunAsync(async () =>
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
    });

    private static readonly DraftAction[] Chain =
    [
        new("load_browser_item", (JsonObject)JsonNode.Parse("""{"uri":"device:Glue Compressor","track_type":"master"}""")!, "Miksi hafifçe toplar"),
        new("load_browser_item", (JsonObject)JsonNode.Parse("""{"uri":"device:Limiter","track_type":"master"}""")!, "Tepeleri tutar"),
        new("set_device_parameter", (JsonObject)JsonNode.Parse("""{"track_index":0,"track_type":"master","device_index":1,"values":{"Ceiling":"-1.00 dB"}}""")!, "Tavanı güvenli yere alır"),
    ];

    [Fact]
    public Task Hazir_mesajlar_tek_dokunusla_gider_ve_soru_sormadan_modele_ulasir() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        foreach (var text in _vm.Prompts)
        {
            await _vm.TryCommand.ExecuteAsync(text);
            await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
            Assert.Contains(text, _model.Sent[^1].Preview);
        }
        Assert.Equal(["Projeyi aranje et", "Mix'i incele", "Mastering chain kur"], _vm.Prompts);
        Assert.Equal(3, _model.Sent.Count);
        Assert.Empty(_vm.Chat.OfType<ChoiceItem>());
        Assert.Contains("yazma: öneri hazırlanabilir", _model.Sent[0].Preview);
    });

    [Fact]
    public Task Anahtar_yoksa_ayarlar_acilir_eklenince_istek_surer() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        _model.HasKey = false;
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        await _vm.TryCommand.ExecuteAsync(_vm.Prompts[0]);
        Assert.Empty(_vm.Chat.OfType<PayloadItem>());
        _dialogs.OnSettings = () => _model.HasKey = true;
        var ask = Last<ChoiceItem>();
        await ask.PickCommand.ExecuteAsync(ask.Choices.Single());
        Assert.Contains(_vm.Prompts[0], Last<PayloadItem>().Preview);
    });

    [Fact]
    public Task Mastering_chain_once_gosterilir_onayla_kurulur_geri_al_kaldirir() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Nötr zincir") with { Actions = Chain }));
        await _vm.TryCommand.ExecuteAsync("Mastering chain kur");
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        var card = Last<ProposalItem>();
        Assert.Equal(3, card.Actions.Count);
        Assert.Contains("Glue Compressor", card.Actions[0].Step.Detail);
        Assert.False(card.NeedsAck);
        Assert.Empty(_live.Writes);

        await card.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ProposalState.Applied, card.State);
        Assert.Equal(["Glue Compressor", "Limiter"], _live.Master.Devices.Select(x => x.Name));
        Assert.Equal(3, _vm.History.Count);
        Assert.True(card.CanDecide);
        await Send("geri al");
        Assert.Empty(_live.Master.Devices);
        Assert.Equal(ProposalState.Undone, card.State);
    });

    [Fact]
    public Task Yarim_kalan_plan_soylenir_kalani_devam_yazdirmadan_planlanir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Zincir") with { Actions = Chain }));
        await Send("Mastering chain kur");
        var card = Last<ProposalItem>();
        _live.OnWrite = (tool, a) => tool == "load_browser_item" && ((string)a["uri"]!).Contains("Limiter") ? new(false, () => new Core.Mcp.McpTimeoutException("süre doldu")) : null;
        _vm.Frame = new AttachedFrame(new CapturedWindow(new(7, "Eklenti", 1), new(0, 0, 10, 10), new byte[400]), new ScreenFrame("Eklenti", [1], 10, 10), (_, _) => []);
        await card.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ProposalState.Partial, card.State);
        Assert.Equal(["✓", "!", "–"], card.Actions.Select(a => a.Mark));
        Assert.True(card.CanDecide);
        // İkinci plan hazırdır ama onaysız uygulanmaz; eklenmiş ekran karesi bu tura karışmaz.
        Assert.Equal(2, _model.Sent.Count);
        Assert.Contains("süre doldu", _model.Sent[1].Preview);
        // Uygulamanın kendi notu kullanıcının sözü sayılmaz, kitaplıkta aranmaz; eklenebilen cihazın ayarları kendiliğinden gider.
        Assert.Contains(_model.Sent[1].Parts, p => p.Tag == "uygulama_notu");
        Assert.DoesNotContain(_model.Sent[1].Parts, p => p.Tag is "kullanici_mesaji" or "kaynak_alintilari");
        Assert.Contains("Glue Compressor: Device On: 1.00, Ceiling: 0.00 dB", _model.Sent[1].Parts.Single(p => p.Tag == "son_islem").Text);
        Assert.Null(_model.Sent[1].Screen);
        Assert.NotNull(_vm.Frame);
        Assert.NotSame(card, Last<ProposalItem>());
        Assert.Equal(ProposalState.Open, Last<ProposalItem>().State);
        Assert.Equal(2, _live.Writes.Count());
    });

    [Fact]
    public Task Asamali_iste_siradaki_plan_kendiliginden_gelir_durdurulunca_gelmez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var next = new Queue<string?>(["Reverb'leri kur", null]);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Zincir") with { Actions = [Chain[0]], Next = next.TryDequeue(out var x) ? x : "Bitmeyen iş" }));
        await Send("Mastering chain kur");
        await Last<ProposalItem>().ApplyCommand.ExecuteAsync(null);
        Assert.Equal(2, _model.Sent.Count);
        Assert.Contains("Reverb'leri kur", _model.Sent[1].Preview);
        await Last<ProposalItem>().ApplyCommand.ExecuteAsync(null);
        Assert.Equal(2, _model.Sent.Count);

        await Send("Bir daha");
        _live.OnWrite = (_, _) => { _vm.StopCommand.Execute(null); return null; };
        await Last<ProposalItem>().ApplyCommand.ExecuteAsync(null);
        Assert.Equal(3, _model.Sent.Count);
    });

    [Fact]
    public Task Ileti_ayrica_onay_istemeden_gider_giden_ozet_sohbette_gorulur() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = new PilotSettings().AskBeforeSending;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        await Send("Projeyi aranje et");
        await Send("Şarkıyı uzat");
        Assert.Equal(2, _model.Sent.Count);
        Assert.Empty(_vm.Chat.OfType<PayloadItem>());
        Assert.Empty(_vm.Chat.OfType<ChoiceItem>());
        Assert.Equal(_model.Sent.Select(p => p.Preview), _vm.Chat.OfType<ReadItem>().Select(r => r.Detail));
        Assert.Contains("[0] ölçü 1–8 ses Bass A", _model.Sent[0].Preview);
        Assert.Contains("<araclar>", _model.Sent[0].Preview);
        Assert.DoesNotContain("<araclar>", _model.Sent[1].Preview);
        Assert.Equal(2, _vm.Chat.OfType<TextItem>().Count(t => t.Kind == TextKind.Pilot));
    });

    /// <summary>Yazarken okunan klipler gönderince yeniden okunmaz; set bu arada değiştiyse veya okuma eskidiyse baştan okunur.</summary>
    [Fact]
    public Task Yazarken_okunan_proje_gonderince_hazirdir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        int Reads() => _live.Calls.Count(c => c.Tool == "get_arrangement_clips");

        _vm.Draft = "Ş";
        var read = Reads();
        Assert.Equal(_live.Tracks.Count, read);
        _vm.Draft = "Şarkıyı uzat";
        await _vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(read, Reads());
        Assert.Contains("[0] ölçü 1–8 ses Bass A", _model.Sent[0].Preview);

        // Kullanıcı yazdıktan sonra kanal ekledi: önceki okuma kullanılmaz.
        _vm.Draft = "Bir daha";
        _live.Tracks.Add(new(9, "Yeni") { Clips = [("Yeni klip", 0, 16)] });
        await _vm.SendCommand.ExecuteAsync(null);
        Assert.Contains("Yeni klip", _model.Sent[1].Preview);

        // Her gönderimden sonra okuma bırakılır; arada Live'da yapılan değişiklik görünür.
        _live.Tracks[1].Clips[0] = ("Değişti", 0, 32);
        await Send("Son bir kez");
        Assert.Contains("Değişti", _model.Sent[2].Preview);
        Assert.Empty(_live.Writes);
    });

    /// <summary>Uygulama yeni açıldı, sunucu hâlâ başlıyor: ileti projesiz yanıtlanmaz, bağlantıyı bekler.</summary>
    [Fact]
    public Task Baglanti_kurulurken_yazilan_ileti_projeyi_bekler() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        var starts = new TaskCompletionSource();
        _serverStarts = starts.Task;
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        _ = _vm.PollAsync();
        var turn = Send("Şarkıyı uzat");
        Assert.IsType<ThinkingItem>(_vm.Chat[^1]);
        Assert.Empty(_model.Sent);
        starts.SetResult();
        await turn;
        Assert.Contains("Bass A", Assert.Single(_model.Sent).Preview);
    });

    [Fact]
    public Task Beklenmedik_hata_yoklamayi_bitirmez_ve_ilk_ileti_gider() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        var broken = true;
        _live.Before = (_, _) => { if (broken) throw new NotSupportedException("beklenmedik"); };
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        _ = _vm.PollAsync();
        var turn = Send("Merhaba");
        broken = false;
        await turn.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Single(_model.Sent);
        for (var i = 0; i < 100 && _c.Session is null; i++) await Task.Delay(100);
        Assert.NotNull(_c.Session);
    });

    [Fact]
    public Task Live_yeni_acildiysa_ileti_projeyle_gider() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        _live.Reachable = false;
        await _c.RefreshAsync(default);
        _live.Reachable = true;
        await Send("Şarkıyı uzat");
        Assert.Contains("Bass A", Assert.Single(_model.Sent).Preview);
    });

    /// <summary>Aceleci bir kullanıcı: yazar, gönderir, durdurur, yeni sohbet açar; bu sırada Live kopar, geri gelir ve set değişir.</summary>
    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6), InlineData(7), InlineData(8)]
    public Task Aceleci_kullanimda_takilmaz_ve_eski_veri_gitmez(int seed) => Sta.RunAsync(async () =>
    {
        var dice = new Random(seed);
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _model.Answer = async (_, _) => { await Task.Delay(dice.Next(0, 12)); return FakeModel.Reply(); };
        var open = new List<Task>();
        for (var i = 0; i < 150; i++)
        {
            switch (dice.Next(8))
            {
                case 0: _vm.Draft = "Şark"; break;
                case 1: case 2: open.Add(Send("Şarkıyı uzat")); break;
                case 3: open.Add(Send("dur")); break;
                case 4: if (_vm.NewChatCommand.CanExecute(null)) _vm.NewChatCommand.Execute(null); break;
                case 5: _vm.Prepare(); break;
                case 6: _live.Reachable = !_live.Reachable; open.Add(_c.RefreshAsync(default)); break;
                default: _live.Tracks[2].Name = "Kanal " + i; break;
            }
            if (dice.Next(3) == 0) await Task.Delay(dice.Next(0, 6));
        }
        _live.Reachable = true;
        foreach (var t in open) try { await t.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }
        Assert.False(_vm.IsBusy);
        Assert.Empty(_live.Writes);

        _vm.NewChatCommand.Execute(null);
        _vm.Draft = "S";
        _live.Tracks[2].Name = "Son hali";
        _live.Tracks[1].Clips = [("Yeni klip", 0, 32), ("Bass B", 64, 128)];
        _live.Tracks[1].Slots[0] = new("Yuva", 4);
        var before = _model.Sent.Count;
        await Send("Şarkıyı uzat");
        Assert.Equal(before + 1, _model.Sent.Count);
        Assert.Contains("Son hali", _model.Sent[^1].Preview);
        Assert.Contains("Yeni klip", _model.Sent[^1].Preview);
    });

    [Fact]
    public Task Baglanti_beklenirken_durdur_iletiyi_gondermez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _serverStarts = new TaskCompletionSource().Task.WaitAsync(TimeSpan.FromSeconds(4));
        _ = _vm.PollAsync();
        var turn = Send("Şarkıyı uzat");
        await Send("dur");
        await turn;
        Assert.Empty(_model.Sent);
        Assert.Empty(_vm.Chat.OfType<ThinkingItem>());
    });

    /// <summary>Kullanıcı boş ekrana bakmaz: Pilot sözlerini çalışırken söyler, ne yaptığı sohbette durur, bitince kalkar.</summary>
    [Fact]
    public Task Pilot_calisirken_konusur() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        _live.Tracks[1].Slots[0] = new("Bas", 8);
        var gate = new TaskCompletionSource<ModelReply>();
        _model.Says = [new(SpeechKind.Note, "Önce basa bakıyorum.")];
        // Model ara sözünü söyledikten sonra yanıtlar; ara söz sohbete, uygulamadaki gibi, arayüz sırasından düşer.
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _model.Answer = (_, _) => { asked.TrySetResult(); return gate.Task; };
        var turn = Send("Projeyi aranje et");
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Until(() => _vm.Chat.OfType<TextItem>().Count() == 2);
        Assert.IsType<ThinkingItem>(_vm.Chat[^1]);
        Assert.Equal(["Projeyi aranje et", "Önce basa bakıyorum."], _vm.Chat.OfType<TextItem>().Select(t => t.Text));
        Assert.Equal("", _vm.BusyText);
        gate.SetResult(FakeModel.Reply(FakeModel.Option("Zincir")));
        await turn;
        Assert.Empty(_vm.Chat.OfType<ThinkingItem>());
        Assert.Equal([typeof(TextItem), typeof(TextItem), typeof(TextItem), typeof(ReadItem), typeof(ProposalItem)], _vm.Chat.Select(x => x.GetType()));
    });

    /// <summary>"Projeyi incele" bilgi dökümü değil sohbettir: önce selam, sonra modelin yorumu, plan kartı yok.</summary>
    [Fact]
    public Task Projeyi_incele_selam_verir_ve_yorum_yapar() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var gate = new TaskCompletionSource<ModelReply>();
        _model.Answer = (_, _) => gate.Task;
        var turn = _vm.StartCommand.ExecuteAsync(null);
        Assert.Equal("Projeyi incele", ((TextItem)_vm.Chat[0]).Text);
        Assert.StartsWith("Merhaba! deneme projene bakıyorum.", ((TextItem)_vm.Chat[1]).Text);
        gate.SetResult(FakeModel.Reply(FakeModel.Option("x", new DraftStep("track_pan", "t2", 0.1, null))) with { Reply = "Bas güzel oturmuş." });
        await turn;
        Assert.Equal("Bas güzel oturmuş.", Last<TextItem>().Text);
        Assert.False(_vm.HasContext);
        Assert.Empty(_vm.Chat.OfType<ProposalItem>());
        Assert.Contains("yazma: kapalı", _model.Sent[0].Preview);
        Assert.Contains("Merhaba! deneme", _model.Sent[0].Parts.Single(p => p.Tag == "inceleme").Text);
        Assert.Empty(_live.Writes);

        await Send("Bası biraz sola al");
        Assert.DoesNotContain(_model.Sent[^1].Parts, p => p.Tag == "inceleme");
    });

    [Fact]
    public Task Anahtarsiz_inceleme_konusur_gibi_anlatir_ve_anahtari_onerir() => Sta.RunAsync(async () =>
    {
        _model.HasKey = false;
        await _c.RefreshAsync(default);
        await Send("Projeyi incele");
        Assert.Empty(_model.Sent);
        Assert.StartsWith("Baktım.", Last<TextItem>().Text);
        Assert.Contains("anahtarını", Last<ChoiceItem>().Question);
    });

    /// <summary>Sınır konuşma boyunca sürer: Pilot'un kendi başlattığı aşama onu kaldıramaz, yalnız kullanıcı kaldırır.</summary>
    [Fact]
    public Task Yeni_parca_sinirini_yalniz_kullanici_kaldirir() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        DraftAction drums = new("create_track", (JsonObject)JsonNode.Parse("""{"kind":"midi","name":"Davul MIDI"}""")!, "");
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("x") with { Actions = [new("delete_arrangement_clip", (JsonObject)JsonNode.Parse("""{"track_index":1,"arrangement_clip_index":0}""")!, "")], Next = "Davul ekle" }));
        await Send("Projeyi aranje et");
        var first = Last<ProposalItem>();
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("x") with { Actions = [drums] }));
        await first.ApplyCommand.ExecuteAsync(null);
        Assert.NotSame(first, Last<ProposalItem>());
        Assert.False(Last<ProposalItem>().ApplyCommand.CanExecute(null));

        await Send("Tamam, bir davul ekle");
        Assert.True(Last<ProposalItem>().ApplyCommand.CanExecute(null));
        Assert.Contains("Davul MIDI", Last<ProposalItem>().AddsText);
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "create_track");
    });

    [Fact]
    public Task Pilot_dusunurken_geri_al_beklemez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        await _c.RefreshAsync(default);
        var never = new TaskCompletionSource<ModelReply>();
        var first = true;
        _model.Answer = (_, _) => { if (!first) return never.Task; first = false; return Task.FromResult(FakeModel.Reply(FakeModel.Option("Zincir") with { Actions = [Chain[0]], Next = "Sonraki" })); };
        _model.Cancel = never;
        await Send("Mastering chain kur");
        var card = Last<ProposalItem>();
        var apply = card.ApplyCommand.ExecuteAsync(null);
        for (var i = 0; _model.Sent.Count < 2 && i < 100; i++) await Task.Delay(20);
        Assert.True(_vm.IsBusy);
        await Send("geri al");
        await apply;
        Assert.Empty(_live.Master.Devices);
        Assert.Equal(ProposalState.Undone, card.State);
    });

    [Fact]
    public Task Silen_adim_kartta_yazar_tek_onayla_uygulanir_salt_okunur_istekte_uygulanmaz() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Sil") with { Actions = [new("delete_track", (JsonObject)JsonNode.Parse("""{"track_index":4}""")!, "")] }));
        await Send("Boş kanalı sil");
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        var card = Last<ProposalItem>();
        Assert.Contains("Kanalı sil", card.PermanentText);
        Assert.False(card.NeedsAck);
        Assert.True(card.ApplyCommand.CanExecute(null));

        await Send("Projeye dokunma, sadece bak");
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.False(Last<ProposalItem>().ApplyCommand.CanExecute(null));
        Assert.Empty(_live.Writes);
    });

    /// <summary>Pencere açmadan görünümü resme çizer. OVERTONE_SHOTS bir klasör gösteriyorsa çalışır.</summary>
    [Fact]
    public Task Gorunum_bellekte_cizilir() => Sta.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("OVERTONE_SHOTS");
        await _c.RefreshAsync(default);
        async Task Shot(string name, double width, bool end = false, Func<Window>? open = null)
        {
                Sta.UseAppResources();
                var root = (FrameworkElement)(open?.Invoke() ?? new MainWindow(_vm, _settings)).Content;
                root.Measure(new Size(width, 820));
                root.Arrange(new Rect(0, 0, width, 820));
                root.UpdateLayout();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await Task.Delay(700);
                if (end) { Scroller(root)?.ScrollToEnd(); root.UpdateLayout(); }
                root.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)width, 820, 96, 96, PixelFormats.Pbgra32);
                var back = new DrawingVisual();
                using (var g = back.RenderOpen()) g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x19)), null, new Rect(0, 0, width, 820));
                bmp.Render(back);
                bmp.Render(root);
                if (string.IsNullOrEmpty(dir)) return;
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var f = File.Create(Path.Combine(dir, name + ".png"));
                png.Save(f);
        }
        // İleti kutusunun altındaki yazılar aynı çizgide durur.
        {
            Sta.UseAppResources();
            var w = new MainWindow(_vm, _settings);
            var root = (FrameworkElement)w.Content;
            root.Measure(new Size(520, 820));
            root.Arrange(new Rect(0, 0, 520, 820));
            root.UpdateLayout();
            Point At(FrameworkElement e) => e.TransformToAncestor(root).Transform(new Point());
            var (speed, section) = ((Button)w.FindName("SpeedBtn"), (FrameworkElement)((ContentControl)w.FindName("SectionBtn")).Content);
            Assert.Equal(At(section).Y, At((FrameworkElement)w.FindName("SpeedLabel")).Y, 2);
            // Hız solda, artının hemen yanında durur; basıldıkça genişliği değişmez.
            Assert.InRange(At(speed).X, At((FrameworkElement)w.FindName("AddBtn")).X + 36, At(section).X);
            var wide = speed.ActualWidth;
            for (var k = 0; k < 3; k++) { speed.Command.Execute(null); root.UpdateLayout(); Assert.Equal(wide, speed.ActualWidth, 2); }
            // Basılan düğme kaybolunca odak listeye geçip bütün sohbeti çerçevelemesin.
            var lists = Everything(root).OfType<ItemsControl>().Where(x => x.GetType() == typeof(ItemsControl)).ToList();
            Assert.Contains(lists, x => x.Name == "ChatItems");
            Assert.All(lists, x => Assert.False(x.Focusable, x.Name));
            static IEnumerable<DependencyObject> Everything(DependencyObject o) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).SelectMany(i => Everything(VisualTreeHelper.GetChild(o, i))).Prepend(o);
        }
        await Shot("bellek-acilis", 1100);
        if (!string.IsNullOrEmpty(dir))
        {
            // Live bağlı değilken sıradaki adım iki yerde de sığmalı.
            var off = new MainViewModel(_vm.Services with { Connection = new LiveConnection((_, _) => throw new IOException(), () => null, new PilotLog(null)) });
            await off.LookForLiveAsync();
            await Shot("bag-kapali", 600, open: () => new ConnectionsWindow(new ConnectionsViewModel(off)));
        }
        await Shot("bellek-acilis-dar", 520);
        // Uzun ve boşluksuz yazan diller dar pencerede denetlenir. Dil süreç genelinde olduğu için yalnız çekim alınırken değişir.
        if (!string.IsNullOrEmpty(dir)) try
        {
            foreach (var code in new[] { "en", "de", "ru", "ja", "zh-CN" })
            {
                Core.Localization.L.Use(code);
                await Shot("dil-" + code, 520);
                await Shot("dil-bag-" + code, 600, open: () => new ConnectionsWindow(new ConnectionsViewModel(_vm)));
                await Shot("dil-ayar-" + code, 600, open: () => new SettingsWindow(new SettingsViewModel(_vm.Services)));
            }
        }
        finally { Core.Localization.L.Use("tr"); }
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Nötr zincir") with { Actions = [.. Chain, new("delete_track", (JsonObject)JsonNode.Parse("""{"track_index":4}""")!, "")] }));
        await _vm.TryCommand.ExecuteAsync(_vm.Prompts[2]);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Equal(4, Last<ProposalItem>().Actions.Count);
        await Shot("bellek-plan", 1100, true);
        await Shot("bellek-plan-dar", 520, true);
        await Shot("bellek-plan-orta", 860, true);
        _settings.AskBeforeSending = false;
        _vm.NewChatCommand.Execute(null);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Denge") with { Actions = TwoTracks }));
        await Send("miksi dengele");
        var measured = Last<ProposalItem>();
        await measured.MeasureCommand.ExecuteAsync(null);
        await Shot("bellek-olcum-izni", 860, true);
        Last<RecordItem>().DeclineCommand.Execute(null);
        _vm.NewChatCommand.Execute(null);
        await Send("miksi dengele");
        measured = Last<ProposalItem>();
        await measured.ApplyCommand.ExecuteAsync(null);
        await Shot("bellek-kanal", 520, true);
        await measured.Actions[1].UndoCommand.ExecuteAsync(null);
        await Shot("bellek-kanal-geri", 520, true);
        _vm.NewChatCommand.Execute(null);
        (_ears.HasKey, _settings.AskBeforeListening) = (true, true);
        _live.Audio = (_, _) => (JsonObject)JsonNode.Parse("""{"start_seconds":0,"analyzed_seconds":4,"duration_seconds":4,"partial":false,"channels":[{"rms_dbfs":-14}],"loudness":{"integrated_lufs":-13.2}}""")!;
        await _vm.DropAudioAsync(Tone());
        _model.Answer = async (_, tools) => { await tools.ListenAsync(new(["S1"], null, null, "Alttaki bas davulun vuruşunu örtüyor mu?"), default); return new ModelReply("Dinledim. Bas, vuruşun hemen arkasında uzuyor ve kick'in gövdesini kapatıyor.", "", [], null, [], null); };
        var asked = Send("miks nasıl duyuluyor");
        await Until(() => _vm.Chat.OfType<ListenItem>().Any());
        await Shot("bellek-dinle", 1100, true);
        _vm.PickSectionCommand.Execute(Core.Live.BarMath.FromBars(81, 88, 4));
        _vm.ClosePaneCommand.Execute(null);
        await Shot("bellek-dinle-dar", 520, true);
        Last<ListenItem>().OnceCommand.Execute(null);
        await asked;
        await Shot("bellek-dinledi", 860, true);
        (_vm.Voice, _vm.VoiceRing) = (VoiceState.Listening, 1.3);
        await Shot("bellek-sesle", 860, true);
        await Shot("bellek-sesle-dar", 520, true);
        (_vm.Voice, _vm.VoiceRing) = (VoiceState.Off, 1);
        Assert.Equal(["✓", "↩", "↩"], measured.Actions.Select(a => a.Mark));
        _vm.NewChatCommand.Execute(null);
        var sound = new SoundItem(_vm, new("dark airy noise riser, slow build, filtered, ends abruptly, no drums, no melody", "Karanlık riser", false, "Am", true, 32, true, null), _c.Session) { Price = "10 Suno kredisi harcar" };
        _vm.IsEmpty = false;
        _vm.Chat.Add(sound);
        await Shot("bellek-suno", 860);
        sound.IsOpen = false;
        sound.Takes.Add(new(sound, 1, "a", null) { File = new("x.wav", 7.4, false) });
        sound.Takes.Add(new(sound, 2, "b", new("https://suno.com/song/b")) { File = new(null, 0, true) });
        sound.Message = "Dinle, beğendiğini projeye koy.";
        await Shot("bellek-suno-hazir", 860);
        await Shot("bellek-suno-dar", 520);
        _vm.NewChatCommand.Execute(null);
        var gate = new TaskCompletionSource<ModelReply>();
        _model.Says = [new(SpeechKind.Note, "Bakayım. Önce hangi bölümde ne çaldığına, sonra basın ne yaptığına bakıyorum."), new(SpeechKind.Note, "Piyano ilk ölçüden sona kadar hiç susmuyor, nakarat bu yüzden açılmıyor. Oradan başlayacağım.")];
        _model.Answer = (_, _) => gate.Task;
        var talking = _vm.TryCommand.ExecuteAsync(_vm.Prompts[0]);
        for (var i = 0; _vm.Chat.OfType<TextItem>().Count() < 3 && i < 100; i++) await Task.Delay(20);
        await Shot("bellek-konusma", 860);
        gate.SetResult(FakeModel.Reply());
        await talking;
        _vm.NewChatCommand.Execute(null);
        _model.Says = [];
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply() with { Reply = "Hüzünlü ama yerinde durmayan bir şey bu. Elektrik piyano melankoliyi kuruyor, davul da onu ileri itiyor. En sevdiğim yer bas: ilk vuruşu boş bırakıp ikinciden girmesi davula yer açıyor.\n\nBeni düşündüren yer ikinci düşüş. İlkini bir riser hazırlıyor, ikincisinin önünde hiçbir şey yok. Piyano da baştan sona susmadığı için dinleyen orada bir varış değil, tekrar hissediyor.\n\nBen olsam önce oraya el atardım: son ölçüde piyanoyu sustururdum. Henüz dinlemedim; bir bounce bırakırsan dengeyi de konuşuruz." });
        await _vm.StartCommand.ExecuteAsync(null);
        await Shot("bellek-inceleme", 860);
        await Shot("bellek-inceleme-dar", 420);
        await Shot("bellek-ayarlar", 600, open: () => new SettingsWindow(new SettingsViewModel(_vm.Services)));
        static ScrollViewer? Scroller(DependencyObject o) => o is ScrollViewer { ScrollableHeight: > 0 } s ? s : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => Scroller(VisualTreeHelper.GetChild(o, i))).FirstOrDefault(x => x is not null);
    });

    /// <summary>Karşılama gerçek pencerede oynar: selam görünür, tuş hemen geçirir, sonunda ekran tamamen açıktır. Pencere ekranın dışında durur.</summary>
    [Fact]
    public Task Karsilama_oynar_gecilir_ve_kalkar() => Sta.RunAsync(async () =>
    {
        Sta.UseAppResources();
        if (!Motion.Enabled) return;
        var dir = Environment.GetEnvironmentVariable("OVERTONE_SHOTS");
        int White(FrameworkElement e, string? name)
        {
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(e);
            if (dir is { Length: > 0 } && name is not null)
            {
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var f = File.Create(Path.Combine(dir, name + ".png"));
                png.Save(f);
            }
            var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
            bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);
            return Enumerable.Range(0, px.Length / 4).Count(i => px[i * 4] > 200 && px[i * 4 + 1] > 200 && px[i * 4 + 2] > 200);
        }
        static Window Off(UIElement x, double w) => new() { Content = x, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Width = w, Height = 620, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };

        // Her selam kendi yazı tipiyle dar ve geniş pencerede sığar.
        var all = new[] { 420.0, 860.0 }.SelectMany(width => Greeting.Words.Select(word =>
        {
            var g = new Greeting();
            var w = Off(g, width);
            w.Show();
            g.Write(word);
            return (Name: $"selam-{word.Code}-{width}", g, w);
        })).ToList();
        await Task.Delay(1500);
        foreach (var x in all)
        {
            for (var i = 0; White(x.g, null) < 300 && i < 40; i++) await Task.Delay(50);
            Assert.True(White(x.g, x.Name) > 300, x.Name);
            x.w.Close();
        }

        var opened = 0;
        var play = new Greeting();
        var win = Off(play, 860);
        win.Show();
        var run = play.PlayAsync("en", () => opened++);
        Assert.True(play.IsRunning);
        await Task.Delay(700);
        play.Skip();
        play.Skip();
        await Task.Delay(300);
        White(play, "selam-gecis");
        for (var i = 0; opened == 0 && i < 60; i++) await Task.Delay(50);
        await run;
        Assert.Equal((1, Visibility.Collapsed, false), (opened, play.Visibility, play.IsRunning));
        win.Close();
    });

    /// <summary>Küçült, kediye tıkla, mini sohbetten yaz, yanıtı al, büyüt: hepsi aynı oturum ve aynı taslak. Pencereler ekranın dışında, odağı almadan açılır.</summary>
    /// <summary>Basılı tutup çekmek kediyi taşır, bıraktığı yer hemen dosyaya yazılır; fareyi başkası alırsa takılı kalmaz. İmleç sahtedir, kullanıcının faresi oynamaz.</summary>
    [Fact]
    public Task Mono_elle_suruklenir() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        Sta.UseAppResources();
        var (cursor, restored) = ((X: 0, Y: 0), 0);
        var m = new MonoWindow(_vm, _settings, () => restored++) { Area = new(-9000, -9000, -7000, -7900), CursorAt = () => cursor };
        void Raise(RoutedEvent what) => m.RaiseEvent(what == Mouse.MouseMoveEvent ? new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = what } : new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
        void Move(int x, int y) { cursor = (cursor.X + x, cursor.Y + y); Raise(Mouse.MouseMoveEvent); }
        try
        {
            m.Appear();
            var at = m.Bounds();
            cursor = (at.Left + 50, at.Top + 50);
            Raise(UIElement.MouseLeftButtonDownEvent);
            Assert.True(m.IsMouseCaptured);
            Move(-200, -150);
            Move(-400, -250);
            Assert.Equal((at.Left - 600, at.Top - 400), (m.Bounds().Left, m.Bounds().Top));
            Raise(UIElement.MouseLeftButtonUpEvent);
            Assert.False(m.IsMouseCaptured);
            var saved = PilotSettings.Load(_vm.Services.Paths.Settings);
            Assert.Equal((at.Left - 600, at.Top - 400), (saved.MonoX, saved.MonoY));
            Move(300, 300);
            Assert.Equal(at.Left - 600, m.Bounds().Left);

            // Fare ortada kaybedilirse taşıma biter ve kedi bir daha tutulabilir.
            Raise(UIElement.MouseLeftButtonDownEvent);
            Move(100, 0);
            m.ReleaseMouseCapture();
            Assert.Equal((at.Left - 500, at.Left - 500), (m.Bounds().Left, _settings.MonoX));
            Raise(UIElement.MouseLeftButtonDownEvent);
            Move(0, 60);
            Raise(UIElement.MouseLeftButtonUpEvent);
            Assert.Equal(at.Top - 340, m.Bounds().Top);
            // Sürüklemek balonu açmaz, Pilot'u da büyütmez.
            await Task.Delay(400);
            Assert.False(m.Bubble.IsVisible);
            Assert.Equal(0, restored);
        }
        finally { m.CloseForGood(); }
    });

    /// <summary>Fare üstüne gelince dans eder, imleç pencerenin alanından çıkınca oturur; düşünürken ve yazarken fare duruşu bozmaz.</summary>
    [Fact]
    public Task Mono_fare_ustundeyken_dans_eder() => Sta.RunAsync(async () =>
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        await _c.RefreshAsync(default);
        _settings.AskBeforeSending = false;
        Sta.UseAppResources();
        var cursor = (X: 0, Y: 0);
        var m = new MonoWindow(_vm, _settings, () => { }) { Area = new(-9000, -9000, -7000, -7900), CursorAt = () => cursor };
        void Enter() { var r = m.Bounds(); cursor = (r.Left + 56, r.Top + 60); m.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent }); }
        try
        {
            m.Appear();
            Assert.Equal(Mascot.MonoPose.Idle, m.Pose);
            Assert.False(m.Animating);
            if (Environment.GetEnvironmentVariable("OVERTONE_SHOTS") is { Length: > 0 } dir)
            {
                var me = System.Diagnostics.Process.GetCurrentProcess();
                async Task<double> Load(int ms) { me.Refresh(); var a = me.TotalProcessorTime; await Task.Delay(ms); me.Refresh(); return (me.TotalProcessorTime - a).TotalMilliseconds / ms * 100; }
                // İlk saniyelerde test sürecinin kendi açılışı ölçülür; oturma bu yüzden en sonda ölçülür.
                await Task.Delay(800);
                _vm.IsBusy = true;
                await Task.Delay(300);
                var think = await Load(3000);
                _vm.IsBusy = false;
                Enter();
                var dance = await Load(4000);
                m.Vanish();
                await Task.Delay(300);
                var hidden = await Load(2000);
                m.Appear();
                await Task.Delay(300);
                var again = await Load(4000);
                m.Vanish();
                File.WriteAllText(Path.Combine(dir, "mono-yuk.txt"), $"oturma {again:0.0}  düşünme {think:0.0}  dans {dance:0.0}  gizli {hidden:0.0}  (tek çekirdeğin yüzdesi)");
                m.Appear();
            }
            Enter();
            Assert.Equal(Mascot.MonoPose.Dance, m.Pose);
            await Task.Delay(1300);
            Assert.Equal((Mascot.MonoPose.Dance, true), (m.Pose, m.Animating));
            cursor = (cursor.X, cursor.Y - 200);
            await Task.Delay(250);
            Assert.Equal(Mascot.MonoPose.Idle, m.Pose);

            var gate = new TaskCompletionSource<ModelReply>();
            _model.Answer = (_, _) => gate.Task;
            _vm.Draft = "Bas biraz sola";
            var sending = _vm.SendCommand.ExecuteAsync(null);
            Enter();
            Assert.Equal(Mascot.MonoPose.Thinking, m.Pose);
            gate.SetResult(FakeModel.Reply());
            await sending;
            Assert.Equal(Mascot.MonoPose.Reply, m.Pose);
            m.Vanish();
            Assert.False(m.Animating);
        }
        finally { m.CloseForGood(); }
    });

    /// <summary>Kapatılınca kedi hiç oluşmaz, tercih saklanır; varsayılan açıktır.</summary>
    [Fact]
    public Task Mono_kapatilabilir() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        Sta.UseAppResources();
        Assert.True(_vm.IsMonoShown);
        _vm.IsMonoShown = false;
        Assert.False(PilotSettings.Load(_vm.Services.Paths.Settings).ShowMono);
        var w = new MainWindow(_vm, _settings) { Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
        w.Show();
        w.WindowState = WindowState.Minimized;
        await Task.Delay(200);
        Assert.Null(w.Mono);
        w.WindowState = WindowState.Normal;
        w.Close();
    });

    [System.Runtime.InteropServices.DllImport("user32")] private static extern int GetWindowLongW(nint h, int i);

    [Fact]
    public Task Mono_ayni_sohbeti_surdurur() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        _settings.AskBeforeSending = false;
        Sta.UseAppResources();
        var restored = 0;
        var m = new MonoWindow(_vm, _settings, () => restored++) { Area = new(-9000, -9000, -7000, -7900) };
        try
        {
            m.Appear();
            Assert.False(m.IsActive);
            Assert.False(m.ShowInTaskbar);
            Assert.True(m.Bounds() is { Left: > -9000 and < -7000 });
            Assert.Equal(Mascot.MonoPose.Idle, m.Pose);

            m.ToggleBubble(false);
            await Task.Delay(300);
            Assert.True(m.Bubble.IsVisible);
            // Kedi ve balon, ana pencerenin "Üstte tut" ayarı kapalıyken de öne sabittir (WS_EX_TOPMOST).
            Assert.False(_vm.IsTopmost);
            foreach (Window w in new Window[] { m, m.Bubble })
                Assert.NotEqual(0, GetWindowLongW(new System.Windows.Interop.WindowInteropHelper(w).Handle, -20) & 8);
            var gate = new TaskCompletionSource<ModelReply>();
            _model.Answer = (_, _) => gate.Task;
            _vm.Draft = "Bas biraz sola";
            Assert.Equal("Bas biraz sola", ((TextBox)m.Bubble.FindName("Input")).Text);
            var sending = _vm.SendCommand.ExecuteAsync(null);
            Assert.Equal(Mascot.MonoPose.Thinking, m.Pose);
            for (var i = 0; _model.Sent.Count == 0 && i < 200; i++) await Task.Delay(20);
            Assert.NotEqual("", _vm.Activity);
            gate.SetResult(FakeModel.Reply(FakeModel.Option("Bas sola", new DraftStep("track_pan", "t2", -0.1, null))));
            await sending;
            Assert.Equal(Mascot.MonoPose.Reply, m.Pose);
            Assert.Equal("Üç yol var.", _vm.LastReply);
            // Onay mini pencerede atlanmaz; kullanıcı ana pencereye çağrılır ve hiçbir şey yazılmamıştır.
            Assert.True(_vm.NeedsMain);
            Assert.DoesNotContain(_live.Calls, c => c.Tool == "set_track_settings");
            await Task.Delay(1200);
            Assert.Equal(Mascot.MonoPose.Idle, m.Pose);
            if (Environment.GetEnvironmentVariable("OVERTONE_SHOTS") is { Length: > 0 } dir)
            {
                var root = (FrameworkElement)m.Bubble.Content;
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth + 24, (int)root.ActualHeight + 24, 96, 96, PixelFormats.Pbgra32);
                var back = new DrawingVisual();
                using (var g = back.RenderOpen()) g.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)), null, new Rect(0, 0, 600, 600));
                bmp.Render(back);
                bmp.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var f = File.Create(Path.Combine(dir, "mono-balon.png"));
                png.Save(f);
            }

            // Live çalınca dans eder; durunca oturur ve dans kareleri kesilir.
            (_live.Playing, _live.SongTime, _live.Tempo) = (true, 3.5, 160);
            await m.PulseAsync();
            Assert.Equal((Mascot.MonoPose.Dance, SystemParameters.ClientAreaAnimation), (m.Pose, m.Animating));
            var asked = _live.Calls.Count;
            await Task.Delay(500);
            Assert.True(_live.Calls.Count - asked <= 2, "Live'a her karede soruluyor");
            _live.Playing = false;
            await m.PulseAsync();
            Assert.Equal((Mascot.MonoPose.Idle, false), (m.Pose, m.Animating));

            // Sürüklemek tıklamak değildir; bırakınca görünen alana döner ve yer saklanır.
            var at = m.Bounds();
            m.DragBy(2, 1);
            Assert.Equal(at, m.Bounds());
            m.DragBy(-300, -5000);
            m.Release();
            Assert.Equal((at.Left - 300, -9000), (m.Bounds().Left, m.Bounds().Top));
            Assert.Equal((at.Left - 300, -9000), (_settings.MonoX, _settings.MonoY));
            Assert.Equal(0, restored);

            _vm.Draft = "yarım kalan";
            _live.Playing = true;
            await m.PulseAsync();
            m.Vanish();
            Assert.False(m.IsVisible || m.Bubble.IsVisible || m.Animating);
            Assert.Equal("yarım kalan", _vm.Draft);
            m.Appear();
            // Kedi kapatılırsa uygulama kapanmaz, yalnız gizlenir.
            m.Close();
            Assert.False(m.IsVisible);
            m.Appear();
        }
        finally { m.CloseForGood(); }
        Assert.Throws<DirectoryNotFoundException>(() => new MonoWindow(_vm, _settings, () => { }, _d.File("yok")));
    });

    /// <summary>Görünen her düğmenin ortasına düşen tıklamayı düğmenin kendisi almalı; üstünde görünmez bir katman kalmamalı.</summary>
    [Fact]
    public Task Gorunen_dugmelerin_ustunu_hicbir_sey_ortmez() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        var covered = new List<string>();
        var seen = new List<string>();
        async Task Check(string state, double width, string? panel = null)
        {
            Sta.UseAppResources();
            // Tıklama yalnız gösterilen pencerede sınanabilir: içerik ekranın dışında, odağı almadan açılır.
            var made = new MainWindow(_vm, _settings);
            var root = (FrameworkElement)made.Content;
            made.Content = null;
            var w = new Window { Resources = made.Resources, DataContext = _vm, Content = root, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Width = width, Height = 820, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            // Panelin genişliğini asıl pencere kendi boyuna göre verir; o burada gösterilmez.
            if (panel is not null && made.FindName(panel) is FrameworkElement p) (p.Width, p.Visibility, p.Opacity) = (320, Visibility.Visible, 1);
            w.Show();
            try
            {
            await Task.Delay(900);
            root.UpdateLayout();
            foreach (var b in Buttons(panel is null ? root : (DependencyObject)made.FindName(panel)).Where(b => b.ActualWidth > 0 && b.IsEnabled && Shown(b, root)))
            {
                var at = b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), root);
                // Kaydırınca görünecek olan ya da camın altından geçen sayılmaz.
                if (panel is null && (at.Y < 130 || at.Y > 660) && b.DataContext is not MainViewModel) continue;
                var name = $"{state} {width}: {(System.Windows.Automation.AutomationProperties.GetName(b) is { Length: > 0 } a ? a : b.Content as string)}";
                seen.Add(name);
                // Tıklamayı alan ama hiçbir işe bağlı olmayan düğme de ölüdür.
                if (state == "açılış" && at.Y is > 130 and < 660 && b.Command?.CanExecute(b.CommandParameter) != true) covered.Add(name + " <- komut yok");
                var hit = root.InputHitTest(at) as DependencyObject;
                var x = hit;
                while (x is not null && x != b) x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x);
                if (x is null) covered.Add($"{name} <- {hit?.GetType().Name} {(hit as FrameworkElement)?.Name}");
            }
            }
            finally { w.Content = null; w.Close(); }
        }
        foreach (var w in new[] { 860.0, 1100, 520 }) await Check("açılış", w);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Zincir") with { Actions = [Chain[0]] }));
        await _vm.TryCommand.ExecuteAsync(_vm.Prompts[2]);
        foreach (var w in new[] { 860.0, 520 }) await Check("onay", w);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        foreach (var w in new[] { 860.0, 520 }) await Check("plan", w);
        await Last<ProposalItem>().ApplyCommand.ExecuteAsync(null);
        foreach (var w in new[] { 860.0, 520 }) await Check("sonuç", w);
        foreach (var w in new[] { 860.0, 520 })
        {
            _vm.LeftOpen = true;
            await Check("kanallar", w, "LeftPanel");
            _vm.LeftOpen = false;
            foreach (var pane in new[] { "0", "1", "2" })
            {
                _vm.RightOpen = false;
                _vm.ShowPaneCommand.Execute(pane);
                await Check("panel " + pane, w, "RightPanel");
            }
            _vm.RightOpen = false;
        }
        Assert.True(covered.Count == 0, "ÖRTÜLÜ:\n" + string.Join("\n", covered) + "\nGÖRÜLEN:\n" + string.Join("\n", seen));
        foreach (var t in _vm.Prompts.Append(_vm.StartText).Append("Planı uygula").Append("Geri al")) Assert.Contains(seen, x => x.EndsWith(": " + t));
        foreach (var t in new[] { "kanallar", "panel 0", "panel 1", "panel 2" }) Assert.Contains(seen, x => x.StartsWith(t));

        static IEnumerable<System.Windows.Controls.Primitives.ButtonBase> Buttons(DependencyObject o) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => VisualTreeHelper.GetChild(o, i)).SelectMany(c => c is System.Windows.Controls.Primitives.RepeatButton ? [] : c is System.Windows.Controls.Primitives.ButtonBase b ? [b] : Buttons(c));
        static bool Shown(DependencyObject? o, DependencyObject root) { for (; o is not null && o != root; o = VisualTreeHelper.GetParent(o)) if (o is UIElement { Visibility: not Visibility.Visible }) return false; return true; }
    });

    [Fact]
    public Task Ikinci_verse_istegi_klipleri_okur_degistirmez() => Sta.RunAsync(async () =>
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
    });

    [Fact]
    public Task Anahtarsizken_elle_adim_calisir_model_cagrilmaz() => Sta.RunAsync(async () =>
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
    });

    [Fact]
    public Task Okunamayan_otomasyonda_uygula_kullanici_onayina_kadar_kapali() => Sta.RunAsync(async () =>
    {
        _live.SavedLanes = null;
        await _c.RefreshAsync(default);
        (_vm.ManualTrack, _vm.ManualKind, _vm.ManualValue) = (_vm.Tracks[0], 1, "0.2");
        await _vm.ProposeManualCommand.ExecuteAsync(null);
        var card = Last<ProposalItem>();
        Assert.False(card.ApplyCommand.CanExecute(null));
        card.Acknowledged = true;
        Assert.True(card.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public Task Set_yeniden_yuklenince_kilit_kaybolmaz() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        _vm.Tracks[0].IsLocked = true;
        _live.Scope = "s2";
        await _c.RefreshAsync(default);
        Assert.Equal("Kick", _vm.LockedTracks.Single().RawName);
        Assert.True(_locks.IsLocked("s2:1"));
    });

    [Fact]
    public Task Ekran_karesi_ayar_kapali_olsa_da_onaysiz_gitmez() => Sta.RunAsync(async () =>
    {
        _settings.AskBeforeSending = false;
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply());
        await _c.RefreshAsync(default);
        await Send("Bas biraz kısılsın");
        Assert.Single(_model.Sent);
        _vm.Frame = new AttachedFrame(new CapturedWindow(new(7, "Eklenti", 1), new(0, 0, 10, 10), new byte[400]), new ScreenFrame("Eklenti", [1], 10, 10), (_, _) => []);
        await Send("Bu eklentide ne görüyorsun?");
        Assert.Single(_model.Sent);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Equal(2, _model.Sent.Count);
    });

    /// <summary>XAML hataları derlemede görünmez; pencereler dolu içerikle iki genişlikte yerleştirilir.</summary>
    [Fact]
    public Task Pencereler_dolu_icerikle_genis_ve_dar_kurulur() => Sta.RunAsync(async () =>
    {
        await FillAsync();
        Sta.Run(() =>
        {
            Sta.UseAppResources();
            var w = new MainWindow(_vm, _settings);
            _vm.LeftOpen = _vm.RightOpen = _vm.ManualOpen = true;
            foreach (var width in new[] { 1100.0, 440.0 })
            {
                var root = (FrameworkElement)w.Content;
                root.Measure(new Size(width, 800));
                root.Arrange(new Rect(0, 0, width, 800));
                root.UpdateLayout();
                Assert.True(Count<Button>(root) > 12, $"{width}: {Count<Button>(root)} düğme");
            }
            var settings = (FrameworkElement)new SettingsWindow(new SettingsViewModel(_vm.Services)).Content;
            settings.Measure(new Size(560, 520));
            settings.Arrange(new Rect(0, 0, 560, 520));
        });

        static int Count<T>(DependencyObject o) => (o is T ? 1 : 0) + Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Sum(i => Count<T>(VisualTreeHelper.GetChild(o, i)));
    });

    private async Task FillAsync()
    {
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Bası kıs", new DraftStep("track_volume", "t2", 0.66, null)), FakeModel.Option("Tavsiye")));
        await Send("Nakarat fazla doldu");
        var c = Last<ChoiceItem>();
        await c.PickCommand.ExecuteAsync(c.Choices[^1]);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Equal(2, _vm.Chat.OfType<ProposalItem>().Count());
    }

    /// <summary>Panel açılıp kapanırken ekrana düşen karelerin aralığı. Pencereyi gösterir.</summary>
    [RealScreenTests.ScreenFact]
    public async Task Panel_gecisi_akicidir()
    {
        await FillAsync();
        var ms = new List<double>();
        await Sta.RunAsync(async () =>
        {
            Sta.UseAppResources();
            var w = new MainWindow(_vm, _settings) { Left = 40, Top = 40, ShowActivated = false };
            w.Show();
            await Task.Delay(1800);
            TimeSpan last = default;
            void Frame(object? s, EventArgs e) { var t = ((RenderingEventArgs)e).RenderingTime; if (t == last) return; if (last != default) ms.Add((t - last).TotalMilliseconds); last = t; }
            foreach (var width in new[] { 860.0, 520.0 })
            {
                w.Width = width;
                await Task.Delay(500);
                for (var i = 0; i < 4; i++)
                {
                    _vm.RightOpen = !_vm.RightOpen;
                    last = default;
                    CompositionTarget.Rendering += Frame;
                    await Task.Delay(330);
                    CompositionTarget.Rendering -= Frame;
                    await Task.Delay(120);
                }
            }
            w.Hide();
        });
        ms.Sort();
        output.WriteLine($"{ms.Count} kare, ortanca {ms[ms.Count / 2]:0.0} ms, %95 {ms[(int)(ms.Count * 0.95)]:0.0} ms, en uzun {ms[^1]:0.0} ms, animasyon {App.Services.Motion.Enabled}");
        Assert.True(ms[(int)(ms.Count * 0.95)] < 34);
    }

    [Fact]
    public Task Iki_dosya_acilinca_karsilastir_A_ve_B_yapar() => Sta.RunAsync(async () =>
    {
        await _c.RefreshAsync(default);
        await _vm.DropAudioAsync(Wav.Sine(_d.File("a.wav"), 1, 0.2f));
        await _vm.DropAudioAsync(Wav.Sine(_d.File("b.wav"), 1, 0.4f));
        _live.Audio = (_, _) => (JsonObject)JsonNode.Parse("""{"a":{"loudness":{"integrated_lufs":-20}},"b":{"loudness":{"integrated_lufs":-14}},"delta":{"lufs_delta_lu":6,"band_deltas":{}}}""")!;
        await _vm.Audio.CompareAsync();
        Assert.Equal(["A", "B"], _vm.Audio.Items.Select(i => i.Badge));
        Assert.True(_vm.Audio.HasPair);
        Assert.Equal((0, -6), (_vm.Audio.Comparison!.Match.GainADb, _vm.Audio.Comparison.Match.GainBDb));
    });
}
