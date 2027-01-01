using CommunityToolkit.Mvvm.ComponentModel;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.App.ViewModels;

public sealed partial class TrackItem(string id, LockBook locks) : ObservableObject
{
    public string Id { get; } = id;
    public int Index { get; private set; }
    public string RawName { get; private set; } = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private IReadOnlyList<string> _devices = [];
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isVisible = true;

    public bool IsLocked
    {
        get => locks.IsLocked(Id);
        set { locks.Set(Id, value); OnPropertyChanged(); }
    }

    public void Update(TrackSummary t, Snapshot n)
    {
        Index = t.Index;
        RawName = t.Name;
        Name = n.DisplayName(t);
        var parts = new List<string>();
        if (t.Muted) parts.Add("mute");
        if (t.Soloed) parts.Add("solo");
        if (t.Armed) parts.Add(L.T("ui.armed"));
        Notes = string.Join(" · ", parts);
        if (!Devices.SequenceEqual(t.Devices)) Devices = t.Devices;
    }

    public void Retranslate() => OnPropertyChanged(string.Empty);

    public void Filter(string text)
    {
        var f = TextFold.Fold(text);
        IsVisible = f.Length == 0 || TextFold.Fold(Name).Contains(f) || Devices.Any(d => TextFold.Fold(d).Contains(f));
    }
}
