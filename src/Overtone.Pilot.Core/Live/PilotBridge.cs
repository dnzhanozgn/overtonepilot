using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Live;

/// <summary>
/// Live'ın içindeki OvertonePilot Control Surface'i ile konuşur. AbletonMCP'nin sunmadığı Arrangement ve warp işlemleri buradan geçer.
/// Port ve anahtar her Live açılışında değişir; ikisi de Live'ın kullanıcının kendi klasörüne yazdığı dosyadan okunur.
/// </summary>
public sealed class PilotBridge(string stateFile) : IAsyncDisposable
{
    public const string Capability = "pilot_bridge";
    /// <summary>Modelin göremediği, yalnız geri almanın kullandığı araç.</summary>
    public const string Remover = "remove_arrangement_clips";

    public static string DefaultStateFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BeyondIQ Labs", "Overtone Pilot", "bridge.json");

    public static IReadOnlyDictionary<string, ToolDefinition> Definitions { get; } = Load();

    private readonly SemaphoreSlim _gate = new(1, 1);
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private string? _token;
    private int _id;

    public IReadOnlyDictionary<string, ToolDefinition> Tools { get; private set; } = new Dictionary<string, ToolDefinition>();
    public string? LiveVersion { get; private set; }
    public bool Connected => Tools.Count > 0;

    private static Dictionary<string, ToolDefinition> Load()
    {
        using var s = typeof(PilotBridge).Assembly.GetManifestResourceStream("bridge-tools.json")!;
        return JsonNode.Parse(s)!.AsArray().ToDictionary(t => (string)t!["name"]!, t => new ToolDefinition((string)t!["name"]!, (string)t["description"]!, (JsonObject)t["inputSchema"]!.DeepClone(), (bool)t["readOnly"]!));
    }

    /// <summary>Live'daki köprüye bağlanır. Kurulu değilse ya da Live kapalıysa sessizce false döner.</summary>
    public async Task<bool> EnsureAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await EnsureCoreAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<bool> EnsureCoreAsync(CancellationToken ct)
    {
        JsonObject? info = null;
        try { info = JsonNode.Parse(await File.ReadAllTextAsync(stateFile, ct).ConfigureAwait(false)) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        if (LiveGateway.S(info?["token"]) is not { } token || LiveGateway.I(info!["port"]) is not (> 0 and < 65536 and var port)) { Drop(); return false; }
        if (_tcp is { } old && token == _token && !(old.Client.Poll(0, SelectMode.SelectRead) && old.Client.Available == 0)) return Connected;
        Drop();
        try
        {
            var tcp = _tcp = new TcpClient { NoDelay = true };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(1));
            await tcp.ConnectAsync(IPAddress.Loopback, port, limit.Token).ConfigureAwait(false);
            (_reader, _token) = (new(tcp.GetStream(), new UTF8Encoding(false)), token);
            var hello = await SendAsync("hello", [], TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (hello.IsError) { Drop(); return false; }
            LiveVersion = LiveGateway.S(hello.Data["live_version"]);
            Tools = (hello.Data["tools"] as JsonArray ?? []).Select(x => LiveGateway.S(x) ?? "").Where(Definitions.ContainsKey).ToDictionary(x => x, x => Definitions[x]);
            return Connected;
        }
        catch (Exception e) when (e is SocketException or IOException or McpException || e is OperationCanceledException && !ct.IsCancellationRequested) { Drop(); return false; }
    }

    public async Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await EnsureCoreAsync(ct).ConfigureAwait(false) || !Tools.TryGetValue(tool, out var d)) throw new ToolUnavailableException(L.T("action.needsBridge"));
            SchemaCheck.Validate(d, arguments);
            return await SendAsync(tool, arguments, timeout, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<ToolResult> SendAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        var id = ++_id;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        string? line;
        try
        {
            var q = new JsonObject { ["id"] = id, ["token"] = _token, ["tool"] = tool, ["arguments"] = arguments.DeepClone() };
            await _tcp!.GetStream().WriteAsync(Encoding.UTF8.GetBytes(q.ToJsonString() + "\n"), limit.Token).ConfigureAwait(false);
            line = await _reader!.ReadLineAsync(limit.Token).ConfigureAwait(false);
        }
        // Yarım kalan yanıt sonraki komutunkiyle karışmasın diye bağlantı bırakılır.
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Drop(); throw new McpTimeoutException(L.T("bridge.timeout")); }
        catch (OperationCanceledException) { Drop(); throw; }
        catch (Exception e) when (e is IOException or SocketException) { Drop(); throw new McpDisconnectedException(L.T("bridge.lost"), e); }
        if (line is null) { Drop(); throw new McpDisconnectedException(L.T("bridge.lost")); }
        JsonObject? r;
        try { r = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { r = null; }
        if (r is null || LiveGateway.I(r["id"]) != id) { Drop(); throw new McpDisconnectedException(L.T("bridge.lost")); }
        if (LiveGateway.B(r["ok"])) return new(r["data"]?.DeepClone() as JsonObject ?? [], null);
        return new([], new("PilotBridgeError", LiveGateway.S(r["error"]) ?? "?", MayHaveApplied: r["applied"] is JsonValue v ? LiveGateway.B(v) : null));
    }

