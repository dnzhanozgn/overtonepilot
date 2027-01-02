using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

/// <summary>Yalnız kullanıcı yazma denemesine izin verdiyse çalışır. Değer, günlüğün yazılacağı klasördür; böylece yarıda kalan deneme sonradan da geri alınabilir.</summary>
public sealed class LiveWriteFactAttribute : FactAttribute
{
    public const string Variable = "OVERTONE_LIVE_WRITE";
    public LiveWriteFactAttribute() { if (!Directory.Exists(Environment.GetEnvironmentVariable(Variable))) Skip = Variable + " bir klasör göstermiyor"; }
}

/// <summary>
/// Gerçek Live'da yazma denemesi. Yalnız kaydedilmemiş ya da "Pilot Deneme" adlı boş sette yazar; <see cref="TestSetGuard"/> bunu her yazmada yeniden denetler.
/// Çalma ve kayıt başlatmaz, sonunda her şeyi Pilot'un kendi geri almasıyla kaldırır.
/// </summary>
[Trait("Kategori", "GercekLiveYazma")]
public sealed class RealWriteTests(ITestOutputHelper output) : IAsyncLifetime
{
    // Yeni kullanıcının alacağı sunucu denenir; paket derlenmediyse kurulu olan.
    private static string? Server => File.Exists(LiveInstallation.BundledServer) ? LiveInstallation.BundledServer : LiveInstallation.FindServer(null);
    private readonly LiveConnection _c = new(async (p, ct) => new GuardedHost(new BridgedHost(await McpProcessHost.StartAsync(p, new PilotLog(null), ct), new PilotBridge(PilotBridge.DefaultStateFile))), () => Server, new PilotLog(null));
    private readonly LockBook _locks = new();
    private readonly StopGate _stop = new();
    private readonly List<string> _batches = [];
    private readonly HandleBook _handles = new();
    private LiveGateway _g = null!;
    private ActionJournal _journal = null!;
    private ActionRunner _runner = null!;
    private ActionPlanner _planner = null!;

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _c.DisposeAsync().AsTask();

    private static DraftAction A(string tool, string args) => new(tool, (JsonObject)JsonNode.Parse(args)!, "");

    private async Task OpenAsync()
    {
        Assert.True(await _c.RefreshAsync(default), _c.Status.ToString());
        _g = _c.Gateway!;
        _journal = new(Path.Combine(Environment.GetEnvironmentVariable(LiveWriteFactAttribute.Variable)!, $"actions-{DateTime.Now:HHmmss}.jsonl"));
        _runner = new(_g, _journal, _locks, _stop);
        _planner = new(_g, _locks, _handles, new DeviceCatalog(_g));
        Assert.True(await ProblemAsync() is null, await ProblemAsync());
    }

    /// <summary>Set boş deneme seti değilse nedeni.</summary>
    private async Task<string?> ProblemAsync()
    {
        var s = await _g.GetSessionAsync(default);
        var n = await _g.GetSnapshotAsync(default);
        if (!TestSetGuard.IsTestSet(s.FilePath, s.SetName)) return "Açık set deneme seti değil; yazılmadı.";
        if (s.IsPlaying || s.RecordMode) return "Transport çalışıyor; yazılmadı.";
        if (s.MasterDevices.Count > 0 || n.Tracks.Any(t => t.SessionClips > 0 || t.Devices.Count > 0)) return "Set boş değil; yazılmadı.";
        foreach (var t in n.Tracks) if ((await _g.GetArrangementAsync(t.Index, default)).Count > 0) return "Arrangement boş değil; yazılmadı.";
        return null;
    }

    /// <summary>Setin karşılaştırılacak hâli: genel ayarlar, master, return'ler ve bütün kanallar.</summary>
    private async Task<string> StateAsync()
    {
        var o = await _g.ReadRawAsync("get_session_info", [], default);
        // Çalma çizgisi setin içeriği değildir; Live aranjmana klip konunca onu kendisi taşır. Yeri ayrıca yazılır.
        output.WriteLine($"çalma çizgisi: {o["current_song_time"]}");
        foreach (var k in new[] { "can_undo", "can_redo", "song_length", "current_song_time" }) o.Remove(k);
        var state = new ActionState(_g);
        var text = o.ToJsonString();
        for (var i = 0; i < (await _g.GetSnapshotAsync(default)).Returns.Count; i++) text += "\n" + (await _g.ReadRawAsync("get_track_info", new() { ["track_type"] = "return", ["track_index"] = i }, default)).ToJsonString();
        foreach (var t in (await _g.GetSnapshotAsync(default)).Tracks)
        {
            var way = (await _g.ReadRawAsync("get_track_info", new() { ["track_index"] = t.Index, ["include_routing"] = true }, default))["routing"]!;
            text += $"\n{t.Id} {t.Name} {t.Muted} {way["monitoring"]} {string.Join(" / ", new[] { "input_routing_type", "input_routing_channel", "output_routing_type", "output_routing_channel" }.Select(k => way[k]?["display_name"]))} {await state.FingerprintAsync(t.Index, default)}";
        }
        return text;
    }

