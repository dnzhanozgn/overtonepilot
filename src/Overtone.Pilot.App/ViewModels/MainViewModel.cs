using System.Collections.ObjectModel;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;
using Overtone.Pilot.Core.Screen;

namespace Overtone.Pilot.App.ViewModels;

public enum Pane { Audio, History, Library }

public enum StartAction { Connect, Inspect, OpenWav }

public sealed record AttachedFrame(CapturedWindow Window, ScreenFrame Frame, Func<int, int, byte[]> Mark);

public sealed class HistoryItem
{
    public HistoryItem(JournalEntry e)
    {
        (Id, Time, CanUndo, Note, Target) = (e.Id, e.Time, e.CanUndo, e.Note, e.Target.Describe());
        Change = $"{PlanStep.Format(e.OldValue)}{(e.OldDisplay is { } o ? $" ({o})" : "")}  →  {e.RequestedDisplay ?? PlanStep.Format(e.RequestedValue ?? double.NaN)}";
        Detail = Describe(e.Time, e.Set, e.Kept, e.Status);
    }

    /// <summary>Araç planının bir adımı. Adımlar birbirine dayandığı için geri alma plan kartından, bütün olarak yapılır.</summary>
    public HistoryItem(ActionRecord r) => (Id, Time, Note, Target, Change, Detail) = (r.Id, r.Time, r.Note, r.Title, r.Detail, Describe(r.Time, r.Set, r.Kept, r.Status));

    private static string Describe(DateTimeOffset t, SetIdentity s, bool kept, JournalStatus x) => $"{t.LocalDateTime:g} · {(string.IsNullOrEmpty(s.Name) ? L.T("status.unsavedSet") : s.Name)} · {L.T(kept ? "journal.Kept" : "journal." + x)}";

