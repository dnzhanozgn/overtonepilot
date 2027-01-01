using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Screen;

namespace Overtone.Pilot.App.ViewModels;

public abstract class ChatItem : ObservableObject
{
    /// <summary>Dil değişince kartın kendi metinleri yeniden okunur; konuşmanın kendisi yazıldığı dilde kalır.</summary>
    public void Retranslate() => OnPropertyChanged(string.Empty);
}

public enum TextKind { User, Pilot, Note, Error }

public sealed partial class TextItem(TextKind kind, string text) : ChatItem
{
    public TextKind Kind { get; } = kind;
    /// <summary>Pilot'un yanıtı yazılırken büyür.</summary>
    [ObservableProperty] private string _text = text;
    /// <summary>Yanıtın dayandığı kitaplar; ayrıntısı üstünde durunca görünür.</summary>
    [ObservableProperty] private string _sources = "", _sourceDetail = "";
    public string Author => L.T(Kind == TextKind.User ? "ui.you" : "ui.pilot");
}

/// <summary>Pilot düşünürken yanıtın geleceği yerde durur ve o an neye baktığını söyler. Tur bitince kalkar.</summary>
public sealed partial class ThinkingItem(string text) : ChatItem
{
    [ObservableProperty] private string _text = text;
}

/// <summary>Bir turda modele giden her şey: özet ve modelin istediği okumalar. Tek satır durur, açılınca tamamı görünür.</summary>
public sealed class ReadItem(string summary) : ChatItem
{
    private readonly List<ToolRead> _reads = [];
    public int Count => _reads.Count;
    public string Title => Count == 0 ? L.T("ui.sentSummary") : L.F("ui.sentReads", Count);
    public string Detail => string.Join("\n\n", _reads.Select(r => $"{r.Tool} {r.Request}\n{r.Result}").Prepend(summary));

    public void Add(ToolRead r)
    {
        _reads.Add(r);
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Detail));
    }
}

public sealed record Choice(string Label, string Detail, Func<Task> Pick);

/// <summary>Bir kez yanıtlanan seçim kartı: bölüm, aynı adlı kanal veya ses dosyası.</summary>
public sealed partial class ChoiceItem(string question, IReadOnlyList<Choice> choices, Func<int, int, Task>? bars = null) : ChatItem
{
    public string Question { get; } = question;
    public IReadOnlyList<Choice> Choices { get; } = choices;
    public bool AsksBars => bars is not null;
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private string _firstBar = "";
    [ObservableProperty] private string _lastBar = "";
    [ObservableProperty] private string _error = "";

    [RelayCommand]
    private async Task PickAsync(Choice c)
    {
        if (!IsOpen) return;
        IsOpen = false;
        await c.Pick();
    }

    [RelayCommand]
    private async Task PickBarsAsync()
    {
        if (!IsOpen || bars is null) return;
        if (!int.TryParse(FirstBar, out var a) || !int.TryParse(LastBar, out var b) || a < 1 || b < a) { Error = L.T("section.invalidBars"); return; }
        IsOpen = false;
        await bars(a, b);
    }
}

public sealed partial class PayloadItem(CloudPayload payload, string model, Func<bool, Task> answer) : ChatItem
{
    public string Preview { get; } = payload.Preview;
    public string Title { get; } = L.F("ui.cloudTitle", model);
    public byte[]? Image => payload.Screen?.Png;
    public bool HasImage => payload.Screen is not null;
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private string _outcome = "";

    [RelayCommand] private Task SendAsync() => AnswerAsync(true);
    [RelayCommand] private Task CancelAsync() => AnswerAsync(false);

    private async Task AnswerAsync(bool yes)
    {
        if (!IsOpen) return;
        IsOpen = false;
        Outcome = L.T(yes ? "ui.cloudSent" : "ui.cloudCancelled");
        await answer(yes);
    }
}

public enum ListenAnswer { No, Once, Always }

/// <summary>Ses kopyası bilgisayardan çıkmadan önceki izin. Neyin, nereye gideceğini söyler.</summary>
public sealed partial class ListenItem(string label, double seconds, string model, string question) : ChatItem
{
    private readonly TaskCompletionSource<ListenAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Title { get; } = L.F("ui.listenTitle", label);
    public string What { get; } = L.F("ui.listenWhat", TimeSpan.FromSeconds(seconds).ToString(@"m\:ss"), model);
    public string Question { get; } = question.Trim();
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private string _outcome = "";

    /// <summary>Durdur'a basılırsa kart kapanır, hiçbir şey gönderilmez.</summary>
    public async Task<ListenAnswer> AskAsync(CancellationToken ct)
    {
        try { return await _answer.Task.WaitAsync(ct); }
        catch (OperationCanceledException) { Close(ListenAnswer.No); throw; }
    }

    [RelayCommand] private void Once() => Close(ListenAnswer.Once);
    [RelayCommand] private void Always() => Close(ListenAnswer.Always);
    [RelayCommand] private void Decline() => Close(ListenAnswer.No);

