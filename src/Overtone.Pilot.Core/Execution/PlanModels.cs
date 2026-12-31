using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Execution;

public enum StepKind { TrackVolume, TrackPan, TrackMute, TrackSend, DeviceParameter }

public enum AutomationEvidence
{
    /// <summary>Live parametre için otomasyon bildirmedi.</summary>
    None,
    /// <summary>Kayıtlı sette şerit yok. Son kayıttan sonraki değişiklik görünmez.</summary>
    SavedSetClean,
    /// <summary>Sunucu mikser otomasyonunu bildirmiyor. Kullanıcı Live'da bakıp onaylamalı.</summary>
    Unverifiable,
    Automated,
}

public sealed record StepTarget(
    StepKind Kind, string TrackId, int TrackIndex, string TrackName,
    int? SendIndex = null, string? SendName = null, int? DeviceIndex = null, string? DeviceName = null, string? DeviceClass = null, int? ParameterIndex = null, string? ParameterName = null)
{
    public string Describe() => Kind switch
    {
        StepKind.TrackSend => L.F("step.send", TrackName, SendName ?? $"{SendIndex + 1}"),
        StepKind.DeviceParameter => L.F("step.device", TrackName, DeviceName, ParameterName),
        _ => L.F("step.track", TrackName, L.T("kind." + Kind)),
    };
}

/// <summary>NewValue doğal değerdir. NewDisplay doluysa değer, cihazın gösterdiği birimle yazılır.</summary>
public sealed record PlanStep(string Id, StepTarget Target, double OldValue, string? OldDisplay, double? NewValue, string? NewDisplay, double Min, double Max, AutomationEvidence Automation)
{
    public string Unit => Target.Kind switch
    {
        StepKind.DeviceParameter => NewDisplay is null ? L.T("unit.native") : L.T("unit.display"),
        StepKind.TrackPan => L.T("unit.pan"),
        StepKind.TrackMute => L.T("unit.mute"),
        _ => L.T("unit.fader"),
    };
    public string OldText => OldDisplay is null ? Format(OldValue) : $"{Format(OldValue)} ({OldDisplay})";
    public string NewText => NewDisplay ?? Format(NewValue ?? double.NaN);
    public static string Format(double v) => v.ToString("0.######", L.Culture);
}

public sealed record StepIssue(string Target, string Reason);

public sealed record Proposal(
    string Id, string Title, string Goal, string SectionLabel, string Basis, string BasisKind, string ExpectedEffect, string Risk, string Verification,
    string? Advice, IReadOnlyList<PlanStep> Steps, IReadOnlyList<StepIssue> Issues, IReadOnlyList<string> Sources)
{
    /// <summary>Tek bir sorunlu adım bile öneriyi uygulanamaz yapar; eksik uygulama kullanıcıya önerilenden farklı bir sonuçtur.</summary>
    public bool CanApply => Steps.Count + Actions.Count > 0 && Issues.Count == 0;
    public IReadOnlyList<ActionStep> Actions { get; init; } = [];
    public string Rollback => Steps.Count + Actions.Count == 0 ? L.T("proposal.noRollback")
        : Actions.Count(a => !a.Reversible) is > 0 and var n ? L.F("proposal.rollbackPartly", n) : L.T(Actions.Count > 0 ? "proposal.rollbackActions" : "proposal.rollback");
}

/// <summary>Önerinin dayandığı set durumu. Yazmadan önce aynen doğrulanır.</summary>
public sealed record PlanContext(SetIdentity Set, IReadOnlyList<string> TrackOrder);

public enum StepOutcome { Verified, VerifiedAfterUncertainty, Mismatch, NotApplied, Unknown, Stale, Blocked, Stopped, NotRun }

public sealed record StepResult(PlanStep Step, StepOutcome Outcome, double? ReadBack, string? ReadBackDisplay, string Message)
{
    public bool Ok => Outcome == StepOutcome.Verified;
}

public sealed record ExecutionReport(IReadOnlyList<StepResult> Results)
{
    public bool Completed => Results.All(r => r.Ok);
    public bool NeedsReplan => Results.Any(r => r.Outcome == StepOutcome.Stale);
    public IEnumerable<StepResult> Remaining => Results.Where(r => r.Outcome is StepOutcome.NotRun or StepOutcome.Stopped or StepOutcome.Stale or StepOutcome.Blocked or StepOutcome.NotApplied);
}
