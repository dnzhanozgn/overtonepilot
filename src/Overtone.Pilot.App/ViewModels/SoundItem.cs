using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.App.ViewModels;

/// <summary>Suno'nun ürettiği iki sesten biri.</summary>
public sealed partial class SoundTake(SoundItem card, int number, string id, Uri? page) : ObservableObject
{
    public string Id => id;
    public Uri? Page => page;
    public string Name { get; } = L.F("sound.take", number);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Length), nameof(PlaceText), nameof(PlayText), nameof(CanPlay))] private SoundFile? _file;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PlayText))] private bool _isPlaying;
    public string Length => File is { Path: not null } f ? L.F("sound.seconds", f.Seconds) : "";
    public bool CanPlay => File?.Path is not null || Page is not null;
    public string PlayText => File?.Path is null ? L.T("sound.open") : L.T(IsPlaying ? "sound.stop" : "sound.play");
    public string PlaceText => L.T(File is { NeedsCredit: true } ? "sound.placeCredit" : "sound.place");

    [RelayCommand] private void Play() => card.Main.PlaySound(this);
    [RelayCommand] private Task PlaceAsync() => card.Main.PlaceSoundAsync(card, this);
}

/// <summary>Suno'dan üretilecek ses: kullanıcı Üret demeden kredi harcanmaz, Projeye koy demeden Live'a yazılmaz.</summary>
public sealed partial class SoundItem : ChatItem
{
    internal readonly MainViewModel Main;

    public SoundItem(MainViewModel main, SoundDraft draft, SessionInfo? session)
    {
        (Main, Draft) = (main, draft);
        Tempo = session?.Tempo;
        string Bar(double beat) => L.F("action.atBar", BarMath.BeatToBar(beat, session?.BeatsPerBar ?? 4));
        var parts = new List<string> { draft.Loop ? L.T("sound.loop") : L.T("sound.once") };
        if (draft.FollowTempo && session is not null) parts.Add($"{Math.Round(session.Tempo)} BPM");
        if (draft.Key is not null) parts.Add(draft.Key);
        parts.Add(draft.AtEnd ? L.F("sound.endsAt", Bar(draft.Beat)) : draft is { Loop: true, Until: { } u } ? $"{Bar(draft.Beat)} → {Bar(u)}" : Bar(draft.Beat));
        Facts = string.Join("  ·  ", parts);
    }

    public SoundDraft Draft { get; }
    public double? Tempo { get; }
    public string Title => Draft.Title;
    public string Description => Draft.Description;
    public string Facts { get; }
    /// <summary>Başlamış üretimin kimlikleri. Bekleme yarıda kalırsa yeniden kredi harcamadan sürdürülür.</summary>
    public IReadOnlyList<string> Ids { get; set; } = [];
    public ObservableCollection<SoundTake> Takes { get; } = [];
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private string _price = L.T("sound.costUnknown");
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _makeText = L.T("sound.make");

    [RelayCommand] private Task MakeAsync() => Main.MakeSoundAsync(this);
    [RelayCommand] private void Decline() => IsOpen = false;
}
