using System.Text.Json.Nodes;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.App.Views;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    public AcceptanceTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        this.output = output;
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

    private static readonly DraftAction[] Chain =
    [
        new("load_browser_item", (JsonObject)JsonNode.Parse("""{"uri":"device:Glue Compressor","track_type":"master"}""")!, "Miksi hafifçe toplar"),
        new("load_browser_item", (JsonObject)JsonNode.Parse("""{"uri":"device:Limiter","track_type":"master"}""")!, "Tepeleri tutar"),
        new("set_device_parameter", (JsonObject)JsonNode.Parse("""{"track_index":0,"track_type":"master","device_index":1,"values":{"Ceiling":"-1.00 dB"}}""")!, "Tavanı güvenli yere alır"),
    ];

    [Fact]
    public async Task Hazir_mesajlar_tek_dokunusla_gider_ve_soru_sormadan_modele_ulasir()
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
    }

    [Fact]
    public async Task Anahtar_yoksa_ayarlar_acilir_eklenince_istek_surer()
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
    }

    [Fact]
    public async Task Mastering_chain_once_gosterilir_onayla_kurulur_geri_al_kaldirir()
    {
        await _c.RefreshAsync(default);
        _model.Answer = async (_, tools) =>
        {
            Assert.DoesNotContain("HATA", await tools.CheckActionsAsync(Chain, default));
            return FakeModel.Reply(FakeModel.Option("Nötr zincir") with { Actions = Chain });
        };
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
    }

    [Fact]
    public async Task Yarim_kalan_plan_soylenir_sonraki_istekte_modele_bildirilir()
    {
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Zincir") with { Actions = Chain }));
        await Send("Mastering chain kur");
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        var card = Last<ProposalItem>();
        _live.OnWrite = (tool, a) => tool == "load_browser_item" && ((string)a["uri"]!).Contains("Limiter") ? new(false, () => new Core.Mcp.McpTimeoutException("süre doldu")) : null;
        await card.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ProposalState.Partial, card.State);
        Assert.True(card.Actions[1].Failed);
        Assert.True(card.CanDecide);
        await Send("Devam et");
        Assert.Contains("süre doldu", Last<PayloadItem>().Preview);
    }

    [Fact]
    public async Task Silen_adim_ayri_onay_ister_salt_okunur_istekte_eylem_uygulanmaz()
    {
        await _c.RefreshAsync(default);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Sil") with { Actions = [new("delete_track", (JsonObject)JsonNode.Parse("""{"track_index":4}""")!, "")] }));
        await Send("Boş kanalı sil");
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        var card = Last<ProposalItem>();
        Assert.True(card.NeedsAck);
        Assert.Contains("Kanalı sil", card.AckText);
        Assert.False(card.ApplyCommand.CanExecute(null));
        card.Acknowledged = true;
        Assert.True(card.ApplyCommand.CanExecute(null));

        await Send("Projeye dokunma, sadece bak");
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        var locked = Last<ProposalItem>();
        locked.Acknowledged = true;
        Assert.False(locked.ApplyCommand.CanExecute(null));
        Assert.Empty(_live.Writes);
    }

    /// <summary>Pencere açmadan görünümü resme çizer. OVERTONE_SHOTS bir klasör gösteriyorsa çalışır.</summary>
    [Fact]
    public Task Gorunum_bellekte_cizilir() => Sta.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("OVERTONE_SHOTS");
        await _c.RefreshAsync(default);
        void Shot(string name, double width, bool end = false)
        {
                Sta.UseAppResources();
                var root = (FrameworkElement)new MainWindow(_vm, _settings).Content;
                root.Measure(new Size(width, 820));
                root.Arrange(new Rect(0, 0, width, 820));
                root.UpdateLayout();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (end) { Scroller(root)!.ScrollToEnd(); root.UpdateLayout(); }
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
        Shot("bellek-acilis", 1100);
        Shot("bellek-acilis-dar", 520);
        _model.Answer = (_, _) => Task.FromResult(FakeModel.Reply(FakeModel.Option("Nötr zincir") with { Actions = [.. Chain, new("delete_track", (JsonObject)JsonNode.Parse("""{"track_index":4}""")!, "")] }));
        await _vm.TryCommand.ExecuteAsync(_vm.Prompts[2]);
        await Last<PayloadItem>().SendCommand.ExecuteAsync(null);
        Assert.Equal(4, Last<ProposalItem>().Actions.Count);
        Shot("bellek-plan", 1100, true);
        Shot("bellek-plan-dar", 520, true);
        static ScrollViewer? Scroller(DependencyObject o) => o is ScrollViewer { ScrollableHeight: > 0 } s ? s : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => Scroller(VisualTreeHelper.GetChild(o, i))).FirstOrDefault(x => x is not null);
    });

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

    /// <summary>XAML hataları derlemede görünmez; pencereler dolu içerikle iki genişlikte yerleştirilir.</summary>
    [Fact]
    public async Task Pencereler_dolu_icerikle_genis_ve_dar_kurulur()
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
    }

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