    private void Close(ListenAnswer a)
    {
        if (!IsOpen) return;
        IsOpen = false;
        Outcome = L.T(a switch { ListenAnswer.No => "ui.listenDeclined", ListenAnswer.Always => "ui.listenAlwaysOn", _ => "ui.cloudSent" });
        _answer.TrySetResult(a);
    }
}

public sealed partial class StepItem(PlanStep step, Func<StepItem, Task>? undo = null) : ObservableObject
{
    [ObservableProperty] private bool _canUndo;
    [RelayCommand] private Task UndoAsync() => undo?.Invoke(this) ?? Task.CompletedTask;
    public PlanStep Step { get; } = step;
    public string Target => Step.Target.Describe();
    public string Change => $"{Step.OldText}  →  {Step.NewText}";
    public string Unit => Step.Unit;
    public string Automation => Step.Automation switch
    {
        AutomationEvidence.None => L.T("ui.autoNone"),
        AutomationEvidence.SavedSetClean => L.T("ui.autoSaved"),
        _ => L.T("ui.autoUnknown"),
    };
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private bool _failed;
}

public sealed partial class ActionItem(ActionStep step, int number, Func<ActionItem, Task>? undo = null) : ObservableObject
{
    /// <summary>Plan birden çok kanala dokunduysa bu adımın kanalı tek başına geri alınabilir.</summary>
    [ObservableProperty] private bool _canUndo;
    [RelayCommand] private Task UndoAsync() => undo?.Invoke(this) ?? Task.CompletedTask;
    public ActionStep Step { get; } = step;
    public int Number => number;
    public string Title => $"{number}. {Step.Title}";
    /// <summary>Yalnız ters giden adımın açıklaması görünür; doğrulanan adım işaretlenir.</summary>
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private string _mark = "";
    [ObservableProperty] private bool _failed;

    public void Show(ActionResult r) => (Result, Failed, Mark) = (r.Ok ? "" : r.Message, !r.Ok, r.Ok ? "✓" : r.Outcome == ActionOutcome.NotRun ? "–" : "!");
}

public enum ProposalState { Open, Applying, Applied, Partial, Superseded, Undone, Kept }

public sealed partial class ProposalItem : ChatItem
{
    /// <summary>Planın dayanağı ve kullandığı kitaplar; işlem günlüğüne yazılır.</summary>
    public string Origin { get; init; } = "";
    private readonly MainViewModel _main;

