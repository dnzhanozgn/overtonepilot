using System.Collections.ObjectModel;
using System.ComponentModel;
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
    public IReadOnlyList<string> Efforts { get; } = ["low", "medium", "high", "max"];
    public string Model { get => s.Settings.Model; set { if (!string.IsNullOrWhiteSpace(value)) s.Settings.Model = value.Trim(); } }
    public string Effort { get => s.Settings.Effort; set => s.Settings.Effort = value; }
    public bool ConfirmCloudSummary { get => s.Settings.ConfirmCloudSummary; set => s.Settings.ConfirmCloudSummary = value; }
    public string ServerPath => LiveInstallation.FindServer(s.Settings.ServerPath) ?? L.T("ui.serverMissing");
    public RemoteScriptInfo Script { get; } = LiveInstallation.InspectRemoteScript();
    public string ScriptText => !Script.Found ? L.F("ui.scriptMissing", Script.Path)
        : Script.Version == LiveInstallation.ExpectedVersion && Script.Protocol == LiveInstallation.ExpectedProtocol ? L.F("ui.scriptOk", Script.Version, Script.Protocol, Script.Path)
        : L.F("ui.scriptOther", Script.Version ?? "?", Script.Protocol?.ToString() ?? "?", LiveInstallation.ExpectedVersion, LiveInstallation.ExpectedProtocol, Script.Path);
    public IReadOnlyList<FeatureState> Features => s.Connection.Features;
    public string DataPath => s.Paths.Root;
    [ObservableProperty] private string _keyStatus = L.T(s.Model.HasKey ? "ui.keySaved" : "ui.keyMissing");
    [ObservableProperty] private string _modelStatus = "";

    public bool SaveKey(string key)
    {
        key = key.Trim();
        if (!key.StartsWith("sk-ant-", StringComparison.Ordinal) || key.Any(char.IsWhiteSpace)) { KeyStatus = L.T("ui.keyInvalid"); return false; }
        try { s.Credentials.Save(key); KeyStatus = L.T("ui.keySaved"); return true; }
        catch (Win32Exception e) { KeyStatus = L.F("ui.keyFailed", e.Message); return false; }
    }

    [RelayCommand]
    private void DeleteKey()
    {
        try { s.Credentials.Delete(); s.Model.ResetConversation(); KeyStatus = L.T("ui.keyMissing"); }
        catch (Win32Exception e) { KeyStatus = L.F("ui.keyFailed", e.Message); }
    }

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