    private async Task<PlanContext> ContextAsync()
    {
        var s = await _g.GetSessionAsync(default);
        var n = await _g.GetSnapshotAsync(default);
        return new(new(n.Scope, s.FilePath, s.SetName), [.. n.Tracks.Select(t => t.Id)]);
    }

    private async Task ApplyAsync(string batch, params DraftAction[] drafts)
    {
        var (steps, issues) = await _planner.BuildAsync(drafts, await _g.GetSessionAsync(default), await _g.GetSnapshotAsync(default), default);
        Assert.True(issues.Count == 0, string.Join("; ", issues));
        _batches.Add(batch);
        var results = await _runner.ApplyAsync(batch, "Deneme", await ContextAsync(), steps, null, default);
        foreach (var r in results) output.WriteLine($"{batch}: {r.Step.Title} | {r.Step.Detail} → {r.Outcome} {r.Message}");
        Assert.All(results, r => Assert.True(r.Outcome == ActionOutcome.Verified, $"{r.Step.Title}: {r.Outcome} {r.Message}"));
    }

    private async Task<bool> UndoAsync(string batch)
    {
        var undo = await _runner.UndoAsync(batch, default);
        foreach (var u in undo) output.WriteLine($"{batch} geri al: {u.Record.Title} → {(u.Restored ? "tamam" : "OLMADI")} {u.Message}");
        return undo.Count > 0 && undo.All(u => u.Restored);
    }

    private async Task WithCleanupAsync(Func<Task> body)
    {
        await OpenAsync();
        var before = await StateAsync();
        try { await body(); }
        finally
        {
            foreach (var b in _batches.AsEnumerable().Reverse()) if (_journal.Items.Any(r => r.Batch == b && r.CanUndo)) await UndoAsync(b);
            var after = await StateAsync();
            output.WriteLine(after == before ? "Set başlangıçtaki hâlinde." : $"SET FARKLI\nönce:\n{before}\nsonra:\n{after}");
        }
        Assert.Equal(before, await StateAsync());
    }

