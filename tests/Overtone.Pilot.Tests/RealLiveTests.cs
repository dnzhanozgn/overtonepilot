using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

/// <summary>Kurulu sunucu ve açık Live ile salt okunur denetim. Yalnız OVERTONE_LIVE=1 iken çalışır; yazma ve kayıt içermez.</summary>
[Trait("Kategori", "GercekLive")]
public sealed class RealLiveTests(ITestOutputHelper output)
{


    [LiveFact]
    public async Task Kurulu_sunucu_acik_seti_okur()
    {
        var script = LiveInstallation.InspectRemoteScript();
        output.WriteLine($"Remote Script: bulundu={script.Found} sürüm={script.Version} protokol={script.Protocol}");
        Assert.Equal((LiveInstallation.ExpectedVersion, LiveInstallation.ExpectedProtocol), (script.Version, script.Protocol ?? 0));

        await using var c = new LiveConnection(async (p, ct) => await McpProcessHost.StartAsync(p, new PilotLog(null), ct), () => LiveInstallation.FindServer(null), new PilotLog(null));
        Assert.True(await c.RefreshAsync(default), c.Status.ToString());
        output.WriteLine(c.Status.ToString());
        var s = c.Session!;
        var n = c.Snapshot!;
        output.WriteLine($"{s.SetName} {s.Tempo} BPM {s.Numerator}/{s.Denominator} loop {s.LoopStart}+{s.LoopLength} locator {s.Locators.Count}");
        foreach (var t in n.Tracks) output.WriteLine($"{t.Index} {t.Id} {n.DisplayName(t)} {t.Type} arm={t.Armed} session={t.SessionClips} [{string.Join(", ", t.Devices)}]");
        foreach (var f in c.Features) output.WriteLine($"{f.Feature}: {f.Enabled} {f.Reason}");
        Assert.True(s.LiveVersion.StartsWith("11.") || s.LiveVersion.StartsWith("12."), s.LiveVersion);
        Assert.NotEmpty(n.Tracks);
        Assert.True(c.Features.Single(f => f.Feature == Feature.InsertDevice).Enabled);

        var clips = 0;
        foreach (var t in n.Tracks.Take(6))
        {
            var d = await c.Gateway!.GetTrackAsync(t.Index, default);
            var a = await c.Gateway.GetArrangementAsync(t.Index, default);
            clips += a.Count;
            output.WriteLine($"{t.Index} fader={d.Volume:R} pan={d.Pan:R} arrangement={a.Count} kayıtlı otomasyon={(s.FilePath is null ? null : await c.Gateway.GetSavedAutomationLanesAsync(s.FilePath, t.Index, d.Name, default))}");
            if (d.Devices.Count > 0)
            {
                var p = await c.Gateway.GetDeviceParametersAsync(t.Index, 0, null, default);
                output.WriteLine($"   {p.Device}: {p.Parameters.Count} parametre, ilki {p.Parameters[0]}");
            }
        }
        // Açık set boş olabilir; klip sayısı rapora yazılır, koşul değildir.
        output.WriteLine($"Arrangement klibi toplamı: {clips}");
        var plan = await new RecordingService(c.Gateway!).PrepareAsync(Section.FromLoop(s), c.Features, default);
        output.WriteLine("Kayıt engelleri: " + string.Join(" | ", plan.Blockers));
    }

    /// <summary>Köprü Live'da seçiliyse Pilot onu tanır ve AbletonMCP ile aynı klipleri okur. Yazmaz.</summary>
    [LiveFact]
    public async Task Kopru_acik_seti_okur()
    {
        await using var c = new LiveConnection(async (p, ct) => new BridgedHost(await McpProcessHost.StartAsync(p, new PilotLog(null), ct), new PilotBridge(PilotBridge.DefaultStateFile)), () => LiveInstallation.FindServer(null), new PilotLog(null));
        Assert.True(await c.RefreshAsync(default), c.Status.ToString());
        if (!File.Exists(PilotBridge.DefaultStateFile)) { output.WriteLine("Köprü Live'da seçili değil, denenmedi."); return; }
        Assert.Contains(PilotBridge.Capability, c.Session!.Capabilities);
        var g = c.Gateway!;
        output.WriteLine($"Live {c.Session.LiveVersion}: " + string.Join(", ", PilotBridge.Definitions.Keys.Where(g.Tools.ContainsKey)));
        foreach (var t in c.Snapshot!.Tracks)
        {
            async Task<JsonObject> Read() => await g.ReadRawAsync("read_clips", new() { ["track_index"] = t.Index }, default);
            var (one, two) = (await Read(), await Read());
            Assert.Equal((string?)one["digest"], (string?)two["digest"]);
            var clips = (JsonArray)one["clips"]!;
            Assert.Equal((await g.GetArrangementAsync(t.Index, default)).Count, clips.Count);
            output.WriteLine($"{t.Index} {t.Type} {clips.Count} klip");
        }
        output.WriteLine("locator: " + ((JsonArray)(await g.ReadRawAsync("read_clips", [], default))["locators"]!).Count);
    }