    public string Id { get; }
    public DateTimeOffset Time { get; }
    public string Target { get; }
    public string Change { get; }
    public string Detail { get; }
    public string? Note { get; }
    public bool CanUndo { get; }
}

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly PilotServices _s;
    private readonly PilotAssistant _assistant;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _work;
    private RecordItem? _recording;
    private PlanExecutor? _executor;
    private ActionRunner? _runner;
    private readonly ActionJournal _actions;
    private LiveGateway? _executorGateway;
    private string? _lastPlan;
    private IReadOnlyList<string> _results = [];
    private IReadOnlyList<string> _lastBatch = [];
    private string? _scope, _setPath, _sectionWord, _reportedSet;
    private bool _sectionPickedByHand;

    /// <summary>9877'yi dinleyen süreç var mı? Porta bağlanmaz, yalnız işletim sistemi tablosuna bakar.</summary>
    public Func<bool> BridgeListening { get; init; } = () => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == 9877);

    public MainViewModel(PilotServices s)
    {
        _s = s;
        _assistant = new(s.Model, s.Locks);
        Audio = new(s);
        _actions = new(s.Paths.Actions);
        _actions.Changed += () => s.Ui(ShowHistory);
        s.Connection.Changed += () => s.Ui(Sync);
        s.Locks.Changed += () => s.Ui(ShowLocks);
        s.Journal.Changed += () => s.Ui(ShowHistory);
        Audio.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AudioViewModel.SourceText)) OnPropertyChanged(nameof(Audio)); };
        Constraints.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasContext));
        LockedTracks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasContext));
        IsTopmost = s.Settings.Topmost;
        Sync();
        ShowHistory();
        ShowDocuments();
    }

    public AudioViewModel Audio { get; }
    public ObservableCollection<TrackItem> Tracks { get; } = [];
    public ObservableCollection<ChatItem> Chat { get; } = [];
    public ObservableCollection<string> Constraints { get; } = [];
    public ObservableCollection<TrackItem> LockedTracks { get; } = [];
    public ObservableCollection<HistoryItem> History { get; } = [];
    public ObservableCollection<LibraryDocument> Documents { get; } = [];
    public ObservableCollection<Preference> Preferences { get; } = [];
    public ObservableCollection<Section> Sections { get; } = [];

    [ObservableProperty] private string _setName = L.T("status.noSet");
    [ObservableProperty] private string _tempoText = "–";
    [ObservableProperty] private string _meterText = "–";
    [ObservableProperty] private string _serverText = "", _liveText = "", _setText = "";
    [ObservableProperty] private bool _serverOk, _liveOk, _setOk;
    [ObservableProperty] private string _draft = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasContext))] private string _goal = "";
    [ObservableProperty] private string _trackFilter = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SectionText), nameof(SectionButton))] private Section? _section;
    [ObservableProperty] private string _firstBar = "", _lastBar = "", _sectionError = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsInspectMode), nameof(ModeText))] private bool _isPlanMode = true;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private bool _isTopmost;
    [ObservableProperty] private bool _isCompact;
    [ObservableProperty] private bool _leftOpen;
    [ObservableProperty] private bool _rightOpen;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PaneTitle), nameof(IsAudioPane), nameof(IsHistoryPane), nameof(IsLibraryPane))] private Pane _pane;
    [ObservableProperty] private string _statusText = "", _statusDetail = "";
    [ObservableProperty] private StartAction _start = StartAction.Connect;
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFrame), nameof(FrameText))] private AttachedFrame? _frame;
    [ObservableProperty] private bool _hasRights;
    [ObservableProperty] private string _libraryStatus = "";
    [ObservableProperty] private string _newPreference = "";
    [ObservableProperty] private Preference? _editedPreference;
    [ObservableProperty] private string _assetNotice = "";

    // Elle adım formu
    [ObservableProperty] private bool _manualOpen;
    [ObservableProperty] private TrackItem? _manualTrack;
    [ObservableProperty] private int _manualKind = 1;
    [ObservableProperty] private string _manualValue = "", _manualCurrent = "", _manualError = "";
    [ObservableProperty] private DeviceRef? _manualDevice;
    [ObservableProperty] private DeviceParameter? _manualParameter;
    public ObservableCollection<DeviceRef> ManualDevices { get; } = [];
    public ObservableCollection<DeviceParameter> ManualParameters { get; } = [];

    public bool IsInspectMode { get => !IsPlanMode; set => IsPlanMode = !value; }
    public string ModeText => L.T(IsPlanMode ? "ui.modePlanHint" : "ui.modeInspectHint");
    public string PaneTitle => L.T(Pane switch { Pane.Audio => "ui.panel", Pane.History => "ui.tabHistory", _ => "ui.tabLibrary" });
    public bool IsAudioPane => Pane == Pane.Audio;
    public bool IsHistoryPane => Pane == Pane.History;
    public bool IsLibraryPane => Pane == Pane.Library;
    public string SectionButton => Section?.Label ?? L.T("ui.pickSection");
    public bool HasContext => Goal.Length > 0 || Constraints.Count > 0 || LockedTracks.Count > 0;
    public string SectionText => Section?.Label ?? L.T("ui.noSection");
    public bool HasFrame => Frame is not null;
    public string FrameText => Frame is { } f ? L.F("ui.frameAttached", f.Frame.WindowTitle) : "";
    public bool HasModel => _s.Model.HasKey;
    public string ModelText => HasModel ? _s.Settings.Model : L.T("ui.noKey");
    /// <summary>Açılışta tek dokunuşla gönderilen istekler.</summary>
    public IReadOnlyList<string> Prompts { get; } = [L.T("ui.try1"), L.T("ui.try2"), L.T("ui.try3")];
    public string StartText => L.T("ui.start" + Start);
    public IReadOnlyList<FeatureState> Features => _s.Connection.Features;
    public PilotServices Services => _s;
    private string ProjectKey => _s.Connection.Session is { } s ? s.FilePath ?? s.SetName ?? "" : "";

    partial void OnTrackFilterChanged(string value) { foreach (var t in Tracks) t.Filter(value); }
    partial void OnIsTopmostChanged(bool value) { _s.Settings.Topmost = value; SaveSettings(); }
    partial void OnStartChanged(StartAction value) => OnPropertyChanged(nameof(StartText));
    partial void OnIsBusyChanged(bool value) => RefreshCards();
    partial void OnIsPlanModeChanged(bool value) => RefreshCards();
    private void RefreshCards() { foreach (var p in Chat.OfType<ProposalItem>()) p.RefreshCommands(); }

    public void SaveSettings()
    {
        try { _s.Settings.Save(_s.Paths.Settings); } catch (IOException e) { _s.Log.Write("settings: " + e.Message); }
        OnPropertyChanged(nameof(HasModel));
        OnPropertyChanged(nameof(ModelText));
    }

    // ---- Bağlantı ----

    public async Task PollAsync()
    {
        var first = true;
        while (!_life.IsCancellationRequested)
        {
            try
            {
                // Live kapalıyken her çağrı sunucuyu uzun süre meşgul eder. Kapalı olduğu belliyse yalnız sunucu hazır tutulur.
                if (!IsBusy && !Audio.IsMeasuring && _recording is null)
                {
                    if (BridgeListening()) await _s.Connection.RefreshAsync(_life.Token);
                    else if (_s.Connection.Status.Live == LiveState.Connected) await _s.Connection.RefreshAsync(_life.Token);
                    else if (first) await _s.Connection.EnsureServerAsync(_life.Token);
                }
                first = false;
                await Task.Delay(_s.Connection.Status.Live == LiveState.Connected ? 3000 : 6000, _life.Token);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (LiveInstallation.FindServer(_s.Settings.ServerPath) is null)
        {
            if (_s.Dialogs.PickServer() is not { } path) return;
            _s.Settings.ServerPath = path;
            SaveSettings();
        }
        await RunAsync(L.T("ui.connecting"), async ct =>
        {
            if (!await _s.Connection.RefreshAsync(ct)) Say(TextKind.Error, _s.Connection.Status is { Server: ServerState.Ready } x ? x.LiveDetail : _s.Connection.Status.ServerDetail);
        });
    }

    private void Sync()
    {
        var c = _s.Connection;
        (ServerText, LiveText, SetText) = (c.Status.ServerDetail, c.Status.LiveDetail, c.Status.SetDetail);
        (ServerOk, LiveOk, SetOk) = (c.Status.Server == ServerState.Ready, c.Status.Live == LiveState.Connected, c.Status.Set == SetState.Open);
        StatusDetail = string.Join("\n", ServerText, LiveText, SetText);
        StatusText = !ServerOk ? ServerText : !LiveOk ? L.T(c.Status.Live == LiveState.BridgeOutdated ? "ui.bridgeOld" : "ui.liveOff")
            : c.Session is { } o ? $"{(string.IsNullOrEmpty(o.SetName) ? L.T("status.unsavedSet") : o.SetName)}  ·  {o.Tempo.ToString("0.##", L.Culture)} BPM  ·  {o.Numerator}/{o.Denominator}" : SetText;
        OnPropertyChanged(nameof(Features));
        Start = SetOk ? StartAction.Inspect : c.Status.Server == ServerState.Ready && !BridgeListening() ? StartAction.OpenWav : StartAction.Connect;
        if (c.Session is not { } s || c.Snapshot is not { } n)
        {
            if (!SetOk) { Tracks.Clear(); Sections.Clear(); SetName = c.Status.SetDetail; TempoText = MeterText = "–"; _reportedSet = null; }
            return;
        }
        SetName = string.IsNullOrEmpty(s.SetName) ? L.T("status.unsavedSet") : s.SetName;
        TempoText = s.Tempo.ToString("0.##", L.Culture);
        MeterText = $"{s.Numerator}/{s.Denominator}";
        SyncTracks(s, n);
        var sections = (s.LoopLength > 0 ? new[] { Section.FromLoop(s) } : []).Concat(SectionResolver.FromLocators(s)).ToList();
        if (!sections.SequenceEqual(Sections)) { Sections.Clear(); foreach (var x in sections) Sections.Add(x); }
        if (_reportedSet != ProjectKey) { _reportedSet = ProjectKey; ShowPreferences(); }
    }

    private void SyncTracks(SessionInfo s, Snapshot n)
    {
        if (_scope != n.Scope)
        {
            // Set yeniden yüklenince kimlikler değişir. Aynı dosyaysa kilitler adla, gerekirse fazladan, geri kurulur.
            var names = Tracks.Where(t => t.IsLocked).Select(t => t.RawName).ToHashSet();
            var before = _s.Locks.All;
            if (_scope is not null)
            {
                foreach (var id in before) _s.Locks.Set(id, false);
                if (_setPath == s.FilePath) foreach (var t in n.Tracks.Where(t => names.Contains(t.Name))) _s.Locks.Set(t.Id, true);
                if (before.Count > 0) Say(TextKind.Note, L.T(_setPath == s.FilePath ? "ui.locksRestored" : "ui.locksCleared"));
                Section = null;
            }
            (_scope, _setPath) = (n.Scope, s.FilePath);
            Tracks.Clear();
        }
        for (var i = 0; i < n.Tracks.Count; i++)
        {
            var t = n.Tracks[i];
            var at = Tracks.ToList().FindIndex(x => x.Id == t.Id);
            if (at < 0) Tracks.Insert(i, new TrackItem(t.Id, _s.Locks)); else if (at != i) Tracks.Move(at, i);
            Tracks[i].Update(t, n);
            Tracks[i].Filter(TrackFilter);
        }
        while (Tracks.Count > n.Tracks.Count) Tracks.RemoveAt(Tracks.Count - 1);
        ShowLocks();
    }

    private void ShowLocks()
    {
        var now = Tracks.Where(t => t.IsLocked).ToList();
        if (now.SequenceEqual(LockedTracks)) return;
        LockedTracks.Clear();
        foreach (var t in now) LockedTracks.Add(t);
    }

    [RelayCommand] private void Unlock(TrackItem t) => t.IsLocked = false;

    // ---- Sohbet ----

    private void Say(TextKind kind, string text) => Add(new TextItem(kind, text));
    private void Add(ChatItem i) { Chat.Add(i); IsEmpty = false; }

    [RelayCommand]
    private Task StartAsync() => Start switch
    {
        StartAction.Connect => ConnectAsync(),
        StartAction.Inspect => InspectAsync(),
        _ => OpenAudioAsync(),
    };

    [RelayCommand]
    private Task TryAsync(string text) { Draft = text; return SendAsync(); }

    [RelayCommand]
    private async Task SendAsync()
    {
        var text = Draft.Trim();
        if (text.Length == 0) return;
        var command = PilotAssistant.Command(text);
        if (IsBusy && command != LocalCommand.Stop) { BusyText = L.T("ui.waitOrStop"); return; }
        Draft = "";
        Say(TextKind.User, text);
        if (command == LocalCommand.Stop) Stop();
        else if (command == LocalCommand.Undo) await UndoAsync(_lastBatch, Chat.OfType<ProposalItem>().LastOrDefault(p => p.Batch == _lastPlan), _lastPlan);
        else await ContinueAsync(text);
    }

    private async Task ContinueAsync(string text)
    {
        if (PilotAssistant.NeedsAudioFile(text) && !await MeasureForAsync(text)) return;
        if (AskDuplicate(text)) return;
        if (_s.Connection.Session is { } s && !PilotAssistant.NeedsAudioFile(text))
        {
            var r = SectionResolver.Resolve(text, s);
            if (r.Match == SectionMatch.Resolved) (Section, _sectionWord, _sectionPickedByHand) = (r.Section, r.Mentioned, false);
            else if (r.Match == SectionMatch.Ambiguous)
            {
                if (_sectionPickedByHand && Section is not null) (_sectionWord, _sectionPickedByHand) = (r.Mentioned, false);
                else if (Section is null || _sectionWord != r.Mentioned) { AskSection(text, r, s); return; }
            }
        }
        if (!HasModel) { if (!PilotAssistant.NeedsAudioFile(text)) AskKey(text); return; }

        var input = BuildInput(text);
        var payload = PayloadBuilder.Build(input);
        if (_s.Settings.ConfirmCloudSummary || input.Screen is not null)
            Add(new PayloadItem(payload, _s.Settings.Model, yes => yes ? AskModelAsync(input, payload) : Task.CompletedTask));
        else await AskModelAsync(input, payload);
    }

    /// <summary>Anahtar eklenince istek yeniden yazdırılmadan sürer.</summary>
    private void AskKey(string text) => Add(new ChoiceItem(L.T("ui.noKeyHelp"), [new(L.T("ui.addKey"), "", async () => { OpenSettings(); if (HasModel) await ContinueAsync(text); })]));

    public TurnInput BuildInput(string text)
    {
        var c = _s.Connection;
        var measured = Audio.Items.Where(i => i.Report is not null).Select(i => (i.Source, i.Report!)).ToList();
        return new(text, IsPlanMode && !PilotAssistant.ForbidsWriting(text) ? PilotMode.Plan : PilotMode.Inspect, c.Session, c.Snapshot, Section,
            [.. Tracks.Where(t => t.IsSelected).Select(t => t.Id)], _s.Locks.All, measured, Audio.Comparison, _s.Library.Search(text + " " + Goal),
            [.. Preferences.Select(p => p.Text)], Goal, [.. Constraints], Frame?.Frame) { LastResults = _results };
    }

    private async Task AskModelAsync(TurnInput input, CloudPayload payload)
    {
        if (IsBusy) { Say(TextKind.Note, L.T("ui.waitOrStop")); return; }
        var frame = Frame;
        Frame = null;
        await RunAsync(L.T("ui.thinking"), async ct =>
        {
            var sent = new Progress<ToolRead>(r =>
            {
                if (Chat.LastOrDefault() is not ReadItem group) Add(group = new());
                group.Add(r);
            });
            var r = await _assistant.AskAsync(input, payload, _s.Connection.Session is null ? null : _s.Connection.Gateway, _s.Connection.Features, sent, ct);
            if (ReferenceEquals(input.LastResults, _results)) _results = [];
            if (r.Goal.Length > 0) Goal = r.Goal;
            foreach (var k in r.Constraints.Where(k => !Constraints.Contains(k, StringComparer.CurrentCultureIgnoreCase))) Constraints.Add(k);
            if (r.Reply.Length > 0) Say(TextKind.Pilot, r.Reply);
            if (r.SectionQuestion is { } q && _s.Connection.Session is { } s) AskSection(input.Message, new(SectionMatch.Ambiguous, null, null, []), s, q);
            ShowProposals(r.Options, input.Passages);
            if (r.ScreenAction is { } a && frame is not null) AskScreen(frame, a);
        });
    }

    private void ShowProposals(IReadOnlyList<PreparedProposal> options, IReadOnlyList<Passage> passages)
    {
        foreach (var old in Chat.OfType<ProposalItem>().Where(p => p.State == ProposalState.Open)) old.State = ProposalState.Superseded;
        var n = 0;
        foreach (var o in options)
            Add(new ProposalItem(this, o, ++n, Section, [.. o.Proposal.Sources.Select(id => passages.FirstOrDefault(p => p.SourceId == id)).OfType<Passage>().Select(p => $"{p.Citation}: {p.Text}")]));
    }

    private void AskSection(string text, SectionResolution r, SessionInfo s, string? question = null)
    {
        async Task Use(Section x) { (Section, _sectionWord) = (x, r.Mentioned); await ContinueAsync(text); }
        var choices = new List<Choice>();
        foreach (var c in r.Candidates) choices.Add(new(c.Label, L.F("section.bars", BarMath.BeatToBar(c.StartBeat, s.BeatsPerBar), BarMath.BeatToBar(c.EndBeat, s.BeatsPerBar) - 1), () => Use(c)));
        if (s.LoopLength > 0) { var loop = Section.FromLoop(s); choices.Add(new(L.T("ui.useLoop"), loop.Label, () => Use(loop))); }
        Add(new ChoiceItem(question ?? L.F("section.ambiguous", r.Mentioned), choices, (a, b) => Use(BarMath.FromBars(a, b, s.BeatsPerBar))));
    }

    /// <summary>İletide adı geçen ve sette birden çok kez bulunan kanal için hangisi olduğunu sorar.</summary>
    private bool AskDuplicate(string text)
    {
        if (_s.Connection.Snapshot is not { } n) return false;
        var words = TextFold.Fold(text).Split([' ', ',', '.', '\'', '’', '?', '!'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var group in n.Tracks.Where(n.IsDuplicate).GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = TextFold.Fold(group.Key);
            if (name.Length < 3 || !words.Any(w => Common(w, name) >= Math.Max(3, name.Length - 1))) continue;
            if (Tracks.Any(t => t.IsSelected && group.Any(g => g.Id == t.Id))) continue;
            Add(new ChoiceItem(L.F("ui.whichTrack", group.Key), [.. group.Select(g => new Choice(n.DisplayName(g), string.Join(", ", g.Devices), async () =>
            {
                if (Tracks.FirstOrDefault(t => t.Id == g.Id) is { } item) item.IsSelected = true;
                await ContinueAsync(text);
            }))]));
            return true;
        }
        return false;

        static int Common(string a, string b) { var i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++; return i; }
    }

    /// <summary>Yalnız eldeki ses dosyasını ölçer. Dosya yoksa bounce ister; Live'da kayıt başlatmaz.</summary>
    private async Task<bool> MeasureForAsync(string text)
    {
        if ((Audio.Selected ?? Audio.Items.LastOrDefault()) is not { } item)
        {
            Add(new ChoiceItem(L.T("ui.needBounce"), [new(L.T("ui.startOpenWav"), "", async () => { if (await OpenAudioAsync()) await ContinueAsync(text); })]));
            return false;
        }
        if (item.Scan is null)
        {
            var ok = false;
            await RunAsync(L.T("ui.measuring"), async ct => ok = await Audio.ScanAsync(item, ct));
            if (!ok) { Say(TextKind.Error, Audio.Status); return false; }
        }
        Say(TextKind.Pilot, $"{item.Source.FileName}: {AudioViewModel.Describe(item.Scan!)} {L.F("ui.scanCrest", AudioViewModel.Num(item.Scan!.Sections.Max(r => r.Crest)))}");
        return true;
    }

    [RelayCommand]
    private Task InspectAsync() => RunAsync(L.T("ui.inspecting"), async ct =>
    {
        if (!await _s.Connection.RefreshAsync(ct) || _s.Connection is not { Session: { } s, Snapshot: { } n, Gateway: { } g }) { Say(TextKind.Error, _s.Connection.Status.LiveDetail); return; }
        var b = new StringBuilder();
        b.AppendLine(L.F("inspect.head", SetName, s.Tempo, MeterText, n.Tracks.Count, n.Returns.Count));
        if (s.LoopLength > 0) b.AppendLine(Section.FromLoop(s).Label + (s.LoopEnabled ? "" : " " + L.T("inspect.loopOff")));
        b.AppendLine(s.Locators.Count > 0 ? L.F("inspect.locators", string.Join(", ", s.Locators.OrderBy(l => l.Time).Select(l => $"{l.Name} ({BarMath.BeatToBar(l.Time, s.BeatsPerBar):0.##})"))) : L.T("inspect.noLocators"));
        int clips = 0, with = 0;
        foreach (var t in n.Tracks)
        {
            BusyText = L.F("inspect.reading", t.Index + 1, n.Tracks.Count);
            var c = await g.GetArrangementAsync(t.Index, ct);
            clips += c.Count;
            if (c.Count > 0) with++;
        }
        b.AppendLine(L.F("inspect.clips", clips, with, n.Tracks.Sum(t => t.SessionClips)));
        if (n.Tracks.Where(n.IsDuplicate).Select(n.DisplayName).ToList() is { Count: > 0 } dup) b.AppendLine(L.F("inspect.duplicates", string.Join("; ", dup)));
        if (n.Tracks.Where(t => t.Armed).Select(n.DisplayName).ToList() is { Count: > 0 } armed) b.AppendLine(L.F("inspect.armed", string.Join(", ", armed)));
        b.Append(L.T("inspect.noSound"));
        Say(TextKind.Pilot, b.ToString());
    });

    // ---- Uygulama, Durdur, Geri al ----

    private PlanExecutor? Executor
    {
        get
        {
            if (_s.Connection.Gateway is not { } g) return null;
            if (!ReferenceEquals(g, _executorGateway)) (_executor, _runner, _executorGateway) = (new(g, g, _s.Journal, _s.Locks, _s.Stop), new(g, _actions, _s.Locks, _s.Stop), g);
            return _executor;
        }
    }

    public bool CanUndo(string id) => _s.Journal.Entries.FirstOrDefault(e => e.Id == id)?.CanUndo == true;

    public bool CanUndoBatch(string batch) => _actions.Items.Any(r => r.Batch == batch && r.CanUndo);

    public async Task ApplyAsync(ProposalItem item)
    {
        if (IsBusy || item.State != ProposalState.Open || item.Prepared.Context is not { } context || !item.P.CanApply || !IsPlanMode) return;
        if (Executor is not { } x) { item.Message = L.T("feature.noLive"); return; }
        // Bu onay yeni bir yetkidir; önceki Durdur'u yalnız o kaldırır.
        _s.Stop.Rearm();
        item.State = ProposalState.Applying;
        foreach (var other in Chat.OfType<ProposalItem>().Where(p => p != item && p.State == ProposalState.Open)) other.State = ProposalState.Superseded;
        var chosen = item.Steps.Where(s => s.IsSelected).ToList();
        ExecutionReport? report = null;
        IReadOnlyList<ActionResult> done = [];
        await RunAsync(L.T("ui.applying"), async ct =>
        {
            // Ayar adımları planın gördüğü sette yapılır; kanal ekleyen eylemler ondan sonra gelir.
            report = chosen.Count == 0 ? new([]) : await x.ApplyAsync(item.P.Title, context, [.. chosen.Select(s => s.Step)], item.Acknowledged, null, ct);
            foreach (var (s, r) in chosen.Zip(report.Results)) (s.Result, s.Failed) = (r.Message, !r.Ok);
            foreach (var s in item.Steps.Where(s => !s.IsSelected)) s.Result = L.T("ui.stepSkipped");
            if (item.Actions.Count == 0 || !report.Completed) return;
            var shown = new Progress<ActionResult>(r => { if (item.Actions.FirstOrDefault(a => a.Step.Id == r.Step.Id) is { } a) (a.Result, a.Failed) = (r.Message, !r.Ok); });
            done = await _runner!.ApplyAsync(item.Batch, item.P.Title, context, [.. item.Actions.Select(a => a.Step)], shown, ct);
        });
        (_lastBatch, _lastPlan) = ([.. chosen.Select(s => s.Step.Id)], item.Batch);
        if (item.Actions.Count > 0) { Finish(item, report, done); return; }
        item.State = report?.Completed == true ? ProposalState.Applied : ProposalState.Partial;
        var text = report is null ? L.T("ui.applyUnknown")
            : report.Completed ? L.T(Audio.Comparison is null ? "ui.appliedNoAudio" : "ui.appliedAudio")
            : L.F("ui.appliedPartial", report.Results.Count(r => r.Ok), report.Results.Count) + (report.Remaining.Any() ? "\n" + L.F("ui.remaining", string.Join("; ", report.Remaining.Select(r => $"{r.Step.Target.Describe()} ({r.Message})"))) : "") + (report.NeedsReplan ? "\n" + L.T("ui.replan") : "");
        item.Message = text;
        item.RefreshCommands();
    }

    private void Finish(ProposalItem item, ExecutionReport? report, IReadOnlyList<ActionResult> done)
    {
        var complete = report?.Completed == true && done.Count == item.Actions.Count && done.All(r => r.Ok);
        _results = [L.F("ui.optionTitle", item.Number, item.P.Title), .. report?.Results.Select(r => $"{r.Step.Target.Describe()}: {r.Message}") ?? [], .. item.Actions.Select((a, i) => $"{a.Title} ({a.Step.Tool}) {a.Step.Detail}: {(done.ElementAtOrDefault(i) is { } r ? $"{r.Outcome}, {r.Message}" : L.T("exec.notRun"))}")];
        item.State = complete ? ProposalState.Applied : ProposalState.Partial;
        var unread = done.Count(r => r.Outcome == ActionOutcome.Accepted);
        item.Message = complete ? L.F("ui.actionsApplied", done.Count + report!.Results.Count) + (unread > 0 ? " " + L.F("ui.actionsAccepted", unread) : "")
            : L.F("ui.appliedPartial", done.Count(r => r.Ok) + (report?.Results.Count(r => r.Ok) ?? 0), item.Actions.Count + (report?.Results.Count ?? 0)) + (done.FirstOrDefault(r => !r.Ok) is { } bad ? $"\n{bad.Step.Title}: {bad.Message}" : "");
        item.RefreshCommands();
    }

    public async Task UndoAsync(IReadOnlyList<string> ids, ProposalItem? card, string? plan = null)
    {
        if (IsBusy) return;
        var open = ids.Where(CanUndo).ToList();
        var actions = plan is not null && CanUndoBatch(plan);
        if (open.Count == 0 && !actions) { Say(TextKind.Note, L.T("ui.nothingToUndo")); return; }
        if (Executor is not { } x) { Say(TextKind.Error, L.T("feature.noLive")); return; }
        await RunAsync(L.T("ui.undoing"), async ct =>
        {
            var results = new List<(string Name, bool Restored, string Message)>();
            if (actions) results.AddRange((await _runner!.UndoAsync(plan!, ct)).Select(r => (r.Record.Title, r.Restored, r.Message)));
            if (open.Count > 0) results.AddRange((await x.UndoAsync(open, ct)).Select(r => (r.Entry.Target.Describe(), r.Restored, r.Message)));
            Say(results.All(r => r.Restored) ? TextKind.Pilot : TextKind.Error, string.Join("\n", results.Select(r => $"{r.Name}: {r.Message}")));
            if (card is not null && results.All(r => r.Restored)) card.State = ProposalState.Undone;
            card?.RefreshCommands();
        });
    }

    [RelayCommand] private Task UndoEntryAsync(HistoryItem h) => UndoAsync([h.Id], Chat.OfType<ProposalItem>().LastOrDefault(p => p.Steps.Count == 1 && p.Actions.Count == 0 && p.Steps[0].Step.Id == h.Id));

    public void Keep(ProposalItem item)
    {
        Executor?.Keep(item.Steps.Select(s => s.Step.Id));
        _runner?.Keep(item.Batch);
        item.State = ProposalState.Kept;
    }

    [RelayCommand]
    private void Stop()
    {
        _s.Stop.Stop();
        _work?.Cancel();
        _recording?.Cancellation.Cancel();
        Audio.StopPlayback();
        Say(TextKind.Note, L.T(_recording is not null ? "ui.stoppedRecording" : "ui.stopped"));
    }

    private void ShowHistory()
    {
        History.Clear();
        foreach (var h in _s.Journal.Entries.Select(e => new HistoryItem(e)).Concat(_actions.Items.Select(r => new HistoryItem(r))).OrderByDescending(h => h.Time).Take(200)) History.Add(h);
    }

    // ---- Bölüm ----

    [RelayCommand]
    private void PickSection(Section? s) { Section = s; _sectionPickedByHand = s is not null; SectionError = ""; }

    [RelayCommand]
    private void PickBars()
    {
        if (_s.Connection.Session is not { } s) { SectionError = L.T("feature.noLive"); return; }
        if (!int.TryParse(FirstBar, out var a) || !int.TryParse(LastBar, out var b) || a < 1 || b < a) { SectionError = L.T("section.invalidBars"); return; }
        PickSection(BarMath.FromBars(a, b, s.BeatsPerBar));
    }

    [RelayCommand] private void RemoveConstraint(string c) => Constraints.Remove(c);
    [RelayCommand] private void ToggleLeft() { LeftOpen = !LeftOpen; if (LeftOpen && IsCompact) RightOpen = false; }
    [RelayCommand] private void ShowPane(string which) { var p = (Pane)int.Parse(which); if (RightOpen && Pane == p) RightOpen = false; else Open(p); }
    [RelayCommand] private void ClosePane() => RightOpen = false;
    private void Open(Pane p) { Pane = p; RightOpen = true; if (IsCompact) LeftOpen = false; }
    [RelayCommand] private void OpenSettings() { _s.Dialogs.OpenSettings(); SaveSettings(); }
    [RelayCommand] private void OpenScreen() => _s.Dialogs.OpenScreen();
    [RelayCommand] private void RemoveFrame() => Frame = null;

    [RelayCommand]
    private void NewChat()
    {
        if (IsBusy) return;
        Chat.Clear();
        Constraints.Clear();
        Goal = "";
        _sectionWord = null;
        _s.Model.ResetConversation();
        IsEmpty = true;
    }

    // ---- Ses ve kayıt ----

    [RelayCommand]
    private async Task<bool> OpenAudioAsync() => _s.Dialogs.PickAudio() is { } path && await DropAudioAsync(path);

    public async Task<bool> DropAudioAsync(string path)
    {
        if (Audio.Add(new(path, AudioRole.File, Path.GetFileName(path))) is not { } item) { Say(TextKind.Error, Audio.Status); return false; }
        Open(Pane.Audio);
        if (!Audio.IsMeasuring) await Audio.MeasureAsync(item, _life.Token);
        return true;
    }

    public async Task DropAsync(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            var ext = Path.GetExtension(p).ToLowerInvariant();
            if (ext is ".wav" or ".aif" or ".aiff" or ".flac" or ".mp3") await DropAudioAsync(p);
            else if (ext is ".pdf" or ".md" or ".markdown" or ".txt") { Open(Pane.Library); await AddDocumentsAsync([p]); }
            else Say(TextKind.Note, L.F("ui.dropUnsupported", Path.GetFileName(p)));
        }
    }

    [RelayCommand] private Task RecordBeforeAsync() => PrepareRecordingAsync(AudioRole.Before);
    [RelayCommand] private Task RecordAfterAsync() => PrepareRecordingAsync(AudioRole.After);

    private Task PrepareRecordingAsync(AudioRole role) => RunAsync(L.T("ui.recordPreparing"), async ct =>
    {
        if (Section is not { } section) { Say(TextKind.Note, L.T("ui.recordNeedsSection")); return; }
        if (_s.Connection is not { Session: not null, Gateway: { } g }) { Say(TextKind.Note, L.T("ui.recordNoLive")); return; }
        // B, A ile aynı aralığı kapsamak zorunda.
        if (role == AudioRole.After && Audio.Items.FirstOrDefault(i => i.Role == AudioRole.Before)?.Range is { } a && (Math.Abs(a.StartBeat - section.StartBeat) > 1e-6 || Math.Abs(a.EndBeat - section.EndBeat) > 1e-6))
        {
            Say(TextKind.Note, L.T("ui.rangeMismatch"));
            return;
        }
        Add(new RecordItem(await new RecordingService(g).PrepareAsync(section, _s.Connection.Features, ct), role, RecordAsync));
    });

    private async Task RecordAsync(RecordItem item)
    {
        if (_recording is not null || IsBusy || _s.Connection.Gateway is not { } g) { item.Message = L.T("ui.waitOrStop"); return; }
        _recording = item;
        item.IsRecording = true;
        try
        {
            await RunAsync(L.T("ui.recording"), async _ =>
            {
                var r = await new RecordingService(g).RecordAsync(item.Plan.Section, item.Role, _s.Connection.Features, true, new Progress<double>(p => item.Progress = p), item.Cancellation.Token);
                item.Message = r.Message + (r.RawPath is null ? "" : " " + L.F("ui.rawKept", Path.GetFileName(r.RawPath)));
                foreach (var p in r.CleanupProblems) item.Problems.Add(p);
                if (r.CleanupProblems.Count == 0) item.Message += " " + L.T("ui.cleanupOk");
                if (r.Source is not null) { Audio.Add(r.Source); Open(Pane.Audio); }
            });
        }
        finally { item.IsRecording = false; _recording = null; }
    }

    // ---- Elle adım ----

    partial void OnManualTrackChanged(TrackItem? value) => _ = LoadManualAsync();
    partial void OnManualKindChanged(int value) => _ = LoadManualAsync();
    partial void OnManualDeviceChanged(DeviceRef? value) => _ = LoadParametersAsync();
    partial void OnManualParameterChanged(DeviceParameter? value) { if (value is { } p) ManualCurrent = L.F("ui.manualCurrentRange", PlanStep.Format(p.Value) + (p.Display is { } d ? $" ({d})" : ""), PlanStep.Format(p.Min), PlanStep.Format(p.Max)); }

    private async Task LoadManualAsync()
    {
        (ManualCurrent, ManualError) = ("", "");
        ManualDevices.Clear();
        if (ManualTrack is not { } t || _s.Connection.Gateway is not { } g) return;
        try
        {
            var d = await g.GetTrackAsync(t.Index, _life.Token);
            if (ManualTrack != t) return;
            foreach (var x in d.Devices) ManualDevices.Add(x);
            ManualCurrent = ManualKind switch
            {
                0 => L.F("ui.manualCurrentRange", PlanStep.Format(d.Volume), 0, 1),
                1 => L.F("ui.manualCurrentRange", PlanStep.Format(d.Pan), -1, 1),
                2 => L.F("ui.manualCurrentRange", d.Mute ? 1 : 0, 0, 1),
                _ => "",
            };
        }
        catch (Exception e) when (e is LiveToolException or McpException or OperationCanceledException) { ManualError = e.Message; }
    }

    private async Task LoadParametersAsync()
    {
        ManualParameters.Clear();
        if (ManualTrack is not { } t || ManualDevice is not { } d || _s.Connection.Gateway is not { } g) return;
        try { foreach (var p in (await g.GetDeviceParametersAsync(t.Index, d.Index, null, _life.Token)).Parameters.Where(p => p.Enabled)) ManualParameters.Add(p); }
        catch (Exception e) when (e is LiveToolException or McpException or OperationCanceledException) { ManualError = e.Message; }
    }

    [RelayCommand]
    private Task ProposeManualAsync() => RunAsync(L.T("ui.preparing"), async ct =>
    {
        ManualError = "";
        if (_s.Connection.Gateway is not { } g || ManualTrack is not { } t) { ManualError = L.T("ui.manualNeedsTrack"); return; }
        var text = ManualValue.Trim();
        double? number = double.TryParse(text.Replace(',', '.').Replace('−', '-'), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
        if (text.Length == 0 || number is null && ManualKind != 3) { ManualError = L.T("ui.manualNeedsValue"); return; }
        var step = ManualKind == 3
            ? new DraftStep("device_parameter", t.Id, number, number is null ? text : null, null, ManualDevice?.Index, ManualParameter?.Index, ManualParameter?.Name)
            : new DraftStep(ManualKind switch { 0 => "track_volume", 1 => "track_pan", _ => "track_mute" }, t.Id, number, null);
        var draft = new DraftProposal(L.T("ui.manualTitle"), Goal, SectionText, L.T("ui.manualBasis"), "manual", L.T("ui.manualEffect"), L.T("ui.manualRisk"), L.T("ui.manualVerify"), null, [step], []);
        var (p, context) = await new PlanBuilder(g, _s.Locks).BuildAsync(draft, IsPlanMode, _s.Connection.Features, ct);
        ShowProposals([new(p, context)], []);
        ManualOpen = false;
    });

    // ---- Bilgi tabanı ----

    [RelayCommand] private Task PickDocumentsAsync() => AddDocumentsAsync(_s.Dialogs.PickDocuments());

    private async Task AddDocumentsAsync(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            LibraryStatus = L.F("ui.indexing", Path.GetFileName(p));
            try { var d = await _s.Library.AddAsync(p, HasRights, _life.Token); LibraryStatus = L.F("ui.indexed", d.Title, d.Passages); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { LibraryStatus = e.Message; _s.Log.Write("library: " + e.GetType().Name); }
        }
        ShowDocuments();
    }

    [RelayCommand] private void RemoveDocument(LibraryDocument d) { _s.Library.Remove(d.Id); ShowDocuments(); }
    private void ShowDocuments() { Documents.Clear(); foreach (var d in _s.Library.Documents()) Documents.Add(d); }
    private void ShowPreferences() { Preferences.Clear(); foreach (var p in _s.Library.Preferences(ProjectKey)) Preferences.Add(p); }

    [RelayCommand]
    private void SavePreference()
    {
        if (NewPreference.Trim() is not { Length: > 0 } text) return;
        _s.Library.SavePreference(ProjectKey, text, EditedPreference?.Id);
        (NewPreference, EditedPreference) = ("", null);
        ShowPreferences();
    }

    [RelayCommand] private void EditPreference(Preference p) => (NewPreference, EditedPreference) = (p.Text, p);
    [RelayCommand] private void DeletePreference(Preference p) { _s.Library.DeletePreference(p.Id); if (EditedPreference == p) (NewPreference, EditedPreference) = ("", null); ShowPreferences(); }

    // ---- Ekran ----

    private void AskScreen(AttachedFrame f, ScreenActionDraft a)
    {
        var x = (int)((a.X + 0.5) * f.Window.Bounds.Width / f.Frame.Width);
        var y = (int)((a.Y + 0.5) * f.Window.Bounds.Height / f.Frame.Height);
        Add(new ScreenActionItem(f.Window, x, y, f.Mark(x, y), a, async item =>
        {
            _s.Stop.Rearm();
            await RunAsync(L.T("ui.clicking"), async ct => item.Message = (await new ScreenActions(_s.Screen).ClickAsync(item.Frame, item.X, item.Y, true, () => _s.Stop.IsStopped, ct)).Message);
        }));
    }

    // ---- Ortak ----

    private async Task RunAsync(string text, Func<CancellationToken, Task> work)
    {
        if (IsBusy) { BusyText = L.T("ui.waitOrStop"); return; }
        IsBusy = true;
        BusyText = text;
        _work = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        try { await work(_work.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is ModelException or LiveToolException or McpException or InvalidOperationException or IOException) { Say(TextKind.Error, e.Message); _s.Log.Write(e.GetType().Name + ": " + e.Message); }
        finally { _work.Dispose(); _work = null; IsBusy = false; BusyText = ""; }
    }

    public async ValueTask DisposeAsync()
    {
        _recording?.Cancellation.Cancel();
        // Kayıt sürerken çıkılırsa geçici kanal temizlenmeden sunucu kapatılmaz.
        for (var i = 0; _recording is not null && i < 200; i++) await Task.Delay(100);
        _life.Cancel();
        _s.Player.Dispose();
        await _s.Connection.DisposeAsync();
        _s.Library.Dispose();
    }
}
