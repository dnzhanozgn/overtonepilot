using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

/// <summary>AbletonMCP araçlarıyla kurulan planlar: kanal, klip, cihaz, aranjman. Sahte Live üzerinde.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class ActionTests : IDisposable
{
    private readonly TempDir _d = new();
    private readonly FakeLive _live = new();
    private readonly LiveGateway _g;
    private readonly LockBook _locks = new();
    private readonly StopGate _stop = new();
    private readonly HandleBook _handles = new();
    private readonly ActionJournal _journal;
    private readonly ActionPlanner _planner;
    private readonly ActionRunner _runner;

    public ActionTests()
    {
        _g = new(_live);
        _journal = new(_d.File("actions.jsonl"));
        _planner = new(_g, _locks, _handles, new(_g));
        _runner = new(_g, _journal, _locks, _stop) { ProbeDelay = TimeSpan.Zero };
    }

    public void Dispose() => _d.Dispose();

    private static DraftAction A(string tool, string args) => new(tool, (JsonObject)JsonNode.Parse(args)!, "");

    private async Task<(IReadOnlyList<ActionStep> Steps, IReadOnlyList<StepIssue> Issues)> Plan(params DraftAction[] a) => await _planner.BuildAsync(a, await _g.GetSessionAsync(default), await _g.GetSnapshotAsync(default), default);

    private async Task<IReadOnlyList<ActionResult>> Apply(IReadOnlyList<ActionStep> steps, CancellationToken ct = default)
    {
        var s = await _g.GetSessionAsync(default);
        var n = await _g.GetSnapshotAsync(default);
        return await _runner.ApplyAsync("p", "Deneme", new(new(n.Scope, s.FilePath, s.SetName), [.. n.Tracks.Select(t => t.Id)]), steps, null, ct);
    }

    private static readonly DraftAction[] Arrangement =
    [
        A("create_track", """{"kind":"midi","name":"Pad"}"""),
        A("load_browser_item", """{"uri":"device:Drift","track_index":5}"""),
        A("write_clip_notation", """{"track_index":5,"clip_index":0,"notation":"1|1 C3","length":16}"""),
        A("duplicate_to_arrangement", """{"track_index":5,"clip_index":0,"destination_time":32}"""),
        A("duplicate_to_arrangement", """{"track_index":5,"clip_index":0,"destination_time":64}"""),
    ];

    private static readonly DraftAction[] Mastering =
    [
        A("load_browser_item", """{"uri":"device:Glue Compressor","track_type":"master"}"""),
        A("load_browser_item", """{"uri":"device:limiter","track_type":"master"}"""),
        A("set_device_parameter", """{"track_index":0,"track_type":"master","device_index":1,"values":{"Ceiling":"-1.00 dB"}}"""),
    ];

    [Fact]
    public async Task Aranjman_plani_yeni_kanali_kurar_yerlestirir_ve_butunuyle_geri_alinir()
    {
        var (steps, issues) = await Plan(Arrangement);
        Assert.Empty(issues);
        Assert.Empty(_live.Writes);
        Assert.All(steps, s => Assert.True(s.Reversible, s.Title));
        Assert.Contains("Pad", steps[2].Title);
        Assert.Contains("Drift", steps[1].Detail);
        var r = await Apply(steps);
        Assert.All(r, x => Assert.Equal(ActionOutcome.Verified, x.Outcome));
        Assert.Equal([("", 32, 48), ("", 64, 80)], _live.Tracks[5].Clips);
        var undo = await _runner.UndoAsync("p", default);
        Assert.All(undo, x => Assert.True(x.Restored, x.Message));
        Assert.Equal(5, undo.Count);
        Assert.Equal(5, _live.Tracks.Count);
        Assert.Single(_live.Writes, w => w.Tool == "delete_track");
    }

    [Fact]
    public async Task Mastering_zinciri_mastera_yuklenir_ayarlanir_ve_geri_alinir()
    {
        var (steps, issues) = await Plan(Mastering);
        Assert.Empty(issues);
        Assert.Contains("Master", steps[0].Title);
        Assert.Equal("Limiter", steps[2].DeviceName);
        Assert.Equal("Limiter, değerler: Ceiling: -1.00 dB", steps[2].Detail);
        Assert.All(await Apply(steps), x => Assert.Equal(ActionOutcome.Verified, x.Outcome));
        Assert.Equal(["Glue Compressor", "Limiter"], _live.Master.Devices.Select(d => d.Name));
        Assert.Equal(-1, _live.Master.Devices[1].Parameters[1].Value);
        Assert.All(await _runner.UndoAsync("p", default), x => Assert.True(x.Restored, x.Message));
        Assert.Empty(_live.Master.Devices);
    }

    [Fact]
    public async Task Yuklenen_cihaz_beklenen_sirada_degilse_ayari_yazilmaz()
    {
        var (steps, _) = await Plan(Mastering);
        _live.OnWrite = (tool, a) => { if (tool == "load_browser_item" && ((string)a["uri"]!).EndsWith("Limiter")) _live.Master.Devices.Insert(0, new("Utility")); return null; };
        var r = await Apply(steps);
        Assert.False(r[2].Ok);
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "set_device_parameter");
    }

    [Fact]
    public async Task Eklenen_kanal_sonradan_degistiyse_silinmez()
    {
        await Apply((await Plan(Arrangement)).Steps);
        _live.Tracks[5].Devices[0].Parameters[1].Value = -6;
        Assert.All(await _runner.UndoAsync("p", default), x => Assert.False(x.Restored));
        Assert.Equal(6, _live.Tracks.Count);
        Assert.DoesNotContain(_live.Writes, w => w.Tool.StartsWith("delete", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("batch_commands", """{"commands":[]}""")]
    [InlineData("history", """{"action":"undo"}""")]
    [InlineData("save_set", "{}")]
    [InlineData("record_section", "{}")]
    [InlineData("set_session_settings", """{"record_mode":true}""")]
    [InlineData("insert_device", """{"track_index":0,"device_name":"Limiter"}""")]
    [InlineData("move_device", """{"src_track_index":0,"src_device_index":0,"dst_track_index":1}""")]
    [InlineData("create_clip", """{"track_index":0,"clip_index":0,"audio_path":"C:\\x.wav"}""")]
    [InlineData("load_browser_item", """{"uri":"query:uydurma","track_index":0}""")]
    [InlineData("load_browser_item", """{"uri":"device:Yok","track_index":0}""")]
    [InlineData("delete_track", """{"track_index":9}""")]
    [InlineData("set_track_settings", """{"track_index":0,"pan":"sol"}""")]
    [InlineData("set_device_parameter", """{"track_index":0,"device_index":0,"parameter":"1 Gain A","value":40}""")]
    [InlineData("olmayan_arac", "{}")]
    public async Task Kapali_desteklenmeyen_veya_gecersiz_cagri_plana_girmez(string tool, string args)
    {
        var (steps, issues) = await Plan(A(tool, args));
        Assert.Empty(steps);
        Assert.DoesNotContain("[", Assert.Single(issues).Reason);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Kilitli_kanal_dizin_kaysa_da_korunur()
    {
        _locks.Set(_live.Id(_live.Tracks[1]), true);
        // Başa kanal eklenince kilitli Bass ikinci sıradan üçüncüye geçer.
        var (_, issues) = await Plan(A("create_track", """{"kind":"midi","index":0}"""), A("set_track_settings", """{"track_index":2,"mute":true}"""));
        Assert.Contains("Bass", Assert.Single(issues).Reason);
        // Onaydan sonra konan kilit de geçerlidir.
        var (steps, _) = await Plan(A("set_track_settings", """{"track_index":0,"mute":true}"""));
        _locks.Set(_live.Id(_live.Tracks[0]), true);
        Assert.Equal(ActionOutcome.Blocked, (await Apply(steps)).Single().Outcome);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Ustune_yazan_ve_silen_adim_onceden_soylenir()
    {
        _live.Tracks[1].Slots[0] = new("Bas", 8);
        var (steps, issues) = await Plan(A("duplicate_to_arrangement", """{"track_index":1,"clip_index":0,"destination_time":0}"""), A("delete_clip", """{"track_index":1,"clip_index":0}"""));
        Assert.Empty(issues);
        Assert.All(steps, s => Assert.False(s.Reversible));
        Assert.Contains("Bass A", steps[0].Warning);
    }

    [Fact]
    public async Task Onaydan_sonra_dolan_yuva_veya_aralik_ezilmez()
    {
        var (write, _) = await Plan(A("write_clip_notation", """{"track_index":0,"clip_index":3,"notation":"1|1 C3"}"""));
        _live.Tracks[0].Slots[3] = new("Kullanıcının klibi", 4);
        Assert.Equal(ActionOutcome.Stale, (await Apply(write)).Single().Outcome);
        var (place, _) = await Plan(A("duplicate_to_arrangement", """{"track_index":0,"clip_index":3,"destination_time":16}"""));
        _live.Tracks[0].Clips.Add(("Yeni", 16, 20));
        Assert.Equal(ActionOutcome.Stale, (await Apply(place)).Single().Outcome);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Mevcut_klibin_notalari_geri_gelir_araya_giren_deger_korunur()
    {
        _live.Tracks[0].Slots[0] = new("Eski", 4) { Notes = [new JsonObject { ["pitch"] = 60, ["start_time"] = 1.0, ["duration"] = 0.5, ["velocity"] = 90 }] };
        var (steps, _) = await Plan(A("write_clip_notation", """{"track_index":0,"clip_index":0,"notation":"1|1 C3"}"""), A("set_track_settings", """{"track_index":0,"pan":0.25}"""));
        Assert.Contains("Eski", steps[0].Warning);
        Assert.All(await Apply(steps), x => Assert.True(x.Ok, x.Message));
        _live.Tracks[0].Pan = -0.5;
        var undo = await _runner.UndoAsync("p", default);
        Assert.Equal([false, true], undo.Select(x => x.Restored));
        Assert.Equal(60, (int)_live.Tracks[0].Slots[0].Notes[0]!["pitch"]!);
        Assert.Equal(-0.5, _live.Tracks[0].Pan);
    }

    [Fact]
    public async Task Hata_zaman_asimi_ve_durdur_kalani_calistirmaz_ve_yinelemez()
    {
        var (steps, _) = await Plan(Arrangement);
        _live.OnWrite = (tool, _) => tool == "load_browser_item" ? new(true, () => new McpTimeoutException("süre doldu")) : null;
        var r = await Apply(steps);
        Assert.Equal([ActionOutcome.Verified, ActionOutcome.Unknown, ActionOutcome.NotRun, ActionOutcome.NotRun, ActionOutcome.NotRun], r.Select(x => x.Outcome));
        Assert.Single(_live.Writes, w => w.Tool == "load_browser_item");
        _stop.Stop();
        Assert.Equal(ActionOutcome.Stopped, (await Apply((await Plan(A("set_session_settings", """{"tempo":100}"""))).Steps)).Single().Outcome);
        Assert.Equal(120, _live.Tempo);
    }

    [Fact]
    public async Task Plan_surerken_kullanici_kanal_eklerse_durur()
    {
        var (steps, _) = await Plan(Arrangement);
        _live.OnWrite = (tool, _) => { if (tool == "load_browser_item") _live.Tracks.Insert(0, new(77, "Kullanıcı")); return null; };
        // Ekleme, yükleme çağrısıyla aynı ana denk gelir; sonraki adım artık başka kanalı gösterir.
        var r = await Apply(steps);
        Assert.Equal([ActionOutcome.Verified, ActionOutcome.Unknown, ActionOutcome.NotRun, ActionOutcome.NotRun, ActionOutcome.NotRun], r.Select(x => x.Outcome));
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "write_clip_notation");
    }

    [Fact]
    public async Task Kanal_eklenirken_kullanici_da_eklerse_geri_al_onun_kanalini_silmez()
    {
        var (steps, _) = await Plan(Arrangement);
        _live.OnWrite = (tool, _) => { if (tool == "create_track") _live.Tracks.Add(new(77, "Kullanıcı")); return null; };
        Assert.Equal(ActionOutcome.Unknown, (await Apply(steps))[0].Outcome);
        Assert.Empty(await _runner.UndoAsync("p", default));
        Assert.Contains(_live.Tracks, t => t.Name == "Kullanıcı");
    }

    [Theory]
    [InlineData("delete_track")]
    [InlineData("duplicate_track")]
    public async Task Grup_kanali_silinmez_ve_cogaltilmaz(string tool)
    {
        _live.Tracks[0].IsGroup = true;
        var (steps, issues) = await Plan(A(tool, """{"track_index":0}"""));
        Assert.Empty(steps);
        Assert.Contains("grup", Assert.Single(issues).Reason);
    }

    [Fact]
    public async Task Okuma_adresleri_gizler_yazan_araci_calistirmaz()
    {
        var reads = new LiveReads(_g, _handles, new(_g), _planner);
        var text = await reads.ReadAsync("search_browser", """{"query":"kit"}""", default);
        Assert.DoesNotContain("gizli", text);
        Assert.Contains("item:1", text);
        Assert.StartsWith("userfolder:", _handles.Resolve("item:1")!.Value.Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reads.ReadAsync("delete_track", """{"track_index":0}""", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reads.ReadAsync("inspect_als", """{"path":"C:\\baska.als"}""", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reads.ReadAsync("analyze_audio_file", """{"path":"file:1"}""", default));
        Assert.Contains("Limiter", await reads.DevicesAsync(default));
        Assert.Contains("HATA", await reads.CheckAsync([A("delete_track", """{"track_index":9}""")], default));
        var catalog = await reads.CatalogAsync([], default);
        Assert.Contains("move_device: KULLANILAMAZ", catalog);
        Assert.DoesNotContain("load_browser_item: KULLANILAMAZ", catalog);
        Assert.Empty(_live.Writes);
    }

    /// <summary>Sunucunun yazan her aracı ya tanımlıdır ya da gerekçesiyle kapalıdır; adı ve etiketi eksik kalmaz.</summary>
    [Fact]
    public async Task Sunucudaki_her_yazan_arac_ele_alinmistir()
    {
        var s = await _g.GetSessionAsync(default);
        foreach (var t in _live.Tools.Values.Where(t => !t.ReadOnly))
        {
            var why = ActionCatalog.Blocked(t.Name, [], s, _live.Tools);
            Assert.False(why?.Contains("tanımıyor") == true || why?.StartsWith('[') == true, t.Name);
            if (ActionCatalog.Names.Contains(t.Name)) Assert.True(Core.Localization.L.Has("action." + t.Name), t.Name);
        }
    }
}
