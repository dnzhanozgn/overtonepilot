using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Live;

public enum ServerState { NotFound, Stopped, Starting, Ready, Failed }
public enum LiveState { Unknown, Unreachable, Connected, BridgeOutdated }
public enum SetState { None, Open }

public sealed record ConnectionStatus(ServerState Server, string ServerDetail, LiveState Live, string LiveDetail, SetState Set, string SetDetail);

public interface IServerHost : IAsyncDisposable
{
    IToolClient Client { get; }
    event Action? Closed;
}

public sealed class McpProcessHost : IServerHost
{
    private readonly McpServerProcess _process;
    private McpProcessHost(McpServerProcess p) { _process = p; p.Session.Closed += () => Closed?.Invoke(); }
    public IToolClient Client => _process.Session;
    public event Action? Closed;

    public static async Task<IServerHost> StartAsync(string path, PilotLog log, CancellationToken ct)
    {
        var p = McpServerProcess.Start(path, log);
        try { await p.Session.InitializeAsync(TimeSpan.FromSeconds(45), ct).ConfigureAwait(false); }
        catch { await p.DisposeAsync().ConfigureAwait(false); throw; }
        return new McpProcessHost(p);
    }

    public ValueTask DisposeAsync() => _process.DisposeAsync();
}

/// <summary>Sunucu, Live ve set durumlarını ayrı izler. Kendisi yalnız okur.</summary>
public sealed class LiveConnection(Func<string, CancellationToken, Task<IServerHost>> startServer, Func<string?> locateServer, PilotLog log) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IServerHost? _host;

    public ConnectionStatus Status { get; private set; } = new(ServerState.Stopped, L.T("status.serverStopped"), LiveState.Unknown, L.T("status.liveUnknown"), SetState.None, L.T("status.noSet"));
    public LiveGateway? Gateway { get; private set; }
    public SessionInfo? Session { get; private set; }
    public Snapshot? Snapshot { get; private set; }
    public JsonObject? CapabilityMap { get; private set; }
    public IReadOnlyList<FeatureState> Features { get; private set; } = FeatureTable.Evaluate(null, null);
    public SetIdentity? Identity => Session is { } s && Snapshot is { } n ? new(n.Scope, s.FilePath, s.SetName) : null;
    public event Action? Changed;

    public async Task<bool> EnsureServerAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await EnsureServerCoreAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<bool> EnsureServerCoreAsync(CancellationToken ct)
    {
        if (_host is not null) return true;
        if (locateServer() is not { } path)
        {
            Publish(Status with { Server = ServerState.NotFound, ServerDetail = L.F("status.serverNotFound", LiveInstallation.DefaultServerPath) });
            return false;
        }
        Publish(Status with { Server = ServerState.Starting, ServerDetail = L.T("status.serverStarting") });
        try
        {
            var host = await startServer(path, ct).ConfigureAwait(false);
            host.Closed += () => OnServerClosed(host);
            _host = host;
            Gateway = new LiveGateway(host.Client);
            if (host.Client.Tools.ContainsKey("describe_capabilities"))
                CapabilityMap = (await host.Client.CallAsync("describe_capabilities", [], TimeSpan.FromSeconds(15), ct).ConfigureAwait(false)).Data;
            var v = host.Client.Server?.Version ?? "?";
            Publish(Status with
            {
                Server = ServerState.Ready,
                ServerDetail = v == LiveInstallation.ExpectedVersion ? L.F("status.serverReady", v, host.Client.Tools.Count) : L.F("status.serverVersion", v, LiveInstallation.ExpectedVersion),
            });
            return true;
        }
        catch (Exception e) when (e is McpException or System.ComponentModel.Win32Exception or IOException)
        {
            log.Write("server: " + e.Message);
            if (_host is { } h) { _host = null; Gateway = null; await h.DisposeAsync().ConfigureAwait(false); }
            Publish(Status with { Server = ServerState.Failed, ServerDetail = L.F("status.serverFailed", e.Message) });
            return false;
        }
    }

    /// <summary>Tek bir okuma turu. Live kapalıysa sunucu ayakta kalır ve ses ölçümü çalışmayı sürdürür.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await EnsureServerCoreAsync(ct).ConfigureAwait(false) || Gateway is not { } g) return false;
            try
            {
                var s = await g.GetSessionAsync(ct).ConfigureAwait(false);
                var n = await g.GetSnapshotAsync(ct).ConfigureAwait(false);
                Session = s;
                Snapshot = n;
                var outdated = s.BridgeProtocol < LiveInstallation.ExpectedProtocol;
                Publish(Status with
                {
                    Live = outdated ? LiveState.BridgeOutdated : LiveState.Connected,
                    LiveDetail = outdated ? L.F("status.bridgeOutdated", s.BridgeVersion, s.BridgeProtocol) : L.F("status.liveReady", s.LiveVersion, s.BridgeVersion),
                    Set = SetState.Open,
                    SetDetail = string.IsNullOrEmpty(s.SetName) ? L.T("status.unsavedSet") : L.F("status.setOpen", s.SetName, n.Tracks.Count),
                });
                return true;
            }
            catch (Exception e) when (e is LiveToolException or McpException)
            {
                log.Write("live: " + e.Message);
                Session = null;
                Snapshot = null;
                Publish(Status with { Live = LiveState.Unreachable, LiveDetail = L.T("status.liveUnreachable"), Set = SetState.None, SetDetail = L.T("status.noSet") });
                return false;
            }
        }
        finally { _gate.Release(); }
    }

    private void OnServerClosed(IServerHost host)
    {
        if (!ReferenceEquals(_host, host)) return;
        _host = null;
        Gateway = null;
        Session = null;
        Snapshot = null;
        Publish(new(ServerState.Stopped, L.T("status.serverExited"), LiveState.Unknown, L.T("status.liveUnknown"), SetState.None, L.T("status.noSet")));
    }

    private void Publish(ConnectionStatus s)
    {
        Status = s;
        Features = FeatureTable.Evaluate(_host?.Client, Session);
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        var h = _host;
        _host = null;
        Gateway = null;
        if (h is not null) await h.DisposeAsync().ConfigureAwait(false);
    }
}