    private void Drop()
    {
        _reader?.Dispose();
        _tcp?.Dispose();
        (_reader, _tcp, _token, LiveVersion) = (null, null, null, null);
        if (Tools.Count > 0) Tools = new Dictionary<string, ToolDefinition>();
    }

    public ValueTask DisposeAsync() { Drop(); return default; }
}

/// <summary>AbletonMCP'nin araçlarına, bağlıysa köprününkileri ekler. Üst katmanlar iki kaynağı ayırt etmez.</summary>
public sealed class BridgedClient(IToolClient inner, PilotBridge bridge) : IToolClient
{
    private (IReadOnlyDictionary<string, ToolDefinition> A, IReadOnlyDictionary<string, ToolDefinition> B, IReadOnlyDictionary<string, ToolDefinition> All)? _merged;

    public ServerIdentity? Server => inner.Server;

    public IReadOnlyDictionary<string, ToolDefinition> Tools
    {
        get
        {
            var (a, b) = (inner.Tools, bridge.Tools);
            if (b.Count == 0) return a;
            if (_merged is { } m && ReferenceEquals(m.A, a) && ReferenceEquals(m.B, b)) return m.All;
            var all = a.Concat(b.Where(x => !a.ContainsKey(x.Key))).ToDictionary();
            _merged = (a, b, all);
            return all;
        }
    }

    public async Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (!inner.Tools.ContainsKey(tool) && PilotBridge.Definitions.ContainsKey(tool)) return await bridge.CallAsync(tool, arguments, timeout, ct).ConfigureAwait(false);
        var r = await inner.CallAsync(tool, arguments, timeout, ct).ConfigureAwait(false);
        if (tool != "get_session_info" || r.IsError || r.Data["live_version"] is null || !await bridge.EnsureAsync(ct).ConfigureAwait(false)) return r;
        // İki Live birden açıksa köprü ötekine bağlı olabilir; sürümü tutmayan köprü kullanılmaz.
        if (bridge.LiveVersion != LiveGateway.S(r.Data["live_version"])) { await bridge.DisposeAsync().ConfigureAwait(false); return r; }
        var data = (JsonObject)r.Data.DeepClone();
        data["capabilities"] = new JsonArray([.. (data["capabilities"] as JsonArray ?? []).Select(x => x?.DeepClone()), PilotBridge.Capability]);
        return r with { Data = data };
    }
}

public sealed class BridgedHost(IServerHost inner, PilotBridge bridge) : IServerHost
{
    public IToolClient Client { get; } = new BridgedClient(inner.Client, bridge);
    public event Action? Closed { add => inner.Closed += value; remove => inner.Closed -= value; }
    public async ValueTask DisposeAsync() { await bridge.DisposeAsync().ConfigureAwait(false); await inner.DisposeAsync().ConfigureAwait(false); }
}

/// <summary>Pilot'un Live'ın içinde çalışan parçaları: kendi köprüsü ve yanında AbletonMCP. Yalnız kendi klasörüne yazılır; kullanıcının ayrıca kurduğu AbletonMCP'ye dokunulmaz.</summary>
public static class BridgeFiles
{
    public const string Mcp = "ableton_mcp.py";
    private static readonly string[] Names = ["__init__.py", "core.py", "tenant.py", Mcp, "LICENSE-AbletonMCP.txt"];
    private static readonly Dictionary<string, byte[]> Content = Names.ToDictionary(n => n, Read);

    public static IReadOnlyList<string> Folders(string? documents = null) => [.. LiveInstallation.UserLibraries(documents).Select(l => Path.Combine(l, "Remote Scripts", "OvertonePilot"))];

    /// <summary>null: kurulu değil. false: eksik ya da başka sürüm. true: her User Library'de güncel.</summary>
    public static bool? Installed(string? documents = null)
    {
        var all = Folders(documents);
        if (!all.Any(d => File.Exists(Path.Combine(d, Names[0])))) return null;
        try { return all.All(d => Names.All(n => Same(Path.Combine(d, n), Content[n]))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Parçaların son değiştiği an (UTC).</summary>
    public static DateTime? Written(string? documents = null) =>
        Folders(documents).SelectMany(d => Names.Select(n => Path.Combine(d, n))).Where(File.Exists).Select(f => (DateTime?)File.GetLastWriteTimeUtc(f)).Max();

    /// <returns>Yazılan klasörler. Zaten güncel olan dosyaya dokunulmaz.</returns>
    public static IReadOnlyList<string> Install(string? documents = null)
    {
        var all = Folders(documents);
        if (all.Count == 0) throw new DirectoryNotFoundException(L.T("bridge.noLibrary"));
        foreach (var d in all)
        {
            Directory.CreateDirectory(d);
            foreach (var (n, c) in Content) if (Path.Combine(d, n) is var f && !Same(f, c)) File.WriteAllBytes(f, c);
        }
        return all;
    }

    private static bool Same(string file, byte[] content) => new FileInfo(file) is { Exists: true } i && i.Length == content.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(content);

    private static byte[] Read(string name)
    {
        using var s = typeof(BridgeFiles).Assembly.GetManifestResourceStream("bridge." + name)!;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
}
