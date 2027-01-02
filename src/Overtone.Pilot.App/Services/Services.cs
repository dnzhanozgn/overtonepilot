using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Screen;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.App.Services;

/// <summary>XAML metinlerini dil dosyasından alır: {s:T ui.send}</summary>
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")] public string Key { get; set; } = key;
    public override object ProvideValue(IServiceProvider services)
    {
        // Bağlanabilen yerde metin dille birlikte değişir; StringFormat gibi yerlerde düz metin gerekir.
        var target = services.GetService(typeof(IProvideValueTarget)) as IProvideValueTarget;
        if (target?.TargetObject?.GetType().Name == "SharedDp") return this;
        return target?.TargetProperty is DependencyProperty || target?.TargetObject is Setter
            ? new Binding($"[{Key}]") { Source = L.Strings, Mode = BindingMode.OneWay }.ProvideValue(services)
            : L.T(Key);
    }
}

public interface IDialogs
{
    string? PickAudio();
    string? PickServer();
    IReadOnlyList<string> PickDocuments();
    void OpenSettings();
    void OpenConnections();
    void OpenScreen();
    /// <summary>Adresi kullanıcının kendi tarayıcısında açar.</summary>
    void OpenBrowser(Uri address);
}

public sealed record PilotServices(
    PilotSettings Settings, AppPaths Paths, PilotLog Log, LiveConnection Connection, LockBook Locks, StopGate Stop, Journal Journal,
    IAudioAnalysis Analysis, AbPlayer Player, Library Library, IModelProvider Model, ICredentialStore Credentials, IListener Listener, ICredentialStore ListenerCredentials, IScreenHost Screen, SunoAccount Suno, SunoSounds Sounds, IDialogs Dialogs, Action<Action> Ui)
{
    /// <summary>Kitaplık ve günlükler pencere görünürken arkada okunur.</summary>
    public bool LoadInBackground { get; init; }
    /// <summary>Pilot'un Live parçalarını yerine koyar. Denemelerde boştur; kullanıcının klasörüne yazılmaz.</summary>
    public Action? PrepareLive { get; init; }
    /// <summary>Sesle yazmak için. Denemelerde boştur; gerçek mikrofon açılmaz.</summary>
    public IMicrophone? Microphone { get; init; }
    public ITranscriber? Transcriber { get; init; }
}
