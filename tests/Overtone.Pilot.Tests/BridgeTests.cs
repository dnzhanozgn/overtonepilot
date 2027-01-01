using System.Diagnostics;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

/// <summary>Köprünün Python tarafını çalıştırabilmek için bir Python gerekir; yoksa bu testler atlanır.</summary>
public sealed class PythonFactAttribute : FactAttribute
{
    public static string? Python { get; } = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ableton-mcp", "venv", "Scripts", "python.exe") }
        .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(p => p.Length > 0 && !p.Contains("WindowsApps")).Select(p => Path.Combine(p, "python.exe"))).FirstOrDefault(File.Exists);
    public PythonFactAttribute() { if (Python is null) Skip = "Python bulunamadı."; }
}

/// <summary>Pilot'un köprüsü uçtan uca: plan, onay, soket, köprünün gerçek kodu ve sahte Live. Gerçek Live'a dokunmaz.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class BridgeTests : IDisposable
{
    /// <summary>AbletonMCP'nin yerine geçen sahte sunucu; Arrangement'ı köprünün gördüğü setten okur.</summary>
    private sealed class Paired(FakeLive live, PilotBridge bridge) : IToolClient
    {
        public ServerIdentity? Server => live.Server;
        public IReadOnlyDictionary<string, ToolDefinition> Tools => live.Tools;
        public async Task<ToolResult> CallAsync(string tool, JsonObject a, TimeSpan timeout, CancellationToken ct) =>
            tool == "get_arrangement_clips" ? await bridge.CallAsync("read_clips", new() { ["track_index"] = a["track_index"]!.DeepClone() }, timeout, ct) : await live.CallAsync(tool, a, timeout, ct);
    }

    private readonly TempDir _d = new();
    private readonly LockBook _locks = new();
    private readonly FakeLive _live = new() { LiveVersion = "12.4.17", Tracks = [new(1, "Davul"), new(2, "Gitar"), new(3, "Bas") { Type = "midi" }], Locators = [("Giriş", 0), ("Kapanış", 160)] };
    private readonly PilotBridge _bridge;
    private readonly LiveGateway _g;
    private readonly ActionPlanner _planner;
    private readonly ActionRunner _runner;
    private Process? _python;

    public BridgeTests()
    {
        _bridge = new(_d.File("bridge.json"));
        _g = new(new BridgedClient(new Paired(_live, _bridge), _bridge));
        _planner = new(_g, _locks, new(), new(_g));
        _runner = new(_g, new(_d.File("actions.jsonl")), _locks, new()) { ProbeDelay = TimeSpan.Zero };
    }

    public void Dispose()
    {
        _bridge.DisposeAsync().AsTask().Wait();
        if (_python is { } p) { p.StandardInput.Close(); if (!p.WaitForExit(3000)) p.Kill(); p.Dispose(); }
        _d.Dispose();
    }

    private void Start(string version = "12")
    {
        if (version == "11") _live.LiveVersion = "11.3.43";
        var i = new ProcessStartInfo(PythonFactAttribute.Python!) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-B", Path.Combine(FakeLive.SourceDir(), "..", "bridge", "fake_live.py"), _d.File("bridge.json"), version }) i.ArgumentList.Add(a);
        _python = Process.Start(i)!;
        Assert.Equal("ready", _python.StandardOutput.ReadLine());
    }

    private static DraftAction A(string tool, string args) => new(tool, (JsonObject)JsonNode.Parse(args)!, "");
    private async Task<(IReadOnlyList<ActionStep> Steps, IReadOnlyList<StepIssue> Issues)> Plan(params DraftAction[] a) => await _planner.BuildAsync(a, await _g.GetSessionAsync(default), await _g.GetSnapshotAsync(default), default);

    private async Task<IReadOnlyList<ActionResult>> Apply(IReadOnlyList<ActionStep> steps)
    {
        var s = await _g.GetSessionAsync(default);
        var n = await _g.GetSnapshotAsync(default);
        return await _runner.ApplyAsync("p", "Deneme", new(new(n.Scope, s.FilePath, s.SetName), [.. n.Tracks.Select(t => t.Id)]), steps, null, default);
    }

    private async Task<string> Line(int track) => string.Join(" ", (await _g.GetArrangementAsync(track, default)).Select(c => $"{c.Start:0}-{c.End:0}"));
    private async Task<JsonObject> Clip(int track, int index) => (JsonObject)(await _g.ReadRawAsync("read_clips", new() { ["track_index"] = track, ["arrangement_clip_index"] = index }, default))["clip"]!;
    private async Task Direct(string tool, string args) => Assert.False((await _bridge.CallAsync(tool, (JsonObject)JsonNode.Parse(args)!, TimeSpan.FromSeconds(5), default)).IsError);

    [PythonFact]
    public async Task Gitar_klibi_warp_ve_transpozesiyle_cogalir_ve_geri_alinir()
    {
        Start();
        var (steps, issues) = await Plan(A("copy_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"destination_time":32,"count":3,"every":16}"""));
        Assert.Empty(issues);
        Assert.True(steps[0].Reversible);
        Assert.Contains("Gitar", steps[0].Detail);
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
        Assert.Equal("16-24 32-40 48-56 64-72", await Line(1));
        var copy = await Clip(1, 3);
        Assert.Equal((11, 13), ((int)copy["pitch_coarse"]!, copy["warp_markers"]!.AsArray().Count));
        Assert.All(await _runner.UndoAsync("p", default), r => Assert.True(r.Restored, r.Message));
        Assert.Equal("16-24", await Line(1));
    }

    [PythonFact]
    public async Task Bir_planda_kopya_tasima_ve_susturma_dizinleri_onceden_hesaplanir()
    {
        Start();
        var (steps, issues) = await Plan(
            A("copy_arrangement_clip", """{"track_index":0,"arrangement_clip_index":0,"destination_time":32,"count":2}"""),
            A("move_arrangement_clip", """{"track_index":0,"arrangement_clip_index":0,"destination_time":64}"""),
            A("set_arrangement_clip", """{"track_index":0,"arrangement_clip_index":3,"muted":true,"gain":0.3}"""),
            A("edit_locator", """{"op":"rename","time":0,"name":"Intro"}"""),
            A("edit_locator", """{"op":"delete","time":160}"""));
        Assert.Empty(issues);
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
        Assert.Equal("8-16 32-40 40-48 64-72", await Line(0));
        Assert.True((bool)(await Clip(0, 3))["muted"]!);
        Assert.Equal(["Intro"], (await _g.ReadRawAsync("read_clips", [], default))["locators"]!.AsArray().Select(l => (string)l!["name"]!));
        Assert.All(await _runner.UndoAsync("p", default), r => Assert.True(r.Restored, r.Message));
        Assert.Equal("0-8 8-16", await Line(0));
        Assert.Equal(["Giriş", "Kapanış"], (await _g.ReadRawAsync("read_clips", [], default))["locators"]!.AsArray().Select(l => (string)l!["name"]!));
    }

    [PythonFact]
    public async Task Onaydan_sonra_oynanan_klibe_yazilmaz_ve_sonradan_degisen_geri_alinmaz()
    {
        Start();
        var (steps, _) = await Plan(A("set_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"gain":0.7}"""));
        Assert.Contains("→", steps[0].Detail);
        await Direct("set_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"gain":0.5}""");
        Assert.False((await Apply(steps))[0].Ok);
        Assert.Equal(0.5, (double)(await Clip(1, 0))["gain"]!);

        (steps, _) = await Plan(A("copy_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"destination_time":32}"""));
        await Direct("move_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"destination_time":20}""");
        Assert.False((await Apply(steps))[0].Ok);
        Assert.Equal("20-28", await Line(1));

        (steps, _) = await Plan(A("copy_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"destination_time":32}"""));
        Assert.True((await Apply(steps))[0].Ok);
        await Direct("set_arrangement_clip", """{"track_index":1,"arrangement_clip_index":1,"name":"Benim"}""");
        Assert.False((await _runner.UndoAsync("p", default))[^1].Restored);
        Assert.Equal("20-28 32-40", await Line(1));
    }

    [PythonFact]
    public async Task Ustune_yazma_soylenir_ve_kendi_ustune_kopya_reddedilir()
    {
        Start();
        var (steps, issues) = await Plan(A("copy_arrangement_clip", """{"track_index":0,"arrangement_clip_index":0,"destination_time":8}"""));
        Assert.Empty(issues);
        Assert.False(steps[0].Reversible);
        Assert.Contains("Loop", steps[0].Warning);
        Assert.Single((await Plan(A("copy_arrangement_clip", """{"track_index":0,"arrangement_clip_index":0,"destination_time":4}"""))).Issues);
        Assert.Single((await Plan(A("copy_arrangement_clip", """{"track_index":0,"arrangement_clip_index":9,"destination_time":64}"""))).Issues);
        Assert.Single((await Plan(A("set_arrangement_clip", """{"track_index":2,"arrangement_clip_index":0,"gain":0.5}"""))).Issues);
        _locks.Set(_live.Id(_live.Tracks[0]), true);
        Assert.Single((await Plan(A("copy_arrangement_clip", """{"track_index":0,"arrangement_clip_index":0,"destination_time":64}"""))).Issues);
        // Model, uygulamanın doldurduğu alanları yazamaz ve geri almanın aracını çağıramaz.
        (steps, _) = await Plan(A("copy_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"destination_time":64,"overwrite":true,"expected_start":3}"""));
        Assert.Null(steps[0].Arguments["overwrite"]);
        Assert.Equal(16, LiveGateway.D(steps[0].Arguments["expected_start"]));
        Assert.Single((await Plan(A("remove_arrangement_clips", """{"track_index":1,"ranges":[[16,24]]}"""))).Issues);
    }

    [PythonFact]
    public async Task Warp_ve_midi_notalari_duzenlenir_ve_geri_alinir()
    {
        Start();
        var (steps, issues) = await Plan(
            A("edit_warp_markers", """{"track_index":0,"arrangement_clip_index":0,"edits":[{"op":"add","beat_time":2},{"op":"move","beat_time":2,"distance":0.25}]}"""),
            A("write_arrangement_notes", """{"track_index":2,"arrangement_clip_index":0,"notes":[{"pitch":40,"start_time":0,"duration":1}],"replace":true}"""),
            A("create_arrangement_clip", """{"track_index":2,"start_time":8,"length":4,"notes":[{"pitch":36,"start_time":0,"duration":1}]}"""));
        Assert.Empty(issues);
        Assert.All(await Apply(steps), r => Assert.True(r.Ok, r.Message));
        Assert.Equal(3, (await Clip(0, 0))["warp_markers"]!.AsArray().Count);
        Assert.Equal(40, (int)(await Clip(2, 0))["notes"]![0]!["pitch"]!);
        Assert.All(await _runner.UndoAsync("p", default), r => Assert.True(r.Restored, r.Message));
        Assert.Equal(2, (await Clip(0, 0))["warp_markers"]!.AsArray().Count);
        Assert.Equal(36, (int)(await Clip(2, 0))["notes"]![0]!["pitch"]!);
        Assert.Equal("0-8", await Line(2));
    }

    [PythonFact]
    public async Task Live_11_kopyalar_ama_locator_adlandirmaz()
    {
        Start("11");
        Assert.Contains(PilotBridge.Capability, (await _g.GetSessionAsync(default)).Capabilities);
        Assert.Empty((await Plan(A("copy_arrangement_clip", """{"track_index":1,"arrangement_clip_index":0,"destination_time":32}"""))).Issues);
        Assert.Single((await Plan(A("edit_locator", """{"op":"rename","time":0,"name":"X"}"""))).Issues);
        Assert.Contains("Live 12", (await Plan(A("create_arrangement_clip", """{"track_index":2,"start_time":8,"length":4}"""))).Issues[0].Reason);
    }

    [PythonFact]
    public async Task Baska_live_acikken_kopru_kullanilmaz_ve_kopunca_araclar_kalkar()
    {
        Start();
        _live.LiveVersion = "11.3.43";
        Assert.DoesNotContain(PilotBridge.Capability, (await _g.GetSessionAsync(default)).Capabilities);
        _live.LiveVersion = "12.4.17";
        Assert.Contains(PilotBridge.Capability, (await _g.GetSessionAsync(default)).Capabilities);
        Assert.Contains("copy_arrangement_clip", _g.Tools.Keys);
        _python!.StandardInput.Close();
        Assert.True(_python.WaitForExit(3000));
        Assert.False(File.Exists(_d.File("bridge.json")));
        Assert.DoesNotContain(PilotBridge.Capability, (await _g.GetSessionAsync(default)).Capabilities);
        Assert.DoesNotContain("copy_arrangement_clip", _g.Tools.Keys);
    }

    [Fact]
    public async Task Kopru_yokken_pilot_eskisi_gibi_calisir_ve_nedenini_soyler()
    {
        Assert.Equal(_live.Tools.Count, _g.Tools.Count);
        var client = new BridgedClient(_live, _bridge);
        var g = new LiveGateway(client);
        var s = await g.GetSessionAsync(default);
        Assert.DoesNotContain(PilotBridge.Capability, s.Capabilities);
        Assert.Contains("köprü", ActionCatalog.Blocked("copy_arrangement_clip", null, s, g.Tools));
        await Assert.ThrowsAsync<ToolUnavailableException>(() => client.CallAsync("read_clips", [], TimeSpan.FromSeconds(1), default));
    }

    [Theory, InlineData("11.3.43", false), InlineData("12.4.16", true), InlineData("12.4.17", false), InlineData("12.4.17", true)]
    public async Task Sifirinci_vurusa_otomasyon_surume_degil_yetenege_bakar(string version, bool capable)
    {
        _live.LiveVersion = version;
        if (capable) _live.Capabilities.Add("automation_zero_boundary");
        var g = new LiveGateway(_live);
        var a = (JsonObject)JsonNode.Parse("""{"track_index":0,"points":[{"time":0,"value":1}]}""")!;
        Assert.Equal(capable, ActionCatalog.Blocked("write_automation", a, await g.GetSessionAsync(default), g.Tools) is null);
    }

    [Fact]
    public void Kullanicinin_kliplerini_cogaltmak_yeni_malzeme_sayilmaz()
    {
        foreach (var t in new[] { "copy_arrangement_clip", "move_arrangement_clip", "set_arrangement_clip", "edit_warp_markers" }) Assert.False(OwnMaterial.Adds(A(t, "{}")));
        foreach (var t in new[] { "write_arrangement_notes", "create_arrangement_clip" }) Assert.True(OwnMaterial.Adds(A(t, "{}")));
    }

    [Fact]
    public void Kurulum_yalniz_kendi_klasorune_yazar()
    {
        Assert.Throws<DirectoryNotFoundException>(() => BridgeFiles.Install(_d.Root));
        var scripts = Path.Combine(_d.Root, "Ableton", "User Library", "Remote Scripts");
        Directory.CreateDirectory(Path.Combine(scripts, "AbletonMCP"));
        File.WriteAllText(Path.Combine(scripts, "AbletonMCP", "__init__.py"), "x");
        Assert.Null(BridgeFiles.Installed(_d.Root));
        BridgeFiles.Install(_d.Root);
        Assert.True(BridgeFiles.Installed(_d.Root));
        Assert.Equal("x", File.ReadAllText(Path.Combine(scripts, "AbletonMCP", "__init__.py")));
        var own = Assert.Single(BridgeFiles.Folders(_d.Root));
        Assert.Equal(["LICENSE-AbletonMCP.txt", "__init__.py", "ableton_mcp.py", "core.py", "tenant.py"], Directory.GetFiles(own).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        File.AppendAllText(Path.Combine(own, "core.py"), "#");
        Assert.False(BridgeFiles.Installed(_d.Root));
        // Yenilenirken yalnız değişen dosya yazılır; Live'ın yeniden açılması gerekip gerekmediği buna bakar.
        var old = DateTime.UtcNow.AddDays(-1);
        foreach (var f in Directory.GetFiles(own)) File.SetLastWriteTimeUtc(f, old);
        BridgeFiles.Install(_d.Root);
        Assert.Equal(["core.py"], Directory.GetFiles(own).Where(f => File.GetLastWriteTimeUtc(f) > old.AddHours(1)).Select(Path.GetFileName));
        Assert.True(BridgeFiles.Written(_d.Root) > old.AddHours(1));
    }

    [Fact]
    public void Pilotla_gelen_AbletonMCP_degistirilmemistir()
    {
        Directory.CreateDirectory(Path.Combine(_d.Root, "Ableton", "User Library"));
        var file = Path.Combine(BridgeFiles.Install(_d.Root)[0], BridgeFiles.Mcp);
        Assert.Equal("CCEE7F9C27B787BF4F4CCCC08B4635AAE37C8FC713E45BCF7B0DE03C54A6B694", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));
        var script = LiveInstallation.InspectRemoteScript(_d.Root);
        Assert.Equal((true, LiveInstallation.ExpectedVersion, LiveInstallation.ExpectedProtocol), (script.Found, script.Version, script.Protocol));
    }

    [Fact]
    public void Tasinmis_User_Library_Livein_ayarindan_bulunur()
    {
        void Cfg(string live, string path) { var d = Directory.CreateDirectory(Path.Combine(_d.Root, "app", "Ableton", live, "Preferences")); File.WriteAllText(Path.Combine(d.FullName, "Library.cfg"), $"""
            <Ableton><ContentLibrary><UserLibrary><LibraryProject Id="0"><ProjectLocation /><ProjectName Value="User Library" /><ProjectPath Value="{path}" /></LibraryProject></UserLibrary></ContentLibrary></Ableton>
            """); }
        var moved = Path.Combine(_d.Root, "Ses & Müzik");
        Directory.CreateDirectory(Path.Combine(moved, "User Library"));
        Cfg("Live 12.4.17", moved.Replace('\\', '/').Replace("&", "&amp;"));
        Cfg("Live 11.3.43", moved.Replace('\\', '/').Replace("&", "&amp;"));
        Cfg("Live 10.1", "Z:/artık/yok");
        Assert.Equal([Path.Combine(moved, "User Library")], LiveInstallation.UserLibraries(Path.Combine(_d.Root, "belge"), Path.Combine(_d.Root, "app")));
        Assert.Empty(LiveInstallation.UserLibraries(Path.Combine(_d.Root, "belge"), Path.Combine(_d.Root, "yok")));
    }

    [Fact]
    public void Live_icin_siradaki_tek_adim_soylenir()
    {
        var t = DateTime.UtcNow;
        Assert.Equal(LiveStep.OpenOnce, LiveInstallation.NextStep(false, null, t));
        Assert.Equal(LiveStep.Open, LiveInstallation.NextStep(true, t, null));
        Assert.Equal(LiveStep.Restart, LiveInstallation.NextStep(true, t, t.AddMinutes(-5)));
        Assert.Equal(LiveStep.Pick, LiveInstallation.NextStep(true, t, t.AddMinutes(5)));
    }
}
