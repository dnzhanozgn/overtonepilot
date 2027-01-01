using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

/// <summary>
/// Gerçek Live denemelerinin kilidi. Yalnız hiç kaydedilmemiş ya da <see cref="SetName"/> adıyla kaydedilmiş bir sete yazar.
/// İlk yazmada set bomboş olmalıdır; kilit o sete bağlanır. Sonraki her yazmadan hemen önce açık set yeniden okunur, başka bir setse
/// çağrı Live'a hiç gitmez. Çalma, kayıt, kaydetme ve genel geri alma her sette kapalıdır.
/// </summary>
public sealed class TestSetGuard(IToolClient inner) : IToolClient
{
    public const string SetName = "Pilot Deneme";
    private static readonly string[] Never = ["transport", "record_section", "save_set", "history", "clip_playback", "batch_commands"];
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private (string? Path, string Scope)? _set;

    public ServerIdentity? Server => inner.Server;
    public IReadOnlyDictionary<string, ToolDefinition> Tools => inner.Tools;

    /// <summary>Kaydedilmiş bir projenin her zaman yolu vardır; adı ya da yolu olan başka hiçbir set kabul edilmez.</summary>
    public static bool IsTestSet(string? path, string? name) => string.IsNullOrEmpty(path) ? string.IsNullOrEmpty(name) : string.Equals(Path.GetFileName(path), SetName + ".als", StringComparison.OrdinalIgnoreCase);

    public async Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (Never.Contains(tool)) return Refuse($"{tool} denemede kapalı");
        if ((!inner.Tools.TryGetValue(tool, out var d) || !d.ReadOnly) && await ProblemAsync(ct) is { } why) return Refuse(why);
        return await inner.CallAsync(tool, arguments, timeout, ct);
    }

    private async Task<string?> ProblemAsync(CancellationToken ct)
    {
        var s = await inner.CallAsync("get_session_info", [], Wait, ct);
        var n = await inner.CallAsync("get_session_snapshot", [], Wait, ct);
        // Yolu hiç bildirmeyen bir yanıt "kaydedilmemiş" sayılmaz.
        if (s.IsError || n.IsError || !s.Data.ContainsKey("file_path") || !s.Data.ContainsKey("set_name") || LiveGateway.S(n.Data["snapshot_scope"]) is not { Length: > 0 } scope) return "açık set okunamadı";
        var path = LiveGateway.S(s.Data["file_path"]);
        if (!IsTestSet(path, LiveGateway.S(s.Data["set_name"]))) return "açık set deneme seti değil";
        if (_set is { } known) return known == (path, scope) ? null : "deneme sürerken set değişti";
        if (s.Data["master_track"]?["devices"] is not JsonArray { Count: 0 } || n.Data["tracks"] is not JsonArray tracks) return "set boş değil";
        for (var i = 0; i < tracks.Count; i++)
        {
            if (LiveGateway.I(tracks[i]!["session_clip_count"]) != 0 || tracks[i]!["devices"] is not JsonArray { Count: 0 }) return "set boş değil";
            var a = await inner.CallAsync("get_arrangement_clips", new() { ["track_index"] = i }, Wait, ct);
            if (a.IsError || a.Data["clips"] is not JsonArray { Count: 0 }) return "set boş değil";
        }
        _set = (path, scope);
        return null;
    }

    private static ToolResult Refuse(string why) => new([], new("TestSetGuard", why + "; yazılmadı.", MayHaveApplied: false));
}

public sealed class GuardedHost(IServerHost inner) : IServerHost
{
    public IToolClient Client { get; } = new TestSetGuard(inner.Client);
    public event Action? Closed { add => inner.Closed += value; remove => inner.Closed -= value; }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

[Trait("Kategori", "Adaptor")]
public sealed class TestSetGuardTests
{
    private const string TestSet = @"C:\Muzik\Pilot Deneme Project\Pilot Deneme.als";
    private readonly FakeLive _live = new() { Path = null, SetName = "", Tracks = [new(1, "1-MIDI") { Type = "midi" }, new(2, "2-Audio")] };
    private readonly TestSetGuard _guard;
    public TestSetGuardTests() => _guard = new(_live);

    private Task<ToolResult> Write(string tool = "set_track_settings", string args = """{"track_index":0,"pan":0.2}""") => _guard.CallAsync(tool, (JsonObject)JsonNode.Parse(args)!, TimeSpan.FromSeconds(5), default);
    private int Reached(string tool = "set_track_settings") => _live.Calls.Count(c => c.Tool == tool);

    [Theory]
    [InlineData(null, "")]
    [InlineData(TestSet, "Pilot Deneme")]
    public async Task Bos_deneme_setine_yazar(string? path, string name)
    {
        (_live.Path, _live.SetName) = (path, name);
        Assert.False((await Write()).IsError);
        // Denemenin kendi eklediği klip sonraki yazmaları kapatmaz.
        _live.Tracks[0].Clips.Add(("Deneme", 0, 4));
        Assert.False((await Write()).IsError);
        Assert.Equal(2, Reached());
    }

    [Theory]
    [InlineData(@"C:\Muzik\sarki.als", "sarki")]
    [InlineData(@"C:\Muzik\Pilot Deneme Project\sarki.als", "sarki")]
    [InlineData(@"C:\Muzik\Pilot Deneme 2.als", "Pilot Deneme 2")]
    [InlineData(null, "sarki")]
    public async Task Baska_bir_sete_yazan_cagri_Live_a_gitmez(string? path, string name)
    {
        (_live.Path, _live.SetName) = (path, name);
        var r = await Write();
        Assert.Equal((true, false), (r.IsError, r.Error!.MayHaveApplied));
        Assert.Equal(0, Reached());
    }

    [Theory]
    [InlineData("cihaz")]
    [InlineData("klip")]
    [InlineData("aranjman")]
    public async Task Ici_dolu_kaydedilmemis_sete_yazmaz(string what)
    {
        if (what == "cihaz") _live.Tracks[1].Devices.Add(new("Utility"));
        else if (what == "klip") _live.Tracks[0].Slots[0] = new("Fikir", 4);
        else _live.Tracks[1].Clips.Add(("Kayıt", 0, 16));
        Assert.True((await Write()).IsError);
        Assert.Equal(0, Reached());
    }

    /// <summary>Kaydedilmemiş iki setin yolu da adı da aynıdır; Live'ın set kimliği onları ayırır.</summary>
    [Theory]
    [InlineData(@"C:\Muzik\sarki.als", "sarki", "s2")]
    [InlineData(null, "", "s2")]
    [InlineData(TestSet, "Pilot Deneme", "s1")]
    public async Task Set_deneme_surerken_degisirse_yazma_durur(string? path, string name, string scope)
    {
        Assert.False((await Write()).IsError);
        (_live.Path, _live.SetName, _live.Scope) = (path, name, scope);
        Assert.True((await Write()).IsError);
        Assert.Equal(1, Reached());
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("record_section")]
    [InlineData("save_set")]
    [InlineData("history")]
    [InlineData("batch_commands")]
    public async Task Calma_kayit_ve_kaydetme_deneme_setinde_de_kapali(string tool)
    {
        Assert.True((await Write(tool, "{}")).IsError);
        Assert.Equal(0, Reached(tool));
    }

    [Fact]
    public async Task Okuma_her_sette_serbest()
    {
        (_live.Path, _live.SetName) = (@"C:\Muzik\sarki.als", "sarki");
        Assert.False((await Write("get_session_info", "{}")).IsError);
    }
}