    public ProposalItem(MainViewModel main, PreparedProposal prepared, int number, Section? section, IReadOnlyList<string> sources)
    {
        (_main, Prepared, Number, Section, Sources) = (main, prepared, number, section, sources);
        Steps = [.. prepared.Proposal.Steps.Select(s => new StepItem(s, x => main.UndoAsync([x.Step.Id], this)))];
        foreach (var s in Steps) s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StepItem.IsSelected)) RefreshCommands(); };
        Actions = [.. prepared.Proposal.Actions.Select((a, i) => new ActionItem(a, i + 1, x => main.UndoTrackAsync(this, x)))];
        var unread = Steps.Any(s => s.Step.Automation == AutomationEvidence.Unverifiable);
        // Otomasyonu yalnız kullanıcı görebiliyorsa sorulur. Geri alınamayan adımlar uyarı olarak planın üstünde durur; onay tektir.
        AckText = unread ? L.T("ui.ackAutomation") : "";
        var permanent = Actions.Where(a => !a.Step.Reversible && !ActionCatalog.Minor(a.Step.Tool)).ToList();
        PermanentText = permanent.Count == 0 ? "" : L.F("ui.permanent", string.Join("\n", permanent.Select(a => $"{a.Title}{(a.Step.Detail.Length > 0 ? ", " + a.Step.Detail : "")}")));
        var added = prepared.Proposal.Actions.Where(a => a.Tool == "create_track").Select(a => (string?)a.Arguments["name"] ?? L.T("ui.unnamedTrack")).ToList();
        AddsText = added.Count == 0 ? "" : L.F("ui.addsTracks", string.Join(", ", added));
        MutesText = string.Join("\n", prepared.Proposal.Actions.Where(a => a.Tool == "set_arrangement_clip" && a.Arguments["muted"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var off) && off)
            .GroupBy(a => a.Title.Split(" · ")[^1]).Select(g => L.F("ui.mutes", g.Count(), g.Key)));
        _listOpen = Actions.Count <= 6;
    }

    /// <summary>Araç planının günlükteki ortak kimliği.</summary>
    public string Batch => P.Id;
    public ObservableCollection<ActionItem> Actions { get; }
    public string AckText { get; }
    public string PermanentText { get; }
    /// <summary>Plan projeye kullanıcının olmayan bir şey katıyorsa bunu saklamaz.</summary>
    public string AddsText { get; }
    /// <summary>Susturulan klipler Live'da gri görünür; kullanıcı bunu hata sanmasın.</summary>
    public string MutesText { get; }
    public string ListTitle => L.F("ui.stepCount", Actions.Count);
    [ObservableProperty] private bool _listOpen;
    /// <summary>Araç planının adımları birbirine dayanır; seçilerek değil bütün uygulanır.</summary>
    public string ApplyText => L.T(Actions.Count > 0 ? "ui.applyPlan" : "ui.apply");

    public PreparedProposal Prepared { get; }
    public Proposal P => Prepared.Proposal;
    public int Number { get; }
    public Section? Section { get; }
    public ObservableCollection<StepItem> Steps { get; }
    public IReadOnlyList<string> Sources { get; }
    public string Title => L.F("ui.optionTitle", Number, P.Title);
    public string Basis => P.BasisKind == "manual" ? P.Basis : $"{L.T("basis." + P.BasisKind)}: {P.Basis}";
    public string SectionText => string.IsNullOrWhiteSpace(P.SectionLabel) ? Section?.Label ?? L.T("ui.noSection") : P.SectionLabel;
    public IReadOnlyList<string> Issues => [.. P.Issues.Select(i => i.Target.Length == 0 ? i.Reason : $"{i.Target}: {i.Reason}")];
    public bool HasSteps => Steps.Count + Actions.Count > 0;
    public bool NeedsAck => AckText.Length > 0;

    [ObservableProperty] private bool _acknowledged;
    [ObservableProperty] private ProposalState _state;
    [ObservableProperty] private string _message = "";

    public string StateText => State switch
    {
        ProposalState.Open => "",
        _ => L.T("ui.state" + State),
    };
    public bool CanDecide => State is ProposalState.Applied or ProposalState.Partial && (Steps.Any(s => _main.CanUndo(s.Step.Id)) || _main.CanUndoBatch(Batch));
    public bool ShowApply => HasSteps && State == ProposalState.Open;
    /// <summary>Live kayıt yapabiliyorsa ve ölçülecek bir bölüm varsa plan önce ve sonra kaydıyla uygulanabilir.</summary>
    public bool ShowMeasure => ShowApply && _main.RangeFor(this) is not null;

    partial void OnAcknowledgedChanged(bool value) => RefreshCommands();
    partial void OnStateChanged(ProposalState value)
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(CanDecide));
        OnPropertyChanged(nameof(ShowApply));
        RefreshCommands();
    }

    public void RefreshCommands()
    {
        ApplyCommand.NotifyCanExecuteChanged();
        MeasureCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowMeasure));
        _main.MarkUndo(this);
        OnPropertyChanged(nameof(CanDecide));
    }

    private bool CanApply() => P.CanApply && State == ProposalState.Open && (Actions.Count > 0 || Steps.Any(s => s.IsSelected))
        && (Acknowledged || !Steps.Any(s => s.IsSelected && s.Step.Automation == AutomationEvidence.Unverifiable)) && !_main.IsBusy && _main.IsPlanMode;

    [RelayCommand(CanExecute = nameof(CanApply))] private Task ApplyAsync() => _main.ApplyAsync(this);
    [RelayCommand(CanExecute = nameof(CanApply))] private Task MeasureAsync() => _main.PrepareMeasuredAsync(this);
    [RelayCommand] private Task UndoAsync() => _main.UndoAsync([.. Steps.Select(s => s.Step.Id)], this, Batch);
    [RelayCommand] private void Keep() => _main.Keep(this);
}

public sealed partial class RecordItem(RecordingPlan plan, AudioRole role, Func<RecordItem, Task> start, string? title = null) : ChatItem
{
    public RecordingPlan Plan { get; } = plan;
    public AudioRole Role { get; } = role;
    public string Title { get; } = title ?? L.F("ui.recordTitle", L.T("role." + role), plan.Section.Label);
    public bool HasBlockers => Plan.Blockers.Count > 0;
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _message = "";
    public ObservableCollection<string> Problems { get; } = [];
    public CancellationTokenSource Cancellation { get; } = new();

    private bool CanAllow() => Plan.CanRecord;
    [RelayCommand(CanExecute = nameof(CanAllow))]
    private async Task AllowAsync()
    {
        if (!IsOpen) return;
        IsOpen = false;
        await start(this);
    }

    [RelayCommand] private void Decline() { IsOpen = false; Message = L.T("ui.recordDeclined"); }
    [RelayCommand] private void Cancel() { Message = L.T("ui.recordCancelling"); Cancellation.Cancel(); }
}

public sealed partial class ScreenActionItem(CapturedWindow frame, int x, int y, byte[] marked, ScreenActionDraft draft, Func<ScreenActionItem, Task> click) : ChatItem
{
    public CapturedWindow Frame { get; } = frame;
    public int X { get; } = x;
    public int Y { get; } = y;
    public byte[] Image { get; } = marked;
    public string Target { get; } = L.F("ui.screenTarget", draft.Target, frame.Window.Title);
    public string Reason { get; } = draft.Reason;
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private string _message = "";

    [RelayCommand] private async Task ApproveAsync() { if (!IsOpen) return; IsOpen = false; await click(this); }
    [RelayCommand] private void Decline() { IsOpen = false; Message = L.T("ui.declined"); }
}
