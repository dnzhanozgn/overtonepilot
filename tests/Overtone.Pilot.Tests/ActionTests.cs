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

    [Fact]
    public async Task Plan_kendi_kopya_kanalindaki_fazla_klibi_cikarabilir_ve_hepsi_geri_alinir()
    {
        var (steps, issues) = await Plan(A("duplicate_track", """{"track_index":1}"""), A("delete_arrangement_clip", """{"track_index":2,"arrangement_clip_index":1}"""));
        Assert.Empty(issues);
        Assert.True(steps[1].Reversible);
        Assert.Contains("Bass B", steps[1].Detail);
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
        Assert.Equal("Bass A", Assert.Single(_live.Tracks[2].Clips).Name);
        Assert.Equal(2, _live.Tracks[1].Clips.Count);
        // Kullanıcının kendi klibini silmek eskisi gibi geri alınamaz diye işaretlenir.
        Assert.False((await Plan(A("delete_arrangement_clip", """{"track_index":1,"arrangement_clip_index":1}"""))).Steps[0].Reversible);
        await _runner.UndoAsync("p", default);
        Assert.Equal(["Kick", "Bass", "Gitar", "Gitar", "Davul"], _live.Tracks.Select(t => t.Name));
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

    /// <summary>Kullanıcı planı bir dakikadan uzun okuyunca Live tarayıcıdaki adresi unutur; plan bu yüzden yarıda kalmamalı.</summary>
    [Fact]
    public async Task Onay_beklerken_unutulan_tarayici_adresi_yuklemeden_once_tazelenir()
    {
        var (steps, issues) = await Plan(Mastering);
        Assert.Empty(issues);
        _live.BrowserForgets = true;
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
        Assert.Equal(["Glue Compressor", "Limiter"], _live.Master.Devices.Select(d => d.Name));
        // Yükleme yine yalnız bir kez istenir.
        Assert.Equal(2, _live.Writes.Count(w => w.Tool == "load_browser_item"));
    }

    /// <summary>Live 11 cihazı adıyla ekletmez; plan reddedilmek yerine aynı cihazı zincirin sonuna tarayıcıdan yükler.</summary>
    [Fact]
    public async Task Live_11de_adiyla_istenen_cihaz_tarayicidan_yuklenir()
    {
        var (steps, issues) = await Plan(A("insert_device", """{"track_type":"master","device_name":"Glue Compressor"}"""), A("insert_device", """{"track_type":"master","device_name":"limiter","device_index":-1}"""),
            A("set_device_parameter", """{"track_type":"master","device_index":1,"values":{"Ceiling":"-1.00 dB"}}"""), A("insert_device", """{"track_index":0,"device_name":"Drift"}"""));
        Assert.Empty(issues);
        Assert.Equal("Limiter", steps[2].DeviceName);
        _live.BrowserForgets = true;
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
        Assert.Equal(["Glue Compressor", "Limiter"], _live.Master.Devices.Select(d => d.Name));
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "insert_device");
        Assert.Contains("12.3", Assert.Single((await Plan(A("insert_device", """{"track_index":0,"device_name":"Limiter","device_index":0}"""))).Issues).Reason);
    }

    [Theory]
    [InlineData("query:AudioFx#EQ%20&%20Filters:EQ%20Eight", "audio_effects/EQ & Filters")]
    [InlineData("query:AudioFx#EQ%20Eight", null)]
    [InlineData("userfolder:C%3A#a:b", null)]
    public void Tarayici_adresinden_klasor_bulunur(string uri, string? folder) => Assert.Equal(folder, HandleBook.FolderOf(uri));

    [Fact]
    public async Task Tazeleme_aramasi_olmazsa_yukleme_yine_denenir()
    {
        var (steps, _) = await Plan(Mastering);
        _live.Before = (tool, _) => { if (tool is "search_browser" or "browse_library") throw new McpTimeoutException("süre doldu"); };
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
    }

    /// <summary>Ses kanalına yüklenen dosya cihaz olmaz, bir yuvaya klip diye düşebilir ve geri alınamazdı.</summary>
    [Fact]
    public async Task Ses_dosyasi_ses_kanalina_cihaz_diye_yuklenmez_midi_kanalina_yuklenir()
    {
        var h = _handles.Give("item", "query:Samples#FileId_7", "Vurus.wav");
        foreach (var where in new[] { "\"track_index\":4", "\"track_type\":\"master\"" })
            Assert.Contains("Simpler", Assert.Single((await Plan(A("load_browser_item", $$"""{"uri":"{{h}}",{{where}}}"""))).Issues).Reason);
        Assert.Empty((await Plan(A("create_track", """{"kind":"midi","name":"Vurus"}"""), A("load_browser_item", $$"""{"uri":"{{h}}","track_index":5}"""))).Issues);
        _live.Tracks[4].Type = "midi";
        Assert.Empty((await Plan(A("load_browser_item", $$"""{"uri":"{{h}}","track_index":4}"""))).Issues);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Adiyla_eklenen_cihazin_ayari_cihaz_adiyla_gorunur_ve_denetlenir()
    {
        _live.LiveVersion = "12.4.6";
        DraftAction[] plan = [A("insert_device", """{"track_index":0,"device_name":"limiter"}"""), A("set_device_parameter", """{"track_index":0,"device_index":1,"values":{"Ceiling":"-1.00 dB"}}""")];
        var (steps, issues) = await Plan(plan);
        Assert.Empty(issues);
        Assert.Equal("limiter", steps[0].Detail);
        Assert.Equal("Limiter", steps[1].DeviceName);
        Assert.StartsWith("Limiter, ", steps[1].Detail);
        // Arada zincire başka cihaz girerse ayar onun üstüne yazılmaz.
        _live.OnWrite = (tool, _) => { if (tool == "insert_device") _live.Tracks[0].Devices.Insert(0, new("Utility")); return null; };
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "set_device_parameter");
        Assert.False((await Apply(steps))[1].Ok);
        Assert.DoesNotContain(_live.Writes, w => w.Tool == "set_device_parameter");
    }

    [Theory]
    [InlineData("query:AudioFx#EQ%20Eight", "audio_effects"), InlineData("query:Synths#Drift", "instruments"), InlineData("query:Samples#FileId_7", "samples"), InlineData("userfolder:C%3A#Kit.adg", null)]
    public void Adresten_tarayici_klasoru_bulunur(string uri, string? root) => Assert.Equal(root, HandleBook.RootOf(uri));

    private static readonly DraftAction[] Clip =
    [
        A("write_clip_notation", """{"track_index":0,"clip_index":0,"notation":"1|1 C3","length":16}"""),
        A("duplicate_to_arrangement", """{"track_index":0,"clip_index":0,"destination_time":32}"""),
        A("duplicate_to_arrangement", """{"track_index":0,"clip_index":0,"destination_time":64}"""),
    ];

    [Theory, InlineData(false), InlineData(true)]
    public async Task Imlec_eski_yerine_doner_ama_kullanici_tasidiysa_kalir(bool moved)
    {
        _live.SongTime = 5;
        var (steps, _) = await Plan(Clip);
        Assert.Contains("imleci", steps[1].Detail);
        Assert.All(await Apply(steps), x => Assert.True(x.Ok, x.Message));
        Assert.Equal(64, _live.SongTime);
        if (moved) _live.SongTime = 12;
        Assert.All(await _runner.UndoAsync("p", default), x => Assert.True(x.Restored, x.Message));
        Assert.Equal(moved ? 12 : 5, _live.SongTime);
    }

    [Fact]
    public async Task Imlec_kanalla_birlikte_giden_kliplerde_de_eski_yerine_doner()
    {
        _live.SongTime = 5;
        await Apply((await Plan(Arrangement)).Steps);
        Assert.All(await _runner.UndoAsync("p", default), x => Assert.True(x.Restored, x.Message));
        Assert.Equal(5, _live.SongTime);
    }

    [Fact]
    public async Task Sonradan_velocity_verilen_klip_geri_almada_silinmez()
    {
        await Apply((await Plan(Clip[0])).Steps);
        _live.Tracks[0].Slots[0].Notes[0]!["velocity"] = 64;
        Assert.False(Assert.Single(await _runner.UndoAsync("p", default)).Restored);
        Assert.True(_live.Tracks[0].Slots.ContainsKey(0));
    }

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

    /// <summary>Master'ın kanal numarası yoktur; model yazmasa da plan kurulur ve cihazlar master'a girer.</summary>
    [Fact]
    public async Task Mastera_kanal_numarasi_yazilmadan_cihaz_eklenir_ayarlanir_ve_okunur()
    {
        _live.LiveVersion = "12.4.17";
        var (steps, issues) = await Plan(
            A("insert_device", """{"device_name":"Glue Compressor","track_type":"master"}"""),
            A("insert_device", """{"device_name":"Limiter","track_type":"master"}"""),
            A("set_device_parameter", """{"track_type":"master","device_index":1,"values":{"Ceiling":"-1.00 dB"}}"""));
        Assert.Empty(issues);
        Assert.Contains("Master", steps[0].Title);
        var first = _live.Tracks[0].Devices.Count;
        Assert.All(await Apply(steps), x => Assert.Equal(ActionOutcome.Verified, x.Outcome));
        Assert.Equal(["Glue Compressor", "Limiter"], _live.Master.Devices.Select(d => d.Name));
        Assert.Equal(first, _live.Tracks[0].Devices.Count);
        Assert.Contains("Ceiling", await new LiveReads(_g, _handles, new(_g)).ReadAsync("get_device_parameters", """{"track_type":"master","device_index":1}""", default));
        Assert.All(await _runner.UndoAsync("p", default), x => Assert.True(x.Restored, x.Message));
        Assert.Empty(_live.Master.Devices);
    }

    [Fact]
    public async Task Normal_kanalda_kanal_numarasi_eksikse_plan_reddedilir()
    {
        _live.LiveVersion = "12.4.17";
        Assert.Contains("track_index", Assert.Single((await Plan(A("insert_device", """{"device_name":"Limiter"}"""))).Issues).Reason);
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
    [InlineData("insert_device", """{"track_index":0,"device_name":"Limiter","device_index":0}""")]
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

    /// <summary>Live 11 locator adını yazdırmaz; bu yüzden aranjman yarıda kalmamalı.</summary>
    [Fact]
    public async Task Locator_adi_live11de_yazilmaz_reddedilse_de_plan_surer()
    {
        var (steps, issues) = await Plan(A("create_locator", """{"time":0,"name":"Intro"}"""), A("create_locator", """{"time":16}"""), A("set_track_settings", """{"track_index":0,"pan":0.25}"""));
        Assert.Empty(issues);
        Assert.Null(steps[0].Arguments["name"]);
        Assert.Contains("Intro", steps[0].Detail);
        _live.OnWrite = (tool, a) => tool == "create_locator" && (double)a["time"]! == 16 ? new(false, () => null, new("AbletonCommandError", "can't set attribute", MayHaveApplied: false)) : null;
        Assert.Equal([ActionOutcome.Verified, ActionOutcome.NotApplied, ActionOutcome.Verified], (await Apply(steps)).Select(x => x.Outcome));
        Assert.Equal(0.25, _live.Tracks[0].Pan);

        _live.LiveVersion = "12.3";
        Assert.Equal("Intro", (string?)(await Plan(A("create_locator", """{"time":0,"name":"Intro"}"""))).Steps.Single().Arguments["name"]);
    }

    [Fact]
    public async Task Arrangement_klibi_adiyla_gosterilir_yeri_degistiyse_silinmez()
    {
        var (steps, issues) = await Plan(A("delete_arrangement_clip", """{"track_index":1,"arrangement_clip_index":1}"""), A("delete_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0}"""));
        Assert.Empty(issues);
        Assert.Contains("Bass B", steps[0].Detail);
        Assert.Contains("Bass A", steps[1].Detail);
        Assert.All(await Apply(steps), x => Assert.Equal(ActionOutcome.Verified, x.Outcome));
        Assert.Empty(_live.Tracks[1].Clips);

        _live.Tracks[1].Clips = [("Bass A", 0, 32)];
        (steps, _) = await Plan(A("delete_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0}"""));
        _live.Tracks[1].Clips.Insert(0, ("Kullanıcının klibi", 0, 8));
        Assert.Equal(ActionOutcome.Stale, (await Apply(steps)).Single().Outcome);
        Assert.Equal(2, _live.Tracks[1].Clips.Count);
        Assert.Single((await Plan(A("delete_arrangement_clip", """{"track_index":1,"arrangement_clip_index":7}"""))).Issues);
    }

    [Fact]
    public async Task Once_silinen_yere_yerlestirmek_ustune_yazma_sayilmaz()
    {
        _live.Tracks[1].Slots[0] = new("Bas", 8);
        var (steps, _) = await Plan(A("delete_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0}"""), A("duplicate_to_arrangement", """{"track_index":1,"clip_index":0,"destination_time":0}"""), A("transport", """{"action":"seek","time":0}"""));
        Assert.Null(steps[1].Warning);
        Assert.True(steps[1].Reversible);
        Assert.All(await Apply(steps), x => Assert.Equal(ActionOutcome.Verified, x.Outcome));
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
        var reads = new LiveReads(_g, _handles, new(_g));
        var text = await reads.ReadAsync("search_browser", """{"query":"kit"}""", default);
        Assert.DoesNotContain("gizli", text);
        Assert.Contains("item:1", text);
        Assert.StartsWith("userfolder:", _handles.Resolve("item:1")!.Value.Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reads.ReadAsync("delete_track", """{"track_index":0}""", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reads.ReadAsync("inspect_als", """{"path":"C:\\baska.als"}""", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reads.ReadAsync("analyze_audio_file", """{"path":"file:1"}""", default));
        Assert.Contains("Limiter", await reads.DevicesAsync(default));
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
