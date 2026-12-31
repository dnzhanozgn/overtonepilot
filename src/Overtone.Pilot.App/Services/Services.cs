using System.Windows.Markup;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Screen;

namespace Overtone.Pilot.App.Services;

/// <summary>XAML metinlerini dil dosyasından alır: {s:T ui.send}</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")] public string Key { get; set; } = key;
    public override object ProvideValue(IServiceProvider services) => L.T(Key);
}

public interface IDialogs
{
    string? PickAudio();
    string? PickServer();
    IReadOnlyList<string> PickDocuments();
    void OpenSettings();
    void OpenScreen();
}

public sealed record PilotServices(
    PilotSettings Settings, AppPaths Paths, PilotLog Log, LiveConnection Connection, LockBook Locks, StopGate Stop, Journal Journal,
    IAudioAnalysis Analysis, AbPlayer Player, Library Library, IModelProvider Model, ICredentialStore Credentials, IScreenHost Screen, IDialogs Dialogs, Action<Action> Ui);
