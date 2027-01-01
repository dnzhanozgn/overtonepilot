using System.IO.Pipelines;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

[Trait("Kategori", "Adaptor")]
public sealed class ConnectionTests
{
    private sealed class Host(IToolClient c) : IServerHost
    {
        public IToolClient Client => c;
        public event Action? Closed;
        public void Die() => Closed?.Invoke();
        public ValueTask DisposeAsync() => default;
    }

    private static readonly PilotLog NoLog = new(null);

    [Fact]
    public async Task Live_kapali_acilista_ses_olcumu_acik_kalir_ve_yeniden_baglanir()
    {
        var live = new FakeLive { Reachable = false };
        await using var c = new LiveConnection((_, _) => Task.FromResult<IServerHost>(new Host(live)), () => "x", NoLog);
        Assert.False(await c.RefreshAsync(default));
        Assert.Equal((ServerState.Ready, LiveState.Unreachable, SetState.None), (c.Status.Server, c.Status.Live, c.Status.Set));
        Assert.True(c.Features.IsEnabled(Feature.AudioAnalysis));
        Assert.False(c.Features.IsEnabled(Feature.TrackWrite));

        live.Reachable = true;
        Assert.True(await c.RefreshAsync(default));
        Assert.Equal((LiveState.Connected, SetState.Open), (c.Status.Live, c.Status.Set));
        Assert.True(c.Features.IsEnabled(Feature.TrackWrite));
        Assert.Empty(live.Writes);
    }

    [Fact]
    public async Task Sunucu_kapaninca_sonraki_turda_yeni_surec_baslar()
    {
        var hosts = new List<Host>();
        await using var c = new LiveConnection((_, _) => { hosts.Add(new(new FakeLive())); return Task.FromResult<IServerHost>(hosts[^1]); }, () => "x", NoLog);
        await c.RefreshAsync(default);
        hosts[0].Die();
        Assert.Equal((ServerState.Stopped, null), (c.Status.Server, c.Session));
        Assert.True(await c.RefreshAsync(default));
        Assert.Equal(2, hosts.Count);
    }

