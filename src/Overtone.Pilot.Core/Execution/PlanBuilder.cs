using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Execution;

/// <summary>Modelin veya kullanıcının ham isteği. Eski değer burada yoktur; onu her zaman uygulama okur.</summary>
public sealed record DraftStep(string Kind, string TrackId, double? NewValue, string? NewDisplay, int? SendIndex = null, int? DeviceIndex = null, int? ParameterIndex = null, string? ParameterName = null);

public sealed record DraftProposal(string Title, string Goal, string Section, string Basis, string BasisKind, string ExpectedEffect, string Risk, string Verification, string? Advice, IReadOnlyList<DraftStep> Steps, IReadOnlyList<string> SourceIds)
{
    public IReadOnlyList<DraftAction> Actions { get; init; } = [];
    /// <summary>Bu plan uygulandıktan sonra planlanacak aşama. Boşsa iş bu planla biter.</summary>
    public string? Next { get; init; }
}

/// <summary>Ham isteği şema, izin, kilit ve aralık denetiminden geçirip uygulanabilir adıma çevirir.</summary>
public sealed class PlanBuilder(ILiveReader live, LockBook locks, ActionPlanner? actions = null)
{
    private readonly TargetReader _reader = new(live);

    public async Task<(Proposal Proposal, PlanContext? Context)> BuildAsync(DraftProposal d, bool writesAllowed, IReadOnlyList<FeatureState> features, CancellationToken ct)
    {
        var steps = new List<PlanStep>();
        var issues = new List<StepIssue>();
        PlanContext? context = null;
        var tools = new List<ActionStep>();
        if (d.Steps.Count + d.Actions.Count > 0 && !writesAllowed) issues.Add(new("", L.T("plan.readOnly")));
        else if (d.Steps.Count + d.Actions.Count > 0)
        {
            var session = await live.GetSessionAsync(ct).ConfigureAwait(false);
            var snapshot = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
            context = new(new(snapshot.Scope, session.FilePath, session.SetName), [.. snapshot.Tracks.Select(t => t.Id)]);
            foreach (var s in d.Steps)
            {
                var (step, issue) = await BuildStepAsync(s, session, snapshot, features, ct).ConfigureAwait(false);
                if (issue is not null) issues.Add(issue);
                else if (steps.Any(x => SameTarget(x.Target, step!.Target))) issues.Add(new(step!.Target.Describe(), L.T("plan.duplicateTarget")));
                else steps.Add(step!);
            }
            if (d.Actions.Count > 0)
            {
                if (actions is null) issues.Add(new("", L.T("feature.noLive")));
                else
                {
                    var (built, problems) = await actions.BuildAsync(d.Actions, session, snapshot, ct).ConfigureAwait(false);
                    tools.AddRange(built);
                    issues.AddRange(problems);
                }
            }
        }
        return (new(Guid.NewGuid().ToString("N"), d.Title, d.Goal, d.Section, d.Basis, d.BasisKind, d.ExpectedEffect, d.Risk, d.Verification, d.Advice, steps, issues, d.SourceIds) { Actions = tools }, context);
    }

    private static bool SameTarget(StepTarget a, StepTarget b) => (a.Kind, a.TrackId, a.SendIndex, a.DeviceIndex, a.ParameterIndex) == (b.Kind, b.TrackId, b.SendIndex, b.DeviceIndex, b.ParameterIndex);

    private async Task<(PlanStep?, StepIssue?)> BuildStepAsync(DraftStep s, SessionInfo session, Snapshot snapshot, IReadOnlyList<FeatureState> features, CancellationToken ct)
    {
        StepKind? kind = s.Kind switch
        {
            "track_volume" => StepKind.TrackVolume, "track_pan" => StepKind.TrackPan, "track_mute" => StepKind.TrackMute,
            "track_send" => StepKind.TrackSend, "device_parameter" => StepKind.DeviceParameter, _ => null,
        };
        if (kind is null) return (null, new(s.Kind, L.F("plan.unknownKind", s.Kind)));
        var track = snapshot.Tracks.FirstOrDefault(t => t.Id == s.TrackId);
        if (track is null) return (null, new(s.TrackId, L.T("plan.trackMissing")));
        var name = snapshot.DisplayName(track);
        if (locks.IsLocked(track.Id)) return (null, new(name, L.T("plan.locked")));
        var feature = features.FirstOrDefault(f => f.Feature == (kind == StepKind.DeviceParameter ? Feature.DeviceWrite : Feature.TrackWrite));
        if (feature?.Enabled != true) return (null, new(name, feature?.Reason ?? L.T("feature.noLive")));

        var target = new StepTarget(kind.Value, track.Id, track.Index, name);
        if (kind == StepKind.TrackSend) target = target with { SendIndex = s.SendIndex, SendName = s.SendIndex is { } i && i >= 0 && i < snapshot.Returns.Count ? snapshot.Returns[i] : null };
        if (kind == StepKind.DeviceParameter)
        {
            var detail = await live.GetTrackAsync(track.Index, ct).ConfigureAwait(false);
            if (s.DeviceIndex is not { } di || di < 0 || di >= detail.Devices.Count || s.ParameterIndex is null || s.ParameterName is null) return (null, new(name, L.T("plan.deviceMissing")));
            target = target with { DeviceIndex = di, DeviceName = detail.Devices[di].Name, DeviceClass = detail.Devices[di].ClassName, ParameterIndex = s.ParameterIndex, ParameterName = s.ParameterName };
        }
        var current = await _reader.ReadAsync(target, session.FilePath, true, ct).ConfigureAwait(false);
        var problem = current.Problem
            ?? (current.Automation == AutomationEvidence.Automated ? L.T("plan.automated") : null)
            ?? TargetReader.CheckValue(kind.Value, current, s.NewValue, s.NewDisplay);
        return problem is not null
            ? (null, new(target.Describe(), problem))
            : (new(Guid.NewGuid().ToString("N"), target, current.Value, current.Display, s.NewValue, s.NewDisplay, current.Min, current.Max, current.Automation), null);
    }
}