    [LiveWriteFact]
    public Task Kanal_pan_seviye_cihaz_ve_klip_yazilir_tek_tek_geri_alinir() => WithCleanupAsync(async () =>
    {
        var at = (await _g.GetSnapshotAsync(default)).Tracks.Count;
        await ApplyAsync("kanal", A("create_track", """{"kind":"midi","name":"Pilot Deneme"}"""));
        var id = (await _g.GetSnapshotAsync(default)).Tracks[at].Id;

        // Mikser ve cihaz önerilerinin yürütücüsü: oku, değiştir, doğrula, geri yükle, yeniden oku.
        var mixer = new PlanExecutor(_g, _g, new Journal(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())), _locks, _stop);
        async Task Round(DraftStep step, Func<Task<double>> read)
        {
            var (p, context) = await new PlanBuilder(_g, _locks).BuildAsync(new("Deneme", "", "", "", "user_heard", "", "", "", null, [step], []), true, _c.Features, default);
            Assert.True(p.CanApply, string.Join("; ", p.Issues));
            var old = await read();
            var r = (await mixer.ApplyAsync(p.Title, context!, p.Steps, true, null, default)).Results.Single();
            var now = await read();
            var u = (await mixer.UndoAsync([r.Step.Id], default)).Single();
            output.WriteLine($"{r.Step.Target.Describe()}: {old:R} → {now:R} ({r.Outcome}) → {await read():R} ({u.Message})");
            Assert.True(r.Ok, r.Message);
            Assert.NotEqual(old, now);
            Assert.True(u.Restored, u.Message);
            Assert.Equal(old, await read());
        }
        await Round(new("track_pan", id, -0.25, null), async () => (await _g.GetTrackAsync(at, default)).Pan);
        await Round(new("track_volume", id, 0.65, null), async () => (await _g.GetTrackAsync(at, default)).Volume);
        await Round(new("track_send", id, 0.4, null, 0), async () => (await _g.GetTrackAsync(at, default)).Sends[0]);

        await ApplyAsync("ayar", A("set_track_settings", $$"""{"track_index":{{at}},"pan":0.3,"volume":0.7,"mute":true,"sends":{"1":0.5} }"""));
        await ApplyAsync("cihaz", A("load_browser_item", $$"""{"uri":"device:Drift","track_index":{{at}}}"""));

        var all = (await _g.GetDeviceParametersAsync(at, 0, null, default)).Parameters;
        output.WriteLine(string.Join(", ", all.Take(60).Select(x => $"{x.Index} {x.Name}={x.Display}")));
        var hz = all.First(x => x is { Enabled: true, Quantized: false, AutomationState: 0 } && x.Display?.EndsWith("Hz", StringComparison.Ordinal) == true);
        await Round(new("device_parameter", id, hz.Min + (hz.Max - hz.Min) * 0.4, null, null, 0, hz.Index, hz.Name), async () => (await _g.GetDeviceParametersAsync(at, 0, null, default)).Parameters[hz.Index].Value);
        await ApplyAsync("parametre", A("set_device_parameter", new JsonObject { ["track_index"] = at, ["device_index"] = 0, ["values"] = new JsonObject { [hz.Name] = "800 Hz" } }.ToJsonString()));

        await ApplyAsync("klip", A("write_clip_notation", $$"""{"track_index":{{at}},"clip_index":0,"notation":"1|1 C3 v64 p0.7 vd10 rv30\n1|3 E3 v110 mute","length":16}"""));
        await ApplyAsync("klip ayarı", A("set_clip_settings", $$"""{"track_index":{{at}},"clip_index":0,"name":"Deneme","loop_end":8}"""));
        await ApplyAsync("nota", A("write_clip_notation", $$"""{"track_index":{{at}},"clip_index":0,"notation":"1|1 G3","replace":true}"""));
        await ApplyAsync("aranjman", A("duplicate_to_arrangement", $$"""{"track_index":{{at}},"clip_index":0,"destination_time":32}"""));

        foreach (var b in new[] { "aranjman", "nota", "klip ayarı", "klip", "parametre", "cihaz", "ayar", "kanal" }) Assert.True(await UndoAsync(b), b);
    });

    [LiveWriteFact]
    public Task Aranjman_plani_tek_onayla_kurulur_sonradan_degisirse_korunur_sonra_geri_alinir() => WithCleanupAsync(async () =>
    {
        var at = (await _g.GetSnapshotAsync(default)).Tracks.Count;
        await ApplyAsync("plan",
            A("create_track", """{"kind":"midi","name":"Pilot Deneme"}"""),
            A("load_browser_item", $$"""{"uri":"device:Drift","track_index":{{at}}}"""),
            A("write_clip_notation", $$"""{"track_index":{{at}},"clip_index":0,"notation":"1|1 C3","length":16}"""),
            A("duplicate_to_arrangement", $$"""{"track_index":{{at}},"clip_index":0,"destination_time":32}"""),
            A("set_track_settings", $$"""{"track_index":{{at}},"volume":0.6}"""));

        // Sonradan elle yapılmış gibi bir değişiklik: kanal ve içindekiler olduğu gibi kalmalı.
        var id = (await _g.GetSnapshotAsync(default)).Tracks[at].Id;
        await _g.SetTrackAsync(at, id, "pan", 0.2, default);
        try { Assert.False(await UndoAsync("plan")); }
        finally { await _g.SetTrackAsync(at, id, "pan", 0.0, default); }
        Assert.Equal(id, (await _g.GetSnapshotAsync(default)).Tracks[at].Id);
        Assert.True(await UndoAsync("plan"));
    });

    [LiveWriteFact]
    public Task Return_cihazi_ve_gonderimiyle_kurulur_ve_geri_alinir() => WithCleanupAsync(async () =>
    {
        var n = await _g.GetSnapshotAsync(default);
        var (at, r) = (n.Tracks.Count, n.Returns.Count);
        await ApplyAsync("return",
            A("create_track", """{"kind":"midi","name":"Pilot Deneme"}"""),
            A("create_track", """{"kind":"return","name":"Oda"}"""),
            A("insert_device", $$"""{"track_type":"return","track_index":{{r}},"device_name":"Reverb"}"""),
            A("set_device_parameter", $$"""{"track_type":"return","track_index":{{r}},"device_index":0,"values":{"Dry/Wet":"100 %"} }"""),
            A("set_track_settings", $$"""{"track_index":{{at}},"sends":{"{{r}}":0.4} }"""),
            A("set_track_settings", $$"""{"track_index":0,"sends":{"{{r}}":0.3} }"""));
        output.WriteLine(string.Join(", ", (await _g.GetSnapshotAsync(default)).Returns));
        Assert.True(await UndoAsync("return"));
        Assert.Equal(r, (await _g.GetSnapshotAsync(default)).Returns.Count);
    });

    [LiveWriteFact]
    public Task Sidechain_ve_bus_yonlendirmesi_kurulur_ve_geri_alinir() => WithCleanupAsync(async () =>
    {
        var at = (await _g.GetSnapshotAsync(default)).Tracks.Count;
        string Side(string field, string name) => $$"""{"track_index":{{at + 1}},"device_index":0,"field":"{{field}}","display_name":"{{name}}"}""";
        await ApplyAsync("sidechain",
            A("create_track", """{"kind":"midi","name":"Deneme Kick"}"""), A("insert_device", $$"""{"track_index":{{at}},"device_name":"Drift"}"""), A("create_track", """{"kind":"midi","name":"Deneme Bas"}"""), A("create_track", """{"kind":"audio","name":"Deneme Bus"}"""),
            A("insert_device", $$"""{"track_index":{{at + 1}},"device_name":"Compressor"}"""),
            A("set_device_routing", Side("input_routing_type", "Deneme Kick")), A("set_device_routing", Side("input_routing_channel", "Pre FX")),
            A("set_track_settings", $$"""{"track_index":{{at + 2}},"monitoring":0}"""),
            A("set_track_settings", $$"""{"track_index":{{at}},"output_routing_type":"Deneme Bus"}"""));
        output.WriteLine((await _g.ReadRawAsync("get_device_routing", new() { ["track_index"] = at + 1, ["device_index"] = 0 }, default)).ToJsonString());
        // Var olan bağlantıyı değiştirmek: eskisine dönmeli.
        await ApplyAsync("kaynak", A("set_device_routing", Side("input_routing_type", "Deneme Bus")), A("set_device_routing", Side("input_routing_channel", "Post FX")));
        await ApplyAsync("çıkış", A("set_track_settings", $$"""{"track_index":{{at}},"output_routing_type":"Sends Only"}"""));
        foreach (var b in new[] { "çıkış", "kaynak", "sidechain" }) Assert.True(await UndoAsync(b), b);

        // Setin var olan ses kanalı yeni bus'a ve yeni kaynağa bağlanır. Geri alınca eski çıkışına dönmeli, "Sends Only"da susmamalı.
        var old = (await _g.GetSnapshotAsync(default)).Tracks.First(t => t.Type == "audio").Index;
        await ApplyAsync("var olan",
            A("create_track", """{"kind":"midi","name":"Deneme Kick"}"""), A("insert_device", $$"""{"track_index":{{at}},"device_name":"Drift"}"""), A("create_track", """{"kind":"audio","name":"Deneme Bus"}"""),
            A("set_track_settings", $$"""{"track_index":{{old}},"output_routing_type":"Deneme Bus"}"""),
            A("insert_device", $$"""{"track_index":{{old}},"device_name":"Compressor"}"""),
            A("set_device_routing", $$"""{"track_index":{{old}},"device_index":0,"field":"input_routing_type","display_name":"Deneme Kick"}"""));
        Assert.True(await UndoAsync("var olan"));
        Assert.Equal("Main", LiveGateway.S((await _g.ReadRawAsync("get_track_info", new() { ["track_index"] = old, ["include_routing"] = true }, default))["routing"]!["output_routing_type"]!["display_name"]));
    });

    [LiveWriteFact]
    public Task Otomasyon_yazilir_okunur_temizlenir_ve_klip_yerlesir() => WithCleanupAsync(async () =>
    {
        var at = (await _g.GetSnapshotAsync(default)).Tracks.Count;
        await ApplyAsync("kanal", A("create_track", """{"kind":"midi","name":"Pilot Deneme"}"""), A("insert_device", $$"""{"track_index":{{at}},"device_name":"Auto Filter"}"""), A("write_clip_notation", $$"""{"track_index":{{at}},"clip_index":0,"notation":"1|1 C3","length":16}"""));
        var hz = (await _g.GetDeviceParametersAsync(at, 0, null, default)).Parameters.First(x => x is { Enabled: true, Quantized: false } && x.Name.Contains("Freq"));
        string Line(double from, double to) => new JsonObject { ["track_index"] = at, ["clip_index"] = 0, ["device_index"] = 0, ["parameter"] = hz.Name, ["mode"] = "ramp", ["step_length"] = 0.125, ["points"] = new JsonArray(new JsonObject { ["time"] = 0.01, ["value"] = hz.Min + (hz.Max - hz.Min) * from }, new JsonObject { ["time"] = 16, ["value"] = hz.Min + (hz.Max - hz.Min) * to }) }.ToJsonString();
        await ApplyAsync("otomasyon", A("write_automation", Line(0.2, 0.9)));
        Assert.True(await UndoAsync("otomasyon"));
        await ApplyAsync("yeniden", A("write_automation", Line(0.3, 0.8)));
        await ApplyAsync("üstüne", A("write_automation", Line(0.9, 0.1)));
        var (steps, issues) = await _planner.BuildAsync([A("duplicate_to_arrangement", $$"""{"track_index":{{at}},"clip_index":0,"destination_time":32}""")], await _g.GetSessionAsync(default), await _g.GetSnapshotAsync(default), default);
        Assert.Empty(issues);
        await ApplyAsync("yerleştir", A("duplicate_to_arrangement", $$"""{"track_index":{{at}},"clip_index":0,"destination_time":32}"""));
        var now = (await _g.GetDeviceParametersAsync(at, 0, hz.Name, default)).Parameters.First(x => x.Name == hz.Name);
        output.WriteLine($"uyarı: {steps[0].Warning}; yerleştikten sonra {hz.Name} otomasyon durumu {now.AutomationState}");
        // Otomasyonu değiştirilmiş kanal silinmez diye korunabilir; bu yüzden önce klip ve otomasyon kalkar.
        Assert.True(await UndoAsync("yerleştir"));
        output.WriteLine("geride kalan: " + string.Join(", ", _runner.LeftBehind));
        Assert.Contains(hz.Name, Assert.Single(_runner.LeftBehind));
        async Task<int> State() => (await _g.GetDeviceParametersAsync(at, 0, hz.Name, default)).Parameters.First(x => x.Name == hz.Name).AutomationState;
        output.WriteLine($"klip geri alınınca otomasyon durumu {await State()}");
        await ApplyAsync("temizle", A("clear_automation", new JsonObject { ["track_index"] = at, ["clip_index"] = 0, ["device_index"] = 0, ["parameter"] = hz.Name }.ToJsonString()));
        output.WriteLine($"Session çizgisi de silinince {await State()}");
        Assert.True(await UndoAsync("kanal"));
    });

    [LiveWriteFact]
    public Task Rack_kurulur_doldurulur_cihaz_tasinir_ve_geri_alinir() => WithCleanupAsync(async () =>
    {
        var at = (await _g.GetSnapshotAsync(default)).Tracks.Count;
        async Task<string> Rack(int device) => (await _g.ReadRawAsync("get_rack_info", new() { ["track_index"] = at, ["device_index"] = device }, default)).ToJsonString();
        await ApplyAsync("rack", A("create_track", """{"kind":"audio","name":"Pilot Deneme"}"""), A("insert_device", $$"""{"track_index":{{at}},"device_name":"Utility"}"""), A("insert_device", $$"""{"track_index":{{at}},"device_name":"Audio Effect Rack"}"""));
        output.WriteLine("boş rack: " + await Rack(1));
        await ApplyAsync("zincir", A("insert_rack_chain", $$"""{"track_index":{{at}},"device_index":1,"name":"Dry"}"""), A("insert_rack_chain", $$"""{"track_index":{{at}},"device_index":1,"name":"Wet"}"""));
        var chains = (JsonArray)JsonNode.Parse(await Rack(1))!["chains"]!;
        await ApplyAsync("iç", A("insert_device", $$"""{"track_index":{{at}},"rack_index":1,"chain_index":{{chains.Count - 1}},"device_name":"Saturator"}"""));
        output.WriteLine("dolu rack: " + await Rack(1));
        await ApplyAsync("iç ayar", A("set_device_parameter", $$"""{"track_index":{{at}},"device_index":1,"chain_index":{{chains.Count - 1}},"chain_device_index":0,"values":{"Dry/Wet":"50 %"} }"""));
        Assert.True(await UndoAsync("iç ayar"));
        await ApplyAsync("taşı", A("move_device", $$"""{"src_track_index":{{at}},"src_device_index":1,"dst_track_index":{{at}},"dst_device_index":0}"""));
        Assert.True(await UndoAsync("taşı"));
        await ApplyAsync("sona", A("move_device", $$"""{"src_track_index":{{at}},"src_device_index":0,"dst_track_index":{{at}},"dst_device_index":-1}"""));
        Assert.True(await UndoAsync("sona"));
        Assert.True(await UndoAsync("rack"));
        // Aynı iş tek planda: kanal, rack, zincirler ve içindeki cihaz birlikte kalkar.
        await ApplyAsync("tek", A("create_track", """{"kind":"audio","name":"Pilot Deneme"}"""), A("insert_device", $$"""{"track_index":{{at}},"device_name":"Audio Effect Rack"}"""), A("insert_rack_chain", $$"""{"track_index":{{at}},"device_index":0,"name":"Wet"}"""), A("insert_device", $$"""{"track_index":{{at}},"rack_index":0,"chain_index":0,"device_name":"Saturator"}"""));
        Assert.True(await UndoAsync("tek"));
    });

    private async Task<JsonArray> DevicesAsync(JsonObject target) => (JsonArray)(await _g.ReadRawAsync("get_track_info", target, default))["devices"]!;

    /// <summary>Kullanıcı planı okurken Live tarayıcı adresini unutur (60 sn). Plan yine de yarıda kalmamalı.</summary>
    [LiveWriteFact]
    public Task Bir_dakikadan_gec_onaylanan_plan_cihazi_yine_yukler() => WithCleanupAsync(async () =>
    {
        var at = (await _g.GetSnapshotAsync(default)).Tracks.Count;
        await ApplyAsync("kanal", A("create_track", """{"kind":"audio","name":"Pilot Deneme"}"""));
        var (steps, issues) = await _planner.BuildAsync(
            [
                A("load_browser_item", $$"""{"uri":"device:EQ Eight","track_index":{{at}}}"""),
                A("set_device_parameter", $$"""{"track_index":{{at}},"device_index":0,"values":{"1 Filter On A":1,"1 Frequency A":"150 Hz"} }"""),
            ], await _g.GetSessionAsync(default), await _g.GetSnapshotAsync(default), default);
        Assert.True(issues.Count == 0, string.Join("; ", issues));
        var context = await ContextAsync();
        await Task.Delay(TimeSpan.FromSeconds(65));
        _batches.Add("geç");
        var results = await _runner.ApplyAsync("geç", "Deneme", context, steps, null, default);
        foreach (var r in results) output.WriteLine($"geç: {r.Step.Title} | {r.Step.Detail} → {r.Outcome} {r.Message}");
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(ActionOutcome.Verified, r.Outcome));
        foreach (var b in new[] { "geç", "kanal" }) Assert.True(await UndoAsync(b), b);
    });

    [LiveWriteFact]
    public Task Mastering_zinciri_master_kanalina_kurulur_ve_geri_alinir() => WithCleanupAsync(async () =>
    {
        string[] chain = ["EQ Eight", "Glue Compressor", "Limiter"];
        await ApplyAsync("master", [.. chain.Select(n => A("insert_device", new JsonObject { ["device_name"] = n, ["track_type"] = "master" }.ToJsonString()))]);
        Assert.Equal(chain, (await DevicesAsync(new() { ["track_type"] = "master" })).Select(d => LiveGateway.S(d!["name"])));
        await ApplyAsync("master ayarı", A("set_device_parameter", """{"track_type":"master","device_index":0,"values":{"1 Filter On A":1,"1 Frequency A":"30 Hz"} }"""));
        foreach (var b in new[] { "master ayarı", "master" }) Assert.True(await UndoAsync(b), b);
    });

    /// <summary>Live'ın kendi kitaplığından bir ses dosyası: ses kanalında plan reddedilir, MIDI kanalında Simpler olur.</summary>
    [LiveWriteFact]
    public Task Ses_dosyasi_ses_kanalinda_reddedilir_MIDI_kanalinda_Simpler_olur() => WithCleanupAsync(async () =>
    {
        var (uri, name) = FirstSample(_handles.Mask(await _g.ReadRawAsync("search_browser", new() { ["query"] = "kick", ["category"] = "samples", ["max_results"] = 50 }, default)));
        output.WriteLine($"örnek: {name}");
        var n = await _g.GetSnapshotAsync(default);
        var (steps, issues) = await _planner.BuildAsync([A("load_browser_item", new JsonObject { ["uri"] = uri, ["track_index"] = n.Tracks.First(t => t.Type == "audio").Index }.ToJsonString())], await _g.GetSessionAsync(default), n, default);
        output.WriteLine(string.Join("; ", issues));
        Assert.Single(issues);
        Assert.Empty(steps);

        var at = n.Tracks.Count;
        await ApplyAsync("örnek",
            A("create_track", """{"kind":"midi","name":"Pilot Deneme"}"""),
            A("load_browser_item", new JsonObject { ["uri"] = uri, ["track_index"] = at }.ToJsonString()),
            A("write_clip_notation", $$"""{"track_index":{{at}},"clip_index":0,"notation":"1|1 C3","length":4}"""));
        output.WriteLine((await DevicesAsync(new() { ["track_index"] = at })).ToJsonString());
        Assert.Single((await DevicesAsync(new() { ["track_index"] = at })));
        Assert.True(await UndoAsync("örnek"));
    });

    /// <summary>Tarayıcı aramasının sonucundaki ilk ses dosyası.</summary>
    internal static (string Uri, string Name) FirstSample(JsonNode? found)
    {
        var o = Nodes(found).OfType<JsonObject>().First(o => LiveGateway.S(o["uri"]) is not null && HandleBook.IsSample(LiveGateway.S(o["name"]) ?? ""));
        return (LiveGateway.S(o["uri"])!, LiveGateway.S(o["name"])!);
    }

    private static IEnumerable<JsonNode> Nodes(JsonNode? n) => n switch
    {
        JsonObject o => o.SelectMany(x => Nodes(x.Value)).Prepend(o),
        JsonArray a => a.SelectMany(Nodes).Prepend(a),
        _ => [],
    };

    /// <summary>Köprü, setin var olan boş kanallarında: ses ve MIDI klibini çoğaltır, taşır, susturur, warp'ını ve notalarını düzenler; locator'ları dener.</summary>
    [LiveWriteFact]
    public Task Kopru_klipleri_cogaltir_tasir_ve_geri_alir() => WithCleanupAsync(async () =>
    {
        Assert.Contains(PilotBridge.Capability, (await _g.GetSessionAsync(default)).Capabilities);
        var tracks = (await _g.GetSnapshotAsync(default)).Tracks;
        var (midi, audio) = (tracks.First(t => t.Type == "midi").Index, tracks.First(t => t.Type == "audio").Index);
        async Task<JsonObject> Clip(int track, int i) => (JsonObject)(await _g.ReadRawAsync("read_clips", new() { ["track_index"] = track, ["arrangement_clip_index"] = i }, default))["clip"]!;
        async Task<string> Line(int track) => string.Join(" ", (await _g.GetArrangementAsync(track, default)).Select(c => $"{c.Start:0.##}-{c.End:0.##}"));
        // Yeri dışında her şeyi aynı olmalı: warp noktaları, transpoze, gain, loop, notalar, ad.
        async Task SameAsync(int track, int a, int b)
        {
            var (x, y) = (await Clip(track, a), await Clip(track, b));
            foreach (var k in new[] { "start_time", "end_time" }) { x.Remove(k); y.Remove(k); }
            output.WriteLine($"{track}/{a}: {x.ToJsonString()}");
            Assert.True(JsonNode.DeepEquals(x, y), $"kopya farklı:\n{x.ToJsonString()}\n{y.ToJsonString()}");
        }

        var modern = ActionCatalog.PlacesAudio(await _g.GetSessionAsync(default));
        if (!modern)
        {
            // Live 11: dosyadan ses klibi, Arrangement'ta boş klip ve locator adı yok. Kalan her şey MIDI klibiyle denenir.
            await ApplyAsync("yuva", A("write_clip_notation", $$"""{"track_index":{{midi}},"clip_index":0,"notation":"1|1 C3 v64 p0.7\n1|3 E3","length":8}"""));
            await ApplyAsync("yerleştir", A("duplicate_to_arrangement", $$"""{"track_index":{{midi}},"clip_index":0,"destination_time":0}"""));
            await ApplyAsync("kopya", A("copy_arrangement_clip", $$"""{"track_index":{{midi}},"arrangement_clip_index":0,"destination_time":16,"count":2}"""));
            await SameAsync(midi, 0, 2);
            await ApplyAsync("taşı", A("move_arrangement_clip", $$"""{"track_index":{{midi}},"arrangement_clip_index":2,"destination_time":40}"""));
            await SameAsync(midi, 0, 2);
            await ApplyAsync("ayar", A("set_arrangement_clip", $$"""{"track_index":{{midi}},"arrangement_clip_index":1,"muted":true,"name":"Deneme"}"""));
            await ApplyAsync("nota", A("write_arrangement_notes", $$"""{"track_index":{{midi}},"arrangement_clip_index":1,"notes":[{"pitch":67,"start_time":1,"duration":1}],"replace":true}"""));
            output.WriteLine("midi: " + await Line(midi));
            await ApplyAsync("locator", A("create_locator", """{"time":32,"name":"Nakarat"}"""));
            await ApplyAsync("locator sil", A("edit_locator", """{"op":"delete","time":32}"""));
            foreach (var b in _batches.AsEnumerable().Reverse().ToList()) if (_journal.Items.Any(r => r.Batch == b && r.CanUndo)) Assert.True(await UndoAsync(b), b);
            return;
        }

        var wav = Wav.Sine(Path.Combine(Environment.GetEnvironmentVariable(LiveWriteFactAttribute.Variable)!, "pilot-deneme.wav"), 4, 0.1f);
        var file = LiveGateway.S(_handles.Mask(JsonValue.Create(wav)))!;
        await ApplyAsync("ses", A("create_clip", new JsonObject { ["track_index"] = audio, ["clip_index"] = 0, ["audio_path"] = file }.ToJsonString()));
        await ApplyAsync("ses yerleştir", A("duplicate_to_arrangement", $$"""{"track_index":{{audio}},"clip_index":0,"destination_time":0}"""));
        await ApplyAsync("ses ayarı", A("set_arrangement_clip", $$"""{"track_index":{{audio}},"arrangement_clip_index":0,"warping":true,"pitch_coarse":7,"gain":0.5,"name":"Deneme Ses"}"""));
        await ApplyAsync("warp", A("edit_warp_markers", $$"""{"track_index":{{audio}},"arrangement_clip_index":0,"edits":[{"op":"add","beat_time":2},{"op":"add","beat_time":3},{"op":"move","beat_time":3,"distance":0.1}]}"""));
        output.WriteLine("ses: " + await Line(audio));
        await ApplyAsync("ses kopya", A("copy_arrangement_clip", $$"""{"track_index":{{audio}},"arrangement_clip_index":0,"destination_time":32,"count":2,"every":16}"""));
        output.WriteLine("ses: " + await Line(audio));
        await SameAsync(audio, 0, 1);
        await SameAsync(audio, 0, 2);
        await ApplyAsync("ses taşı", A("move_arrangement_clip", $$"""{"track_index":{{audio}},"arrangement_clip_index":2,"destination_time":49}"""));
        await SameAsync(audio, 0, 2);
        await ApplyAsync("sustur", A("set_arrangement_clip", $$"""{"track_index":{{audio}},"arrangement_clip_index":1,"muted":true}"""));
        output.WriteLine("ses: " + await Line(audio));

        await ApplyAsync("midi", A("create_arrangement_clip", $$"""{"track_index":{{midi}},"start_time":0,"length":8,"name":"Deneme MIDI","notes":[{"pitch":60,"start_time":0,"duration":1,"velocity":90,"probability":0.7},{"pitch":64,"start_time":2,"duration":0.5}]}"""));
        await ApplyAsync("midi kopya", A("copy_arrangement_clip", $$"""{"track_index":{{midi}},"arrangement_clip_index":0,"destination_time":16,"count":2}"""));
        await SameAsync(midi, 0, 2);
        await ApplyAsync("midi nota", A("write_arrangement_notes", $$"""{"track_index":{{midi}},"arrangement_clip_index":1,"notes":[{"pitch":67,"start_time":1,"duration":1}],"replace":true}"""));
        output.WriteLine("midi: " + await Line(midi));

        await ApplyAsync("locator", A("edit_locator", """{"op":"create","time":32,"name":"Nakarat"}"""));
        await ApplyAsync("locator adı", A("edit_locator", """{"op":"rename","time":32,"name":"Nakarat 2"}"""));
        await ApplyAsync("locator sil", A("edit_locator", """{"op":"delete","time":32}"""));

        foreach (var b in _batches.AsEnumerable().Reverse().ToList()) Assert.True(await UndoAsync(b), b);
    });
}
