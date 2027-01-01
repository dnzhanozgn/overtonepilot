using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

/// <summary>
/// Gerçek Live denemelerinin kilidi. Yazan her çağrıdan hemen önce açık seti yeniden okur; set <see cref="SetName"/> adlı kayıtlı
/// deneme seti değilse çağrı Live'a hiç gitmez. Çalma, kayıt, kaydetme ve genel geri alma her sette kapalıdır.
/// </summary>
public sealed class TestSetGuard(IToolClient inner) : IToolClient
{
    public const string SetName = "Pilot Deneme";
    private static readonly string[] Never = ["transport", "record_section", "save_set", "history", "clip_playback", "batch_commands"];
    private string? _path;

    public ServerIdentity? Server => inner.Server;
    public IReadOnlyDictionary<string, ToolDefinition> Tools => inner.Tools;

    public static bool IsTestSet(string? path) => path is not null && string.Equals(Path.GetFileName(path), SetName + ".als", StringComparison.OrdinalIgnoreCase);

    public async Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (Never.Contains(tool)) return Refuse($"{tool} denemede kapalı");
        if (!inner.Tools.TryGetValue(tool, out var d) || !d.ReadOnly)
        {
            var s = await inner.CallAsync("get_session_info", [], TimeSpan.FromSeconds(15), ct);
            var path = s.IsError ? null : LiveGateway.S(s.Data["file_path"]);
            if (!IsTestSet(path)) return Refuse($"açık set \"{SetName}\" değil");
            if (_path is not null && _path != path) return Refuse("deneme sürerken set değişti");
            _path = path;
        }
        return await inner.CallAsync(tool, arguments, timeout, ct);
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
    private readonly FakeLive _live = new() { Path = TestSet };
    private readonly TestSetGuard _guard;
    public TestSetGuardTests() => _guard = new(_live);

    private Task<ToolResult> Write(string tool = "set_track_settings", string args = """{"track_index":0,"pan":0.2}""") => _guard.CallAsync(tool, (JsonObject)JsonNode.Parse(args)!, TimeSpan.FromSeconds(5), default);
    private bool Reached(string tool) => _live.Calls.Any(c => c.Tool == tool);

    [Fact]
    public async Task Deneme_setine_yazar()
    {
        Assert.False((await Write()).IsError);
        Assert.True(Reached("set_track_settings"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"C:\Muzik\sarki.als")]
    [InlineData(@"C:\Muzik\Pilot Deneme Project\sarki.als")]
    [InlineData(@"C:\Muzik\Pilot Deneme 2.als")]
    public async Task Baska_bir_sete_yazan_cagri_Live_a_gitmez(string? path)
    {
        _live.Path = path;
        var r = await Write();
        Assert.Equal((true, false), (r.IsError, r.Error!.MayHaveApplied));
        Assert.False(Reached("set_track_settings"));
    }

    [Theory]
    [InlineData(@"C:\Muzik\sarki.als")]
    [InlineData(@"D:\Yedek\Pilot Deneme.als")]
    public async Task Set_deneme_surerken_degisirse_yazma_durur(string path)
    {
        Assert.False((await Write()).IsError);
        _live.Path = path;
        Assert.True((await Write()).IsError);
        Assert.Single(_live.Calls, c => c.Tool == "set_track_settings");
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
        Assert.False(Reached(tool));
    }

    [Fact]
    public async Task Okuma_her_sette_serbest()
    {
        _live.Path = @"C:\Muzik\sarki.als";
        Assert.False((await Write("get_session_info", "{}")).IsError);
    }
}
