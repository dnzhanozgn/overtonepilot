using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.App.ViewModels;

public sealed record MetricRow(string Name, string Value, string Unit);
public sealed record BandRow(string Name, string Hz, string Value, double Level);
public sealed record DeltaRow(string Name, string Raw, string Matched);
public sealed class RoleOption(AudioRole role) : ObservableObject
{
    public AudioRole Role => role;
    public string Name => L.T("role." + role);
    public void Retranslate() => OnPropertyChanged(nameof(Name));
}

public sealed partial class AudioItem(AudioSource source) : ObservableObject
{
    public string Path => source.Path;
    public MusicalRange? Range => source.Range;
    public string Label => source.Range is null ? source.FileName : source.Label;
    public string RangeNote => L.T(source.Range is null ? "ui.rangeUnverified" : "ui.rangeVerified");
    public AudioSource Source => source with { Role = Role };
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Badge))] private AudioRole _role = source.Role;
    [ObservableProperty] private string _startText = "0";
    [ObservableProperty] private AudioReport? _report;
    [ObservableProperty] private FileScan? _scan;
    public string Badge => Role switch { AudioRole.Before => "A", AudioRole.After => "B", AudioRole.Reference => "Ref", _ => "" };
    public void Retranslate() => OnPropertyChanged(nameof(RangeNote));
    public double? Start => double.TryParse(StartText.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
}

public sealed partial class AudioViewModel : ObservableObject
{
    private readonly PilotServices _s;
    private bool _ticking;

    public AudioViewModel(PilotServices s)
    {
        _s = s;
        s.Player.Stopped += e => s.Ui(() => { IsPlaying = false; if (e is not null) Status = e.Message; });
    }