    [Fact]
    public async Task Yarida_birakilan_baslatma_sonraki_denemeyi_bozmaz()
    {
        var live = new FakeLive();
        using var stop = new CancellationTokenSource();
        live.Before = (tool, _) => { if (tool == "describe_capabilities") stop.Cancel(); stop.Token.ThrowIfCancellationRequested(); };
        var starts = 0;
        await using var c = new LiveConnection((_, _) => { starts++; return Task.FromResult<IServerHost>(new Host(live)); }, () => "x", NoLog);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.RefreshAsync(stop.Token));
        Assert.Equal((ServerState.Stopped, null), (c.Status.Server, c.Gateway));
        live.Before = null;
        Assert.True(await c.RefreshAsync(default));
        Assert.Equal((ServerState.Ready, 2), (c.Status.Server, starts));
        Assert.NotNull(c.CapabilityMap);
    }

    [Fact]
    public async Task Sunucu_dosyasi_yoksa_durum_bunu_soyler()
    {
        await using var c = new LiveConnection((_, _) => throw new InvalidOperationException(), () => null, NoLog);
        Assert.False(await c.EnsureServerAsync(default));
        Assert.Equal(ServerState.NotFound, c.Status.Server);
    }

    [Fact]
    public async Task Eksik_arac_yetenek_ve_eski_protokol_gerekceyle_kapanir()
    {
        var live = new FakeLive();
        live.Tools = live.Tools.Where(t => t.Key is not ("record_section" or "load_browser_item")).ToDictionary();
        live.Capabilities.Remove("stable_track_guards");
        var f = FeatureTable.Evaluate(live, await new LiveGateway(live).GetSessionAsync(default));
        foreach (var x in new[] { Feature.Record, Feature.TrackWrite, Feature.InsertDevice, Feature.NativeSave })
        {
            var s = f.Single(y => y.Feature == x);
            Assert.False(s.Enabled);
            Assert.False(string.IsNullOrWhiteSpace(s.Reason) || s.Reason.StartsWith('['), s.Reason);
        }
        live.Protocol = 1;
        Assert.False(FeatureTable.Evaluate(live, await new LiveGateway(live).GetSessionAsync(default)).IsEnabled(Feature.DeviceWrite));
    }

    /// <summary>stdio yerine bellek borusu: el sıkışma, sayfalı araç listesi, zaman aşımı, hata ve kopma.</summary>
    [Fact]
    public async Task Mcp_oturumu_el_sikisir_hatayi_ayirir_ve_kopmayi_bildirir()
    {
        Pipe toClient = new(), toServer = new();
        var seen = new List<string>();
        var server = Task.Run(async () =>
        {
            var r = new StreamReader(toServer.Reader.AsStream());
            var w = new StreamWriter(toClient.Writer.AsStream()) { AutoFlush = true };
            async Task Reply(JsonNode id, JsonObject result) => await w.WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString() + "\n");
            while (await r.ReadLineAsync() is { } line)
            {
                var m = JsonNode.Parse(line)!;
                seen.Add((string)m["method"]!);
                switch ((string)m["method"]!)
                {
                    case "initialize": await Reply(m["id"]!, new() { ["protocolVersion"] = "2025-06-18", ["serverInfo"] = new JsonObject { ["name"] = "x", ["version"] = "2.0.1" } }); break;
                    case "tools/list" when m["params"]!["cursor"] is null: await Reply(m["id"]!, new() { ["nextCursor"] = "2", ["tools"] = new JsonArray(Tool("ok")) }); break;
                    case "tools/list": await Reply(m["id"]!, new() { ["tools"] = new JsonArray(Tool("hata"), Tool("sessiz"), Tool("kapan")) }); break;
                    case "tools/call":
                        var name = (string)m["params"]!["name"]!;
                        if (name == "ok") await Reply(m["id"]!, new() { ["structuredContent"] = new JsonObject { ["data"] = new JsonObject { ["v"] = 1 }, ["error"] = null } });
                        if (name == "hata") await Reply(m["id"]!, new() { ["isError"] = true, ["structuredContent"] = new JsonObject { ["error"] = new JsonObject { ["type"] = "AbletonTimeoutError", ["message"] = "m", ["operation_id"] = "o1", ["may_have_applied"] = true } } });
                        if (name == "kapan") { w.Dispose(); return; }
                        break;
                }
            }
        });
        await using var s = new McpSession(toClient.Reader.AsStream(), toServer.Writer.AsStream());
        await s.InitializeAsync(TimeSpan.FromSeconds(5), default);
        Assert.Equal(("2.0.1", 4), (s.Server!.Version, s.Tools.Count));
        Assert.Equal(["initialize", "notifications/initialized", "tools/list", "tools/list"], seen);
        var t = TimeSpan.FromSeconds(5);
        Assert.Equal(1, (int)(await s.CallAsync("ok", [], t, default)).Data["v"]!);
        var e = (await s.CallAsync("hata", [], t, default)).Error!;
        Assert.Equal(("AbletonTimeoutError", "o1", true), (e.Type, e.OperationId, e.MayHaveApplied));
        await Assert.ThrowsAsync<ToolUnavailableException>(() => s.CallAsync("yok", [], t, default));
        await Assert.ThrowsAsync<ToolArgumentException>(() => s.CallAsync("ok", new() { ["bilinmeyen"] = 1 }, t, default));
        await Assert.ThrowsAsync<McpTimeoutException>(() => s.CallAsync("sessiz", [], TimeSpan.FromMilliseconds(100), default));
        await Assert.ThrowsAsync<McpDisconnectedException>(() => s.CallAsync("kapan", [], t, default));
        await server;
        Assert.True(s.IsClosed);

        static JsonObject Tool(string n) => new() { ["name"] = n, ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() } };
    }

    [Fact]
    public void Bolum_adi_tahmin_edilmez()
    {
        SessionInfo S(params Locator[] l) => new(120, 4, 4, false, false, 0, 256, true, 32, 32, "11.3.43", "x", null, "2.0.1", 2, new HashSet<string>(), l, null, []);
        Assert.Equal(SectionMatch.Ambiguous, SectionResolver.Resolve("Nakarat fazla doldu", S(new("1", 0), new("2", 64))).Match);
        Assert.Equal(SectionMatch.Ambiguous, SectionResolver.Resolve("Nakarat fazla doldu", S(new("Nakarat", 0), new("Nakarat", 64))).Match);
        var one = SectionResolver.Resolve("NAKARAT fazla doldu", S(new("Intro", 0), new("Chorus", 64), new("Outro", 128)));
        Assert.Equal((64, 128), (one.Section!.StartBeat, one.Section.EndBeat));
        Assert.Equal(64, SectionResolver.Resolve("İkinci verse'ü sadeleştir", S(new("Verse 1", 0), new("Verse 2", 64))).Section!.StartBeat);
        Assert.Equal(SectionMatch.Ambiguous, SectionResolver.Resolve("İkinci verse'ü sadeleştir", S(new Locator("Verse 1", 0))).Match);
        Assert.Equal(SectionMatch.NotMentioned, SectionResolver.Resolve("Bas biraz kısılsın", S(new Locator("Verse 1", 0))).Match);
        // Bölüm adı başka bir sözcüğün içinde, bir efektte veya nota değerinde aranmaz.
        foreach (var other in (string[])["sana yüklediğim kitaplardan faydalandın mı?", "kitabı oku", "add a reverse reverb", "introduce yourself", "kemana biraz chorus ekle", "Chorus-Ensemble ekle", "dörtlük notalar çok sık", "abre o outro canal", "this is universe"])
            Assert.Equal((other, SectionMatch.NotMentioned), (other, SectionResolver.Resolve(other, S(new Locator("Verse 1", 0))).Match));
        // Ekli ve başka dildeki kullanım bölümdür.
        foreach (var said in (string[])["kıtada bası kıs", "kıtaları sadeleştir", "nakaratlardaki pad", "nakarattan önce boşluk", "introsundan sonra", "chorus'u aç", "verselerde bas", "make the choruses bigger", "припева слишком много", "サビを大きく", "make the chorus bigger"])
            Assert.Equal((said, true), (said, SectionResolver.Resolve(said, S()).Match == SectionMatch.Ambiguous));
        Assert.Equal(SectionMatch.Ambiguous, SectionResolver.Resolve("verse çok uzun", S(new("Reverse FX", 0), new("Drop", 64))).Match);
        var bars = BarMath.FromBars(9, 16, 4);
        Assert.Equal((32, 64), (bars.StartBeat, bars.EndBeat));
    }
}