    /// <summary>Planlar gerçek sunucunun şemaları, tarayıcısı ve açık setiyle denetlenir; hiçbiri uygulanmaz.</summary>
    [LiveFact]
    public async Task Aranje_ve_mastering_planlari_acik_sette_yalniz_denetlenir()
    {
        await using var c = new LiveConnection(async (p, ct) => await McpProcessHost.StartAsync(p, new PilotLog(null), ct), () => LiveInstallation.FindServer(null), new PilotLog(null));
        Assert.True(await c.RefreshAsync(default), c.Status.ToString());
        var g = c.Gateway!;
        var devices = new DeviceCatalog(g);
        var planner = new ActionPlanner(g, new LockBook(), new HandleBook(), devices);
        var reads = new LiveReads(g, new HandleBook(), devices);
        var before = await g.GetSnapshotAsync(default);

        foreach (var name in new[] { "EQ Eight", "Glue Compressor", "Limiter", "Utility", "Drift", "Drum Rack", "Compressor", "Reverb" })
            Assert.True((await devices.GetAsync(default)).ContainsKey(name), name);
        output.WriteLine($"{(await devices.GetAsync(default)).Count} yerleşik cihaz");

        static DraftAction A(string tool, string args) => new(tool, (JsonObject)JsonNode.Parse(args)!, "");
        var at = before.Tracks.Count;
        foreach (var plan in new DraftAction[][]
        {
            [
                A("load_browser_item", """{"uri":"device:EQ Eight","track_type":"master"}"""),
                A("load_browser_item", """{"uri":"device:Glue Compressor","track_type":"master"}"""),
                A("load_browser_item", """{"uri":"device:Limiter","track_type":"master"}"""),
            ],
            [
                A("insert_device", """{"device_name":"EQ Eight","track_type":"master"}"""),
                A("insert_device", """{"device_name":"Glue Compressor","track_type":"master"}"""),
                A("insert_device", """{"device_name":"Limiter","track_type":"master"}"""),
            ],
            [
                A("create_track", """{"kind":"audio","name":"Deneme"}"""),
                A("load_browser_item", $$"""{"uri":"device:EQ Eight","track_index":{{at}}}"""),
                A("set_device_parameter", $$"""{"track_index":{{at}},"device_index":0,"values":{"1 Filter On A":1,"1 Frequency A":"150 Hz"} }"""),
            ],
            [
                A("create_track", """{"kind":"midi","name":"Pad"}"""),
                A("load_browser_item", $$"""{"uri":"device:Drift","track_index":{{at}}}"""),
                A("write_clip_notation", $$"""{"track_index":{{at}},"clip_index":0,"notation":"1|1 C3","length":16}"""),
                A("duplicate_to_arrangement", $$"""{"track_index":{{at}},"clip_index":0,"destination_time":32}"""),
                A("set_track_settings", """{"track_index":0,"mute":true}"""),
                A("set_session_settings", """{"tempo":124}"""),
            ],
        })
        {
            var (steps, issues) = await planner.BuildAsync(plan, await g.GetSessionAsync(default), before, default);
            foreach (var x in steps) output.WriteLine($"{x.Title}: {x.Detail}");
            Assert.Empty(issues);
        }
        // Ses dosyası: ses kanalında reddedilir, yeni MIDI kanalında kabul edilir.
        var handles = new HandleBook();
        var samples = new ActionPlanner(g, new LockBook(), handles, devices);
        var (uri, name2) = RealWriteTests.FirstSample(handles.Mask(await g.ReadRawAsync("search_browser", new() { ["query"] = "kick", ["category"] = "samples", ["max_results"] = 50 }, default)));
        output.WriteLine($"örnek: {name2}");
        if (before.Tracks.FirstOrDefault(t => t.Type == "audio") is { } audio)
            Assert.Single((await samples.BuildAsync([A("load_browser_item", new JsonObject { ["uri"] = uri, ["track_index"] = audio.Index }.ToJsonString())], await g.GetSessionAsync(default), before, default)).Issues);
        Assert.Empty((await samples.BuildAsync([A("create_track", """{"kind":"midi","name":"Deneme"}"""), A("load_browser_item", new JsonObject { ["uri"] = uri, ["track_index"] = at }.ToJsonString())], await g.GetSessionAsync(default), before, default)).Issues);

        var live11 = (await g.GetSessionAsync(default)).LiveVersion.StartsWith("11.");
        if (live11) Assert.Single((await planner.BuildAsync([A("move_device", "{}")], await g.GetSessionAsync(default), before, default)).Issues);

        // İletiden önce gidenler: ne kadar sürüyor, ne kadar yer tutuyor?
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var reference = await reads.ReferenceAsync(default);
        output.WriteLine($"araç listesi {reference.Length} karakter, {clock.ElapsedMilliseconds} ms");
        if (live11) Assert.Contains("move_device: KULLANILAMAZ", reference);
        clock.Restart();
        var clips = new Dictionary<string, IReadOnlyList<ArrangementClip>>();
        foreach (var t in before.Tracks) clips[t.Id] = await g.GetArrangementAsync(t.Index, default);
        output.WriteLine($"{before.Tracks.Count} kanalın {clips.Values.Sum(x => x.Count)} klibi {clock.ElapsedMilliseconds} ms");
        var session = await g.GetSessionAsync(default);
        output.WriteLine(string.Join("\n", clips.Values.Select(x => PayloadBuilder.Clips(x, session.BeatsPerBar))));

        clock.Restart();
        var music = await reads.MusicAsync(before, session.BeatsPerBar, default);
        output.WriteLine($"notalar {music.Length} karakter, {clock.ElapsedMilliseconds} ms\n{music}");

        var after = await g.GetSnapshotAsync(default);
        Assert.Equal(before.Tracks.Select(t => t.Id), after.Tracks.Select(t => t.Id));
        Assert.Equal(c.Session!.Tempo, (await g.GetSessionAsync(default)).Tempo);
    }
}
