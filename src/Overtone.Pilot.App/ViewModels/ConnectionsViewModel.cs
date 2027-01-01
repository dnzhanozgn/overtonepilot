using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.App.ViewModels;

/// <summary>Bağlantılar penceresinin bir satırı.</summary>
public sealed partial class LinkRow(PilotLink link, IAsyncRelayCommand act, Func<string, bool>? save = null) : ObservableObject
{
    public PilotLink Link => link;
    public string Name => MainViewModel.NameOf(link);
    public IAsyncRelayCommand Act => act;
    [ObservableProperty] private bool _isOn;
    /// <summary>Ne işe yaradığı.</summary>
    [ObservableProperty] private string _text = "";
    /// <summary>Şu anki durumu ya da son işlemin sonucu.</summary>
    [ObservableProperty] private string _status = "";
    /// <summary>Düğme yazısı; boşsa düğme yoktur.</summary>
    [ObservableProperty] private string _button = "";
    [ObservableProperty] private bool _needsKey;
    /// <summary>Kullanıcıya iş düşmüyorsa satır gösterilmez.</summary>
    [ObservableProperty] private bool _isShown = true;
    public bool Save(string key) => save?.Invoke(key) == true;
}

/// <summary>Bütün bağlantılar tek yerde: Live, iki anahtar, Suno girişi ve köprü.</summary>
public sealed partial class ConnectionsViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;
    private readonly PilotServices _s;
    private CancellationTokenSource? _suno;

    public ConnectionsViewModel(MainViewModel main)
    {
        (_main, _s) = (main, main.Services);
        Live = new(PilotLink.Live, main.ConnectCommand);
        Claude = new(PilotLink.Claude, new AsyncRelayCommand(() => Try(Claude!, () => { _s.Credentials.Delete(); _s.Model.ResetConversation(); })), SaveClaude);
        Gemini = new(PilotLink.Gemini, new AsyncRelayCommand(() => Try(Gemini!, _s.ListenerCredentials.Delete)), SaveGemini);
        Suno = new(PilotLink.Suno, new AsyncRelayCommand(SunoAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions));
        Bridge = new(PilotLink.Bridge, new AsyncRelayCommand(InstallBridge));
        Rows = [Live, Claude, Gemini, Suno, Bridge];
        _main.PropertyChanged += OnMain;
        Refresh(all: true);
    }

    public LinkRow Live { get; }
    public LinkRow Claude { get; }
    public LinkRow Gemini { get; }
    public LinkRow Suno { get; }
    public LinkRow Bridge { get; }
    public IReadOnlyList<LinkRow> Rows { get; }
    public string Summary => L.T(Rows.All(r => r.IsOn || r == Suno) ? "links.all" : "links.some");

    private void OnMain(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName is nameof(MainViewModel.LiveOk) or nameof(MainViewModel.StatusText) or nameof(MainViewModel.LiveStepText) or nameof(MainViewModel.IsOlderLive)) Refresh(); }

    /// <summary>Durum yazısı yalnız bağlantı değişince yenilenir; son işlemin sonucu ekranda kalır.</summary>
    private void Refresh(LinkRow? changed = null, bool all = false)
    {
        foreach (var r in Rows)
        {
            var on = _main.IsLinked(r.Link);
            var fresh = all || r == changed || on != r.IsOn;
            r.IsOn = on;
            if (r == Live) { r.Text = _main.LiveStepText is { Length: > 0 } next ? next : L.T("links.live"); r.Status = _main.StatusText + (_main.IsOlderLive ? "\n" + L.T("live.olderList") : ""); r.Button = on ? "" : L.T("ui.startConnect"); }
            else if (r == Suno) { r.Text = L.T("suno.hint"); r.Button = L.T(_suno is not null ? "ui.cancel" : on ? "suno.disconnect" : "suno.connect"); if (fresh) r.Status = on ? On() : L.T("suno.off"); }
            else if (r == Bridge)
            {
                r.IsShown = !on;
                var files = BridgeFiles.Installed();
                r.Button = files == true ? "" : L.T(files is null ? "bridge.install" : "bridge.update");
                r.Text = L.T(_s.Connection.Features.IsEnabled(Feature.Bridge) ? "bridge.on" : files switch { null => "bridge.off", false => "bridge.old", _ => "bridge.pick" });
                if (fresh) r.Status = "";
            }
            else
            {
                r.NeedsKey = !on;
                r.Button = on ? L.T("ui.delete") : "";
                r.Text = L.T(r == Claude ? "links.claude" : "links.gemini");
                if (fresh) r.Status = on ? L.T("ui.keySaved") : r == Claude ? L.T("ui.keyHint") : L.T("ui.listenHint") + " " + L.T("ui.listenTerms");
            }
        }
        OnPropertyChanged(nameof(Summary));
    }

    private Task Try(LinkRow row, Action work)
    {
        try { work(); Refresh(row); }
        catch (Win32Exception e) { row.Status = L.F("ui.keyFailed", e.Message); }
        return Task.CompletedTask;
    }

    private bool Keep(LinkRow row, bool valid, string invalid, Action save)
    {
        if (!valid) { row.Status = L.T(invalid); return false; }
        _ = Try(row, save);
        return row.IsOn;
    }

    private bool SaveClaude(string key) => Keep(Claude, (key = key.Trim()).StartsWith("sk-ant-", StringComparison.Ordinal) && !key.Any(char.IsWhiteSpace), "ui.keyInvalid", () => _s.Credentials.Save(key));

    // Google'ın anahtar biçimi değişebiliyor; yalnız açıkça yanlış olan geri çevrilir.
    private bool SaveGemini(string key) => Keep(Gemini, (key = key.Trim()).Length >= 20 && !key.StartsWith("sk-", StringComparison.Ordinal) && !key.Any(c => char.IsWhiteSpace(c) || c > 126), "ui.listenKeyInvalid", () => _s.ListenerCredentials.Save(key));

    private Task InstallBridge()
    {
        try { BridgeFiles.Install(); Refresh(Bridge); Bridge.Status = L.T("bridge.done"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Bridge.Status = L.F("bridge.failed", e.Message); }
        return Task.CompletedTask;
    }

    /// <summary>Tek düğme: bağlan, beklerken vazgeç, bağlıyken kes.</summary>
    private async Task SunoAsync()
    {
        if (_suno is not null) { _suno.Cancel(); return; }
        if (_s.Suno.IsConnected) { await WithSunoAsync("suno.off", async ct => { await _s.Suno.DisconnectAsync(ct); return L.T("suno.off"); }); return; }
        await WithSunoAsync("suno.waiting", async ct =>
        {
            var tools = await _s.Suno.ConnectAsync(_s.Dialogs.OpenBrowser, ct);
            _main.SunoPlan(false);
            return On(tools.Count);
        });
    }

    /// <summary>Pencere açılınca kayıtlı girişin hâlâ geçerli olduğunu sorar. Kredi harcamaz.</summary>
    public Task CheckSunoAsync() => _s.Suno.IsConnected && _suno is null ? WithSunoAsync("suno.on", async ct => On((await _s.Suno.ToolsAsync(ct)).Count)) : Task.CompletedTask;

    private string On(int? tools = null) => _s.Settings.SunoPlanTooSmall ? L.T("suno.smallPlan") : tools is { } n ? L.F("suno.connected", n) : L.T("suno.on");

    private async Task WithSunoAsync(string meanwhile, Func<CancellationToken, Task<string>> work)
    {
        using var stop = _suno = new CancellationTokenSource();
        Refresh();
        Suno.Status = L.T(meanwhile);
        string? said = null;
        try { said = await work(stop.Token); }
        catch (OperationCanceledException) { }
        catch (SunoException e) { said = e.Message; }
        catch (Win32Exception e) { said = L.F("suno.failed", e.NativeErrorCode); }
        _suno = null;
        Refresh(Suno);
        if (said is not null) Suno.Status = said;
    }

    public void Dispose() { _main.PropertyChanged -= OnMain; _suno?.Cancel(); }
}