    public IReadOnlyList<RoleOption> Roles { get; } = [.. Enum.GetValues<AudioRole>().Select(r => new RoleOption(r))];
    public ObservableCollection<AudioItem> Items { get; } = [];
    public ObservableCollection<MetricRow> Metrics { get; } = [];
    public ObservableCollection<BandRow> Bands { get; } = [];
    public ObservableCollection<DeltaRow> Deltas { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] private AudioItem? _selected;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(MeasureCommand), nameof(ScanCommand), nameof(CompareCommand))] private bool _isMeasuring;
    [ObservableProperty] private string _status = L.T("ui.audioEmpty");
    [ObservableProperty] private string _measuredRange = "";
    [ObservableProperty] private string _scanText = "";
    [ObservableProperty] private string _secondsText = "30";
    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private bool _hasPair;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _playsB;
    [ObservableProperty] private bool _matchLoudness = true;
    [ObservableProperty] private double _position;
    [ObservableProperty] private double _duration = 1;
    [ObservableProperty] private string _positionText = "0:00";
    [ObservableProperty] private string _matchNote = "";
    [ObservableProperty] private string _pairNote = "";
    [ObservableProperty] private string _nowPlaying = "";
    [ObservableProperty] private AudioComparison? _comparison;

    public bool HasSelection => Selected is not null;
    public string SourceText => IsLoaded ? NowPlaying : L.T("ui.noAudio");
    public event Action? Measured;

    partial void OnSelectedChanged(AudioItem? value) => ShowReport();
    partial void OnNowPlayingChanged(string value) => OnPropertyChanged(nameof(SourceText));
    partial void OnIsLoadedChanged(bool value) => OnPropertyChanged(nameof(SourceText));
    partial void OnPlaysBChanged(bool value) { if (_s.Player.Mixer is { } m) m.PlayingB = value; }
    partial void OnMatchLoudnessChanged(bool value) => ApplyMatch();
    partial void OnPositionChanged(double value) { if (!_ticking && _s.Player.Mixer is { } m) m.Position = TimeSpan.FromSeconds(value); }

    /// <summary>Yalnız kullanıcının açtığı ya da izin verdiği kayıttan gelen dosyayı ekler.</summary>
    public AudioItem? Add(AudioSource source)
    {
        if (!File.Exists(source.Path)) { Status = L.F("ab.cannotOpen", source.FileName); return null; }
        // A, B ve referans aynı anda birer kaynaktır; eskisi düz dosyaya döner.
        if (source.Role != AudioRole.File) foreach (var x in Items.Where(i => i.Role == source.Role)) x.Role = AudioRole.File;
        var item = new AudioItem(source);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AudioItem.Role)) return;
            foreach (var x in Items.Where(i => i != item && i.Role == item.Role && i.Role != AudioRole.File)) x.Role = AudioRole.File;
            ClearComparison();
        };
        Items.Add(item);
        Selected = item;
        if (source.Role is AudioRole.Before or AudioRole.After) ClearComparison();
        Status = L.T("ui.audioReady");
        return item;
    }

    private bool CanMeasure() => !IsMeasuring;

    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private Task MeasureAsync() => Selected is { } i ? MeasureAsync(i, default) : Task.CompletedTask;

    public Task<bool> MeasureAsync(AudioItem item, CancellationToken ct) => RunAsync(async () =>
    {
        if (item.Start is not { } start || !double.TryParse(SecondsText, out var seconds) || seconds is <= 0 or > McpAudioAnalysis.MaxSeconds) { Status = L.F("measure.limit", McpAudioAnalysis.MaxSeconds); return; }
        item.Report = await _s.Analysis.AnalyzeAsync(item.Path, start, seconds, ct);
        Status = item.Report.IsSilent ? L.T("ui.silent") : L.T("ui.measured");
    });

    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private Task ScanAsync() => Selected is { } i ? ScanAsync(i, default) : Task.CompletedTask;

    public Task<bool> ScanAsync(AudioItem item, CancellationToken ct) => RunAsync(async () =>
    {
        item.Scan = await _s.Analysis.ScanAsync(item.Path, new Progress<double>(p => Status = L.F("ui.scanning", p)), ct);
        item.Report = item.Scan.Sections.Count == 1 ? item.Scan.Sections[0] : item.Report ?? item.Scan.Sections[0];
        Status = L.T("ui.scanned");
    });

    [RelayCommand(CanExecute = nameof(CanMeasure))]
    public async Task CompareAsync()
    {
        // Rol verilmemiş iki dosya varsa sırası bellidir: ilk açılan A, ikinci B.
        if (Items.Where(i => i.Role != AudioRole.Reference).ToList() is [{ Role: AudioRole.File } first, { Role: AudioRole.File } second]) (first.Role, second.Role) = (AudioRole.Before, AudioRole.After);
        var a = Items.FirstOrDefault(i => i.Role == AudioRole.Before);
        var b = Items.FirstOrDefault(i => i.Role == AudioRole.After);
        if (a is null || b is null) { PairNote = L.T("ui.needPair"); return; }
        if (!RangesAgree(a.Range, b.Range)) { ClearComparison(); PairNote = L.T("ui.rangeMismatch"); return; }
        PairNote = L.T(a.Range is null ? "ui.pairUnverified" : "ui.pairVerified");
        if (a.Start is not { } sa || b.Start is not { } sb) { PairNote = L.F("measure.limit", McpAudioAnalysis.MaxSeconds); return; }
        // Oynatma ölçümden bağımsız: sunucu yoksa da A/B dinlenir, yalnız eşleme olmaz.
        Load(a, b, sa, sb);
        await RunAsync(async () =>
        {
            var seconds = Math.Min(McpAudioAnalysis.MaxSeconds, Math.Max(0.5, _s.Player.Mixer?.Duration.TotalSeconds ?? McpAudioAnalysis.DefaultSeconds));
            var c = await _s.Analysis.CompareAsync(a.Path, b.Path, sa, sb, seconds, default);
            Comparison = c;
            (a.Report, b.Report) = (c.A, c.B);
            Deltas.Clear();
            Deltas.Add(new("LUFS", Num(c.LufsDelta, true), c.Match.Available ? Num(0, true) : "–"));
            Deltas.Add(new("True peak", Num(c.TruePeakDelta, true), c.Match.Available && c.TruePeakDelta is { } tp && c.LufsDelta is { } l ? Num(tp - l, true) : "–"));
            Deltas.Add(new("RMS", Num(c.RmsDelta, true), c.Match.Available && c.RmsDelta is { } r && c.LufsDelta is { } l2 ? Num(r - l2, true) : "–"));
            foreach (var x in c.Bands) Deltas.Add(new(L.T("band." + x.Name), Num(x.Raw, true), Num(x.Matched, true)));
            Status = L.T("ui.compared");
        });
        ApplyMatch();
    }

    public static bool RangesAgree(MusicalRange? a, MusicalRange? b) => a is null ? b is null : b is not null && a.Matches(b);

    private void ClearComparison()
    {
        Comparison = null;
        Deltas.Clear();
        MatchNote = "";
        if (HasPair) { _s.Player.Unload(); IsLoaded = HasPair = IsPlaying = PlaysB = false; }
    }

    private double _beatAt = double.NaN;
    /// <summary>Çalan kaydın vuruş konumu. Yalnız Live'dan aralığıyla alınmış kayıtta bilinir.</summary>
    public double? Beat => double.IsNaN(_beatAt) || _s.Player.Mixer is not { } m ? null : _beatAt + m.Position.TotalSeconds * BeatTempo / 60;
    public double BeatTempo { get; private set; }

    private void Load(AudioItem a, AudioItem? b, double startA, double startB)
    {
        try
        {
            _s.Player.Load(new(a.Path, startA), b is null ? null : new(b.Path, startB), LoudnessMatch.None(""));
            IsPlaying = false;
            PlaysB = false;
            HasPair = b is not null;
            IsLoaded = true;
            Duration = Math.Max(0.1, _s.Player.Mixer!.Duration.TotalSeconds);
            NowPlaying = b is null ? a.Label : L.T("ui.abLoaded");
            (_beatAt, BeatTempo) = a.Range is { } r ? (r.StartBeat + startA * r.Tempo / 60, r.Tempo) : (double.NaN, 0);
            Tick();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or ArgumentException) { IsLoaded = HasPair = false; Status = e.Message; }
    }

    public void Retranslate()
    {
        foreach (var r in Roles) r.Retranslate();
        foreach (var i in Items) i.Retranslate();
        Status = Items.Count == 0 ? L.T("ui.audioEmpty") : "";
        PairNote = "";
        if (HasPair) NowPlaying = L.T("ui.abLoaded");
        ShowReport();
        ApplyMatch();
        OnPropertyChanged(string.Empty);
    }

    private void ApplyMatch()
    {
        if (!HasPair || _s.Player.Mixer is not { } m) return;
        var match = Comparison?.Match ?? LoudnessMatch.None(L.T("ab.matchUnavailable"));
        m.SetMatch(MatchLoudness ? match : LoudnessMatch.None(""));
        MatchNote = MatchLoudness ? match.Note : L.T("ui.matchOff");
    }

    [RelayCommand]
    private void PlaySelected()
    {
        if (Selected is not { } i) return;
        Load(i, null, 0, 0);
        TogglePlay();
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!IsLoaded) return;
        try
        {
            if (IsPlaying) _s.Player.Pause(); else _s.Player.Play();
            IsPlaying = !IsPlaying;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { Status = L.F("ui.noOutput", e.Message); }
    }

    public void StopPlayback() { _s.Player.Pause(); IsPlaying = false; }
    [RelayCommand] private void PlayA() => PlaysB = false;
    [RelayCommand] private void PlayB() => PlaysB = HasPair;

    [RelayCommand]
    private void Remove(AudioItem i)
    {
        // Yalnız listeden çıkar; dosya diskte kalır.
        if (IsLoaded) { _s.Player.Unload(); IsLoaded = HasPair = IsPlaying = false; }
        ClearComparison();
        Items.Remove(i);
        Selected = Items.LastOrDefault();
    }

    public void Tick()
    {
        if (_s.Player.Mixer is not { } m) return;
        _ticking = true;
        Position = m.Position.TotalSeconds;
        _ticking = false;
        PositionText = $"{m.Position:m\\:ss} / {m.Duration:m\\:ss}";
    }

    private async Task<bool> RunAsync(Func<Task> work)
    {
        if (IsMeasuring) return false;
        IsMeasuring = true;
        try
        {
            Status = L.T("ui.measuring");
            if (!await _s.Connection.EnsureServerAsync(default)) { Status = L.T("measure.noServer") + " " + _s.Connection.Status.ServerDetail; return false; }
            await work();
            return true;
        }
        catch (OperationCanceledException) { Status = L.T("exec.stopped"); return false; }
        catch (Exception e) when (e is LiveToolException or McpException or InvalidOperationException) { Status = L.F("ui.measureFailed", e.Message); return false; }
        finally { IsMeasuring = false; ShowReport(); Measured?.Invoke(); }
    }

    private void ShowReport()
    {
        Metrics.Clear();
        Bands.Clear();
        MeasuredRange = ScanText = "";
        if (Selected is not { Report: { } r } item) return;
        MeasuredRange = $"{item.Source.FileName} · {r.RangeText}";
        foreach (var m in Rows(r)) Metrics.Add(m);
        foreach (var b in r.Bands) Bands.Add(new(L.T("band." + b.Name), $"{b.LowHz}–{b.HighHz} Hz", b.Dbfs is null ? L.T("ui.notMeasured") : $"{Num(b.Dbfs)} dBFS", b.Dbfs is { } v ? Math.Clamp((v + 80) / 80, 0, 1) : 0));
        if (item.Scan is { } s) ScanText = Describe(s);
    }

    public static string Describe(FileScan s)
    {
        var head = s.MaxTruePeak is { } tp ? L.F("ui.scanPeak", Num(tp), Num(-tp)) : L.T("ui.silent");
        var loud = s.Sections.Count > 1 ? L.F("ui.scanLoud", Num(s.LowestLufs), Num(s.HighestLufs), s.Sections.Count) : L.F("ui.scanLoudOne", Num(s.HighestLufs));
        return head + " " + loud + (s.CoversWholeFile ? "" : " " + L.T("ui.scanPartial"));
    }

    private static IEnumerable<MetricRow> Rows(AudioReport r)
    {
        yield return new(r.LufsLabel, Num(r.Lufs), "LUFS");
        yield return new(L.T("metric.shortTerm"), Num(r.ShortTermMax), "LUFS");
        yield return new(L.T("metric.truePeak"), Num(r.TruePeak), "dBTP");
        yield return new("RMS", Num(r.Rms), "dBFS");
        yield return new(L.T("metric.crest"), Num(r.Crest), "dB");
        yield return new(L.T("metric.fullScale"), r.FullScaleSamples is { } f ? f.ToString("0", L.Culture) : L.T("ui.notMeasured"), L.T("ui.samples"));
        yield return new(L.T("metric.correlation"), r.Channels < 2 ? L.T("metric.mono") : Num(r.Correlation), "");
        yield return new(L.T("metric.width"), r.Channels < 2 ? L.T("metric.mono") : Num(r.Width), "");
    }

    public static string Num(double? v, bool sign = false) => v is { } x ? x.ToString(sign ? "+0.00;−0.00;0.00" : "0.00", L.Culture) : L.T("ui.notMeasured");
}
