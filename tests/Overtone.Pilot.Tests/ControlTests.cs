using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

/// <summary>Return, sidechain, otomasyon, rack ve cihaz taşıma: planlanır, yazılır, geri okunur ve geri alınır. Sahte Live üzerinde.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class ControlTests : IDisposable
{
    private readonly TempDir _d = new();
    private readonly FakeLive _live = new() { LiveVersion = "12.4.2" };
    private readonly LiveGateway _g;
    private readonly ActionPlanner _planner;
    private readonly ActionRunner _runner;

    public ControlTests()
    {
        _g = new(_live);
        var locks = new LockBook();
        _planner = new(_g, locks, new HandleBook(), new(_g));
        _runner = new(_g, new(_d.File("actions.jsonl")), locks, new StopGate()) { ProbeDelay = TimeSpan.Zero };
    }

    public void Dispose() => _d.Dispose();

    private static DraftAction A(string tool, string args) => new(tool, (JsonObject)JsonNode.Parse(args)!, "");
    private async Task<(IReadOnlyList<ActionStep> Steps, IReadOnlyList<StepIssue> Issues)> Plan(params DraftAction[] a) => await _planner.BuildAsync(a, await _g.GetSessionAsync(default), await _g.GetSnapshotAsync(default), default);

    private async Task<IReadOnlyList<ActionStep>> Good(params DraftAction[] a)
    {
        var (steps, issues) = await Plan(a);
        Assert.True(issues.Count == 0, string.Join(" | ", issues.Select(i => i.Reason)));
        return steps;
    }

    private async Task<string> Refused(params DraftAction[] a) => Assert.Single((await Plan(a)).Issues).Reason;

    private async Task<IReadOnlyList<ActionResult>> Apply(IReadOnlyList<ActionStep> steps)
    {
        var s = await _g.GetSessionAsync(default);
        var n = await _g.GetSnapshotAsync(default);
        return await _runner.ApplyAsync("p", "Deneme", new(new(n.Scope, s.FilePath, s.SetName), [.. n.Tracks.Select(t => t.Id)]), steps, null, default);
    }

    private async Task Works(IReadOnlyList<ActionStep> steps) => Assert.All(await Apply(steps), r => Assert.True(r.Outcome == ActionOutcome.Verified, $"{r.Outcome}: {r.Message}"));

    private static readonly DraftAction[] Room =
    [
        A("create_track", """{"kind":"return","name":"Room"}"""),
        A("insert_device", """{"track_type":"return","track_index":1,"device_name":"Reverb"}"""),
        A("set_track_settings", """{"track_index":2,"sends":{"1":0.4}}"""),
    ];

    [Fact]
    public async Task Yeni_return_cihazi_ve_gonderimiyle_tek_planda_kurulur_ve_geri_alinir()
    {
        var steps = await Good(Room);
        Assert.All(steps, s => Assert.True(s.Reversible, s.Detail));
        await Works(steps);
        Assert.Equal(["A-Reverb", "B-Room"], _live.Returns.Select(r => r.Name));
        Assert.Equal("Reverb", Assert.Single(_live.Returns[1].Devices).Name);
        Assert.Equal(0.4, _live.Tracks[2].Sends[1]);
        await _runner.UndoAsync("p", default);
        Assert.Equal("A-Reverb", Assert.Single(_live.Returns).Name);
        Assert.Equal([0.1], _live.Tracks[2].Sends);
    }

    [Fact]
    public async Task Kullanicinin_kullanmaya_basladigi_return_silinmez()
    {
        await Works(await Good(Room));
        _live.Tracks[0].Sends[1] = 0.3;
        await _runner.UndoAsync("p", default);
        Assert.Equal(2, _live.Returns.Count);
        Assert.Equal(0.3, _live.Tracks[0].Sends[1]);
    }

    [Theory]
    [InlineData("set_track_settings", """{"track_index":0,"sends":{"1":0.4}}""")]
    [InlineData("insert_device", """{"track_type":"return","track_index":1,"device_name":"Reverb"}""")]
    public async Task Olmayan_returne_adim_yazilmaz(string tool, string args) => Assert.Contains("B", await Refused(A(tool, args)));

    private static readonly DraftAction[] Duck =
    [
        A("insert_device", """{"track_index":1,"device_name":"Compressor"}"""),
        A("set_device_routing", """{"track_index":1,"device_index":1,"field":"input_routing_type","display_name":"Kick"}"""),
        A("set_device_routing", """{"track_index":1,"device_index":1,"field":"input_routing_channel","display_name":"post fx"}"""),
    ];

    [Fact]
    public async Task Yeni_kompresorun_sidechaini_kanal_adiyla_baglanir()
    {
        await Works(await Good(Duck));
        Assert.Equal(("1-Kick", "Post FX"), _live.Tracks[1].Devices[1].Input);
        await _runner.UndoAsync("p", default);
        Assert.Equal("Compressor", Assert.Single(_live.Tracks[1].Devices).Name);
    }

    [Fact]
    public async Task Var_olan_sidechain_eski_kaynagina_doner_sonradan_degistiyse_dokunulmaz()
    {
        _live.Tracks[1].Devices[0].Input = ("5-Davul", "Post Mixer");
        DraftAction[] two = [A("set_device_routing", """{"track_index":1,"device_index":0,"field":"input_routing_type","display_name":"1-Kick"}"""), A("set_device_routing", """{"track_index":1,"device_index":0,"field":"input_routing_channel","display_name":"Post FX"}""")];
        var steps = await Good(two);
        Assert.All(steps, s => Assert.True(s.Reversible));
        Assert.Contains("5-Davul", steps[0].Detail);
        await Works(steps);
        Assert.Equal(("1-Kick", "Post FX"), _live.Tracks[1].Devices[0].Input);
        await _runner.UndoAsync("p", default);
        Assert.Equal(("5-Davul", "Post Mixer"), _live.Tracks[1].Devices[0].Input);

        await Works(await Good(two));
        _live.Tracks[1].Devices[0].Input = ("3-Gitar", "Pre FX");
        await _runner.UndoAsync("p", default);
        Assert.Equal(("3-Gitar", "Pre FX"), _live.Tracks[1].Devices[0].Input);
    }

    [Fact]
    public async Task Belirsiz_veya_olmayan_kaynak_tahmin_edilmez_secenekler_soylenir()
    {
        _live.Tracks[1].Devices[0].Input = ("No Input", "");
        // İki kanalın adı "Gitar": hangisi olduğu belli değildir.
        foreach (var name in new[] { "Gitar", "Vokal" })
            Assert.Contains("1-Kick", await Refused(A("set_device_routing", $$"""{"track_index":1,"device_index":0,"field":"input_routing_type","display_name":"{{name}}"}""")));
    }

    [Fact]
    public async Task Kanallar_ayni_planda_acilan_busa_yonlenir_ve_geri_doner()
    {
        var steps = await Good(A("create_track", """{"kind":"audio","name":"Drum Bus"}"""), A("set_track_settings", """{"track_index":5,"monitoring":0}"""), A("set_track_settings", """{"track_index":0,"output_routing_type":"Drum Bus"}"""));
        await Works(steps);
        Assert.Equal("6-Drum Bus", _live.Tracks[0].OutputType);
        Assert.Equal(0, _live.Tracks[5].Monitoring);
        await _runner.UndoAsync("p", default);
        Assert.Equal("Master", _live.Tracks[0].OutputType);
        Assert.Equal(5, _live.Tracks.Count);
        Assert.Contains("Sends Only", await Refused(A("set_track_settings", """{"track_index":0,"output_routing_type":"Yok"}""")));
    }

    /// <summary>Gerçek Live'da görüldü: çalgısı olmayan MIDI kanalı ses kaynağı olarak listelenmez. Plan yarıda kalmak yerine baştan söylenir.</summary>
    [Fact]
    public async Task Calgisi_olmayan_midi_kanali_ses_kaynagi_olamaz()
    {
        var kick = A("create_track", """{"kind":"midi","name":"Yeni Kick"}""");
        var drift = A("load_browser_item", """{"uri":"device:Drift","track_index":5}""");
        var side = A("set_device_routing", """{"track_index":1,"device_index":1,"field":"input_routing_type","display_name":"Yeni Kick"}""");
        Assert.Contains("Yeni Kick", await Refused(kick, Duck[0], side));
        var bus = A("create_track", """{"kind":"audio","name":"Drum Bus"}""");
        var send = A("set_track_settings", """{"track_index":5,"output_routing_type":"Drum Bus"}""");
        Assert.Contains("Yeni Kick", await Refused(kick, bus, send));
        await Works(await Good(kick, drift, bus, send, Duck[0], side));
        Assert.Equal("6-Yeni Kick", _live.Tracks[1].Devices[1].Input!.Value.Type);
        await _runner.UndoAsync("p", default);
        Assert.Equal(5, _live.Tracks.Count);
        // Live 12 ana çıkışa Main der.
        Assert.Equal("Main", ActionCatalog.Pick(["Main", "Sends Only"], "Master"));
    }

    /// <summary>Gerçek Live'da görüldü: kaynağı ya da hedefi silinen bağlantı kendiliğinden değişir. Önce bağlantı eski yerine döner, sonra kanal silinir.</summary>
    [Fact]
    public async Task Var_olan_kanalin_yan_zinciri_yeni_kaynak_silinmeden_geri_doner()
    {
        await Works(await Good(Duck[0]));
        var before = _live.Tracks[1].Devices[1].Input;
        var s = await _g.GetSessionAsync(default);
        var n = await _g.GetSnapshotAsync(default);
        var steps = await Good(A("create_track", """{"kind":"midi","name":"Yeni Kick"}"""), A("load_browser_item", """{"uri":"device:Drift","track_index":5}"""), A("set_device_routing", """{"track_index":1,"device_index":1,"field":"input_routing_type","display_name":"Yeni Kick"}"""));
        Assert.All(await _runner.ApplyAsync("yan", "Deneme", new(new(n.Scope, s.FilePath, s.SetName), [.. n.Tracks.Select(t => t.Id)]), steps, null, default), r => Assert.Equal(ActionOutcome.Verified, r.Outcome));
        Assert.All(await _runner.UndoAsync("yan", default), u => Assert.True(u.Restored, u.Message));
        Assert.Equal(before, _live.Tracks[1].Devices[1].Input);
        Assert.Equal(5, _live.Tracks.Count);
    }

    [Fact]
    public async Task Baska_kanalin_ses_gonderdigi_bus_silinmez()
    {
        await Works(await Good(A("create_track", """{"kind":"audio","name":"Drum Bus"}""")));
        _live.Tracks[0].OutputType = "6-Drum Bus";
        var u = Assert.Single(await _runner.UndoAsync("p", default));
        Assert.False(u.Restored);
        Assert.Contains("Kick", u.Message);
        Assert.Equal(("6-Drum Bus", 6), (_live.Tracks[0].OutputType, _live.Tracks.Count));
    }

    private const string Sweep = """{"track_index":1,"clip_index":0,"device_index":0,"parameter":"Threshold","points":[{"time":0.01,"value":-40},{"time":4,"value":-10}]}""";

    private FakeClip Slot() => _live.Tracks[1].Slots[0] = new("Bas", 8);

    [Fact]
    public async Task Otomasyon_yazilir_geri_okunur_ve_degismediyse_temizlenir()
    {
        var clip = Slot();
        var steps = await Good(A("write_automation", Sweep));
        Assert.True(steps[0].Reversible);
        await Works(steps);
        Assert.Equal(2, clip.Envelopes["0:Threshold"].Count);
        await _runner.UndoAsync("p", default);
        Assert.Empty(clip.Envelopes);

        await Works(await Good(A("write_automation", Sweep)));
        clip.Envelopes["0:Threshold"] = [(0, -3)];
        await _runner.UndoAsync("p", default);
        Assert.Equal((0, -3), Assert.Single(clip.Envelopes["0:Threshold"]));
    }

    [Fact]
    public async Task Cizili_otomasyonun_ustune_yazmak_onceden_soylenir_sonradan_cizilenin_ustune_yazilmaz()
    {
        var clip = Slot();
        var fresh = await Good(A("write_automation", Sweep));
        clip.Envelopes["0:Threshold"] = [(0, -3)];
        Assert.Equal(ActionOutcome.Stale, Assert.Single(await Apply(fresh)).Outcome);
        Assert.Equal((0, -3), Assert.Single(clip.Envelopes["0:Threshold"]));

        var over = await Good(A("write_automation", Sweep));
        Assert.False(over[0].Reversible);
        Assert.NotNull(over[0].Warning);
        await Works(over);
    }

    [Fact]
    public async Task Klip_kalkinca_geride_kalan_otomasyon_soylenir()
    {
        var clip = Slot();
        var place = A("duplicate_to_arrangement", """{"track_index":1,"clip_index":0,"destination_time":40}""");
        await Works(await Good(place));
        Assert.All(await _runner.UndoAsync("p", default), u => Assert.True(u.Restored, u.Message));
        Assert.Empty(_runner.LeftBehind);

        clip.Envelopes["0:Threshold"] = [(0, -3)];
        await Works(await Good(place));
        Assert.All(await _runner.UndoAsync("p", default), u => Assert.True(u.Restored, u.Message));
        Assert.Contains("Threshold", Assert.Single(_runner.LeftBehind));
    }

    [Fact]
    public async Task Hatali_otomasyon_plana_girmez()
    {
        await Refused(A("write_automation", Sweep)); // klip yok
        Slot();
        await Refused(A("clear_automation", """{"track_index":1,"clip_index":0,"device_index":0,"parameter":"Threshold"}"""));
        await Refused(A("write_automation", Sweep.Replace("-40", "-400")));
        Assert.Single((await Plan(A("write_automation", Sweep), A("write_automation", Sweep))).Issues);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Planin_kurdugu_rack_doldurulur_ve_butunuyle_geri_alinir()
    {
        var steps = await Good(A("insert_device", """{"track_index":1,"device_name":"Audio Effect Rack"}"""), A("insert_rack_chain", """{"track_index":1,"device_index":1,"name":"Dry"}"""), A("insert_rack_chain", """{"track_index":1,"device_index":1,"name":"Wet"}"""),
            A("insert_device", """{"track_index":1,"rack_index":1,"chain_index":1,"device_name":"Saturator"}"""), A("set_device_parameter", """{"track_index":1,"device_index":0,"values":{"Threshold":-20}}"""));
        Assert.All(steps, s => Assert.True(s.Reversible, s.Detail));
        await Works(steps);
        Assert.Equal("Saturator", Assert.Single(_live.Tracks[1].Devices[1].Chains![1].Devices).Name);
        await _runner.UndoAsync("p", default);
        Assert.Equal("Compressor", Assert.Single(_live.Tracks[1].Devices).Name);
        Assert.Equal(-12, _live.Tracks[1].Devices[0].Parameters[0].Value);
    }

    [Fact]
    public async Task Kullanicinin_rackine_eklenen_cihaz_geri_alinamaz_diye_soylenir()
    {
        _live.Tracks[2].Devices.Add(new("Drum Rack") { Chains = [("Kick", [])], Pads = [(36, "Kick", false)] });
        Assert.False((await Good(A("insert_device", """{"track_index":2,"rack_index":1,"chain_index":0,"device_name":"Saturator"}""")))[0].Reversible);
        await Works(await Good(A("set_drum_pad", """{"track_index":2,"device_index":1,"note":36,"mute":true}""")));
        Assert.True(_live.Tracks[2].Devices[1].Pads[0].Mute);
        await _runner.UndoAsync("p", default);
        Assert.False(_live.Tracks[2].Devices[1].Pads[0].Mute);
        Assert.Contains("40", await Refused(A("set_drum_pad", """{"track_index":2,"device_index":1,"note":40,"mute":true}""")));
    }

    [Fact]
    public async Task Zincirde_yeri_degisen_cihaz_eski_yerine_doner()
    {
        _live.Tracks[1].Devices.AddRange([new("EQ Eight"), new("Utility")]);
        var steps = await Good(A("move_device", """{"src_track_index":1,"src_device_index":2,"dst_track_index":1,"dst_device_index":0}"""), A("set_device_parameter", """{"track_index":1,"device_index":1,"values":{"Threshold":-20}}"""));
        Assert.Equal("Compressor", steps[1].DeviceName);
        Assert.True(steps[0].Reversible);
        await Works(steps);
        Assert.Equal(["Utility", "Compressor", "EQ Eight"], _live.Tracks[1].Devices.Select(x => x.Name));
        await _runner.UndoAsync("p", default);
        Assert.Equal(["Compressor", "EQ Eight", "Utility"], _live.Tracks[1].Devices.Select(x => x.Name));
        Assert.Equal(-12, _live.Tracks[1].Devices[0].Parameters[0].Value);

        var across = await Good(A("move_device", """{"src_track_index":1,"src_device_index":1,"dst_track_index":2}"""));
        Assert.False(across[0].Reversible);
        await Works(across);
        Assert.Equal(["Amp", "EQ Eight"], _live.Tracks[2].Devices.Select(x => x.Name));
    }

    [Fact]
    public async Task Tasinacak_cihaz_onaydan_sonra_degistiyse_dokunulmaz()
    {
        _live.Tracks[1].Devices.Add(new("Utility"));
        var steps = await Good(A("move_device", """{"src_track_index":1,"src_device_index":1,"dst_track_index":1,"dst_device_index":0}"""));
        _live.Tracks[1].Devices.Reverse();
        Assert.NotEqual(ActionOutcome.Verified, Assert.Single(await Apply(steps)).Outcome);
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "move_device");
    }

    /// <summary>Kılavuzlar yalnız var olan ve Pilot'un çalıştırabildiği araçları anlatır; yoksa model olmayan bir aracı planlar.</summary>
    [Fact]
    public void Kontrol_kilavuzlari_yalniz_gercek_araclari_anlatir()
    {
        var guides = Skills.Guides.Where(g => g.Name.StartsWith("control-")).ToList();
        Assert.Equal(10, guides.Count);
        using var file = typeof(PilotBridge).Assembly.GetManifestResourceStream("bridge-tools.json")!;
        var bridge = JsonNode.Parse(file)!.AsArray().Select(t => (string)t!["name"]!);
        // Araç adları, alanlar ve alanların kabul ettiği seçenekler.
        var real = FakeLive.Schemas().Values.SelectMany(t => Regex.Matches(t.InputSchema.ToJsonString(), "\"([a-z_]+)\"").Select(m => m.Groups[1].Value).Append(t.Name)).Concat(bridge).ToHashSet();
        foreach (var g in guides)
            foreach (var w in Regex.Matches(g.Text, "[a-z]+(?:_[a-z]+)+").Select(m => m.Value).Distinct())
                Assert.True(real.Contains(w) || w is "user_library" or "audio_effects", $"{g.Name}: {w}");
        Assert.All(guides, g => { foreach (var closed in new[] { "batch_commands", "save_set", "record_section", "generate_", "apply_recipe" }) Assert.DoesNotContain(closed, g.Text); });
    }
}
