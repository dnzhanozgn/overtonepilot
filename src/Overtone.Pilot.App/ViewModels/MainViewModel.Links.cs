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
        // Live kapalıyken köprünün çalıştığı bilinemez; dosyaları yerindeyse eksik sayılmaz.
        _ => LiveOk ? _s.Connection.Features.IsEnabled(Feature.Bridge) : BridgeFiles.Installed() == true,
    };

    public static string NameOf(PilotLink link) => link switch { PilotLink.Live => "Ableton Live", PilotLink.Bridge => L.T("bridge.title"), _ => link.ToString() };

    /// <summary>Suno yalnız bağlıyken ve planı yetiyorken kullanılır. Yoksa yeni parçaları Pilot MIDI olarak yazar.</summary>
    public bool CanUseSuno => _s.Suno.IsConnected && !_s.Settings.SunoPlanTooSmall;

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

    private void SyncLinks()
    {
        var missing = Unlinked.Select(NameOf).ToList();
        var text = missing.Count == 0 ? "" : L.F("links.missing", string.Join(", ", missing));
        if (text == MissingLinks) return;
        MissingLinks = text;
        OnPropertyChanged(nameof(MissingLinks));
        OnPropertyChanged(nameof(HasMissingLinks));
    }

    [RelayCommand]
    private void OpenLinks() { _s.Dialogs.OpenConnections(); AfterDialogs(); }

    private void AfterDialogs() { SaveSettings(); OnPropertyChanged(nameof(CanListenSection)); SpeedChanged(); SyncLinks(); }
}
