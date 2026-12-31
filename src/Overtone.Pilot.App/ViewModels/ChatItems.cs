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

public abstract class ChatItem : ObservableObject;

public enum TextKind { User, Pilot, Note, Error }

public sealed class TextItem(TextKind kind, string text) : ChatItem
{
    public TextKind Kind { get; } = kind;
    public string Text { get; } = text;
    public string Author => L.T(Kind == TextKind.User ? "ui.you" : "ui.pilot");
}

/// <summary>Modele okunup gönderilen ek veri. Kullanıcı neyin gittiğini burada görür.</summary>
public sealed class ReadItem : ChatItem
{
    private readonly List<ToolRead> _reads = [];
    public string Title => _reads.Count == 1 ? L.F("ui.sentRead", _reads[0].Tool) : L.F("ui.sentReads", _reads.Count);
    public string Detail => string.Join("\n\n", _reads.Select(r => $"{r.Tool} {r.Request}\n{r.Result}"));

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

public sealed partial class StepItem(PlanStep step) : ObservableObject
{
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

public sealed partial class ActionItem(ActionStep step, int number) : ObservableObject
{
    public ActionStep Step { get; } = step;
    public string Title => $"{number}. {Step.Title}";
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private bool _failed;
}

public enum ProposalState { Open, Applying, Applied, Partial, Superseded, Undone, Kept }

public sealed partial class ProposalItem : ChatItem
{
    private readonly MainViewModel _main;

    public ProposalItem(MainViewModel main, PreparedProposal prepared, int number, Section? section, IReadOnlyList<string> sources)
    {
        (_main, Prepared, Number, Section, Sources) = (main, prepared, number, section, sources);
        Steps = [.. prepared.Proposal.Steps.Select(s => new StepItem(s))];
        foreach (var s in Steps) s.PropertyChanged += (_, _) => RefreshCommands();
        Actions = [.. prepared.Proposal.Actions.Select((a, i) => new ActionItem(a, i + 1))];
        var unread = Steps.Any(s => s.Step.Automation == AutomationEvidence.Unverifiable);
        var permanent = string.Join("; ", Actions.Where(a => !a.Step.Reversible).Select(a => a.Title));
        AckText = permanent.Length == 0 ? unread ? L.T("ui.ackAutomation") : "" : L.F(unread ? "ui.ackBoth" : "ui.ackPermanent", permanent);
    }

    /// <summary>Araç planının günlükteki ortak kimliği.</summary>
    public string Batch => P.Id;
    public ObservableCollection<ActionItem> Actions { get; }
    public string AckText { get; }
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
        OnPropertyChanged(nameof(CanDecide));
    }

    private bool CanApply() => P.CanApply && State == ProposalState.Open && (Actions.Count > 0 || Steps.Any(s => s.IsSelected))
        && (Acknowledged || Actions.All(a => a.Step.Reversible) && !Steps.Any(s => s.IsSelected && s.Step.Automation == AutomationEvidence.Unverifiable)) && !_main.IsBusy && _main.IsPlanMode;

    [RelayCommand(CanExecute = nameof(CanApply))] private Task ApplyAsync() => _main.ApplyAsync(this);
    [RelayCommand] private Task UndoAsync() => _main.UndoAsync([.. Steps.Select(s => s.Step.Id)], this, Batch);
    [RelayCommand] private void Keep() => _main.Keep(this);
}

public sealed partial class RecordItem(RecordingPlan plan, AudioRole role, Func<RecordItem, Task> start) : ChatItem
{
    public RecordingPlan Plan { get; } = plan;
    public AudioRole Role { get; } = role;
    public string Title { get; } = L.F("ui.recordTitle", L.T("role." + role), plan.Section.Label);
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
