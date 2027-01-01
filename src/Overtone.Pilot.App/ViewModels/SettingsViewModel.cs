using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.App.ViewModels;

public sealed partial class SettingsViewModel(PilotServices s) : ObservableObject
{
    public ObservableCollection<string> Models { get; } = [.. new[] { s.Settings.Model, "claude-opus-5-6", "claude-sonnet-5-6", "claude-haiku-5-5" }.Distinct()];
    public IReadOnlyList<KeyValuePair<string, string>> Efforts { get; private set; } = Levels();
    public IReadOnlyList<AppLanguage> Languages => L.Languages;
    public string Language
    {
        get => L.Language;
        set
        {
            if (value is null || value == L.Language) return;
            s.Settings.UiLanguage = value;
            L.Use(value);
            Efforts = Levels();
            ModelStatus = "";
            OnPropertyChanged(string.Empty);
        }
    }
    private static IReadOnlyList<KeyValuePair<string, string>> Levels() => [.. new[] { "low", "medium", "high" }.Select(x => KeyValuePair.Create(x, L.T("ui.effort." + x)))];
    public string Model { get => s.Settings.Model; set { if (!string.IsNullOrWhiteSpace(value)) s.Settings.Model = value.Trim(); } }
    /// <summary>Ayar dosyasındaki her değeri görünen üç hızdan birine çevirir.</summary>
    internal static string Level(string effort) => effort switch { "low" => "low", "high" or "max" => "high", _ => "medium" };
    public string Effort { get => Level(s.Settings.Effort); set { if (value is not null) s.Settings.Effort = value; } }
    public bool AskBeforeSending { get => s.Settings.AskBeforeSending; set => s.Settings.AskBeforeSending = value; }
    public string ServerPath => LiveInstallation.FindServer(s.Settings.ServerPath) ?? L.T("ui.serverMissing");
    public RemoteScriptInfo Script { get; } = LiveInstallation.InspectRemoteScript();
    public string ScriptText => !Script.Found ? L.F("ui.scriptMissing", Script.Path)
        : Script.Version == LiveInstallation.ExpectedVersion && Script.Protocol == LiveInstallation.ExpectedProtocol ? L.F("ui.scriptOk", Script.Version, Script.Protocol, Script.Path)
        : L.F("ui.scriptOther", Script.Version ?? "?", Script.Protocol?.ToString() ?? "?", LiveInstallation.ExpectedVersion, LiveInstallation.ExpectedProtocol, Script.Path);
    public IReadOnlyList<FeatureState> Features => s.Connection.Features;
    public string DataPath => s.Paths.Root;
    [ObservableProperty] private string _modelStatus = "";
    public IReadOnlyList<string> ListenerModels { get; } = [.. new[] { s.Settings.GeminiModel, "gemini-helium", "gemini-3.8-flash", "gemini-3.5-flash-lite" }.Distinct()];
    public string ListenerModel { get => s.Settings.GeminiModel; set { if (!string.IsNullOrWhiteSpace(value)) s.Settings.GeminiModel = value.Trim(); } }
    public bool AskBeforeListening { get => s.Settings.AskBeforeListening; set => s.Settings.AskBeforeListening = value; }

    [RelayCommand] private void OpenLinks() => s.Dialogs.OpenConnections();

    [RelayCommand]
    private async Task FetchModelsAsync()
    {
        try
        {
            ModelStatus = L.T("ui.fetching");
            var list = await s.Model.ListModelsAsync(default);
            foreach (var m in list.Where(m => !Models.Contains(m))) Models.Add(m);
            ModelStatus = L.F("ui.fetched", list.Count);
        }
        catch (ModelException e) { ModelStatus = e.Message; }
    }

    [RelayCommand]
    private void PickServer()
    {
        if (s.Dialogs.PickServer() is { } p) { s.Settings.ServerPath = p; OnPropertyChanged(nameof(ServerPath)); }
    }
}
