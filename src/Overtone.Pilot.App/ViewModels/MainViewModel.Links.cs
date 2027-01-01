using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using CommunityToolkit.Mvvm.Input;

namespace Overtone.Pilot.App.ViewModels;

public enum PilotLink { Live, Claude, Gemini, Suno, Bridge }

/// <summary>Pilot'un tam çalışması için gereken bağlantılar ve eksik olanı söyleyen açılış notu.</summary>
public sealed partial class MainViewModel
{
    private bool _liveAsked;

    public bool IsLinked(PilotLink link) => link switch
    {
        PilotLink.Live => LiveOk,
        PilotLink.Claude => _s.Model.HasKey,
        PilotLink.Gemini => _s.Listener.HasKey,
        PilotLink.Suno => _s.Suno.IsConnected,
        // Parçaları Pilot kendisi koyar. Koyamadıysa satır görünür ve Kur düğmesi nedenini söyler.
        _ => LiveOk ? _s.Connection.Features.IsEnabled(Feature.Bridge) : LiveInstallation.UserLibraries().Count == 0 || BridgeFiles.Installed() == true,
    };

    public static string NameOf(PilotLink link) => link switch { PilotLink.Live => "Ableton Live", PilotLink.Bridge => L.T("bridge.title"), _ => link.ToString() };

    /// <summary>Suno yalnız bağlıyken ve planı yetiyorken kullanılır. Yoksa yeni parçaları Pilot MIDI olarak yazar.</summary>
    public bool CanUseSuno => _s.Suno.IsConnected && !_s.Settings.SunoPlanTooSmall && (_s.Connection.Session is not { } s || ActionCatalog.PlacesAudio(s));

    /// <summary>Live 11 bağlıyken gösterilen not: Pilot çalışır, bazı özellikler Live 12 ister.</summary>
    public bool IsOlderLive => LiveOk && _s.Connection.Session is { } s && !ActionCatalog.NamesLocators(s);

    public void SunoPlan(bool tooSmall)
    {
        if (_s.Settings.SunoPlanTooSmall == tooSmall) return;
        _s.Settings.SunoPlanTooSmall = tooSmall;
        SaveSettings();
    }

    /// <summary>Live'a ilk kez bakılmadan Live eksik denmez; açılışta yanlış uyarı yanıp sönmesin. Suno isteğe bağlıdır, eksik sayılmaz.</summary>
    private IEnumerable<PilotLink> Unlinked => Enum.GetValues<PilotLink>().Where(l => l != PilotLink.Suno && (_liveAsked || LiveOk || l is not (PilotLink.Live or PilotLink.Bridge)) && !IsLinked(l));
    public string MissingLinks { get; private set; } = "";
    public bool HasMissingLinks => MissingLinks.Length > 0;

    private LiveStep? _liveStep;

    internal async Task LookForLiveAsync()
    {
        _liveStep = await Task.Run(() => LiveInstallation.NextStep(LiveInstallation.UserLibraries().Count > 0, BridgeFiles.Written(), LiveInstallation.LiveStarted()));
        SyncLinks();
    }

    /// <summary>Live'ı bağlamak için yapılacak tek iş. Bir kez bağlandıysa Live'ı açmak yeter.</summary>
    public string LiveStepText => LiveOk || _liveStep is not { } step ? "" : L.T(step switch
    {
        LiveStep.OpenOnce => "live.openOnce",
        LiveStep.Open => _s.Settings.LiveLinkedOnce ? "live.open" : "live.openPick",
        LiveStep.Restart => _s.Settings.LiveLinkedOnce ? "live.restart" : "live.restartPick",
        _ => "live.pick",
    });

    private void SyncLinks()
    {
        var missing = Unlinked.Select(NameOf).ToList();
        var text = missing.Count == 0 ? "" : L.F("links.missing", string.Join(", ", missing));
        if (text.Length > 0 && _liveAsked && LiveStepText is { Length: > 0 } next) text += "\n" + next;
        if (text == MissingLinks) return;
        MissingLinks = text;
        OnPropertyChanged(nameof(MissingLinks));
        OnPropertyChanged(nameof(HasMissingLinks));
        OnPropertyChanged(nameof(LiveStepText));
    }

    [RelayCommand]
    private void OpenLinks() { _s.Dialogs.OpenConnections(); AfterDialogs(); }

    private void AfterDialogs() { SaveSettings(); OnPropertyChanged(nameof(CanListenSection)); SpeedChanged(); SyncLinks(); }
}
