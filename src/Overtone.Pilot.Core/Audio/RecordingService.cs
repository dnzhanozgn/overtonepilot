using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Audio;

public sealed record RecordingPlan(Section Section, double Seconds, IReadOnlyList<string> Blockers, IReadOnlyList<string> Effects)
{
    public bool CanRecord => Blockers.Count == 0;
}

public enum RecordingStatus { Completed, Cancelled, Failed, Unknown }

public sealed record RecordingResult(RecordingStatus Status, AudioSource? Source, string? RawPath, string Message, IReadOnlyList<string> CleanupProblems);

/// <summary>Arrangement aralığını Resampling ile kaydeder. Transport'u veya kayıt kollarını kendisi düzeltmez, engel olarak bildirir.</summary>
public sealed class RecordingService(LiveGateway live)
{
    public const double MaxSeconds = 300;
    public double PollSeconds { get; init; } = 1;

    public async Task<RecordingPlan> PrepareAsync(Section section, IReadOnlyList<FeatureState> features, CancellationToken ct)
    {
        var s = await live.GetSessionAsync(ct).ConfigureAwait(false);
        var n = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
        var blockers = new List<string>();
        if (features.FirstOrDefault(f => f.Feature == Feature.Record) is not { Enabled: true } f) blockers.Add(features.FirstOrDefault(x => x.Feature == Feature.Record)?.Reason ?? L.T("feature.noLive"));
        if (s.IsPlaying) blockers.Add(L.T("record.playing"));
        if (s.RecordMode) blockers.Add(L.T("record.recordMode"));
        if (n.Tracks.Where(t => t.Armed).ToList() is { Count: > 0 } armed) blockers.Add(L.F("record.armed", string.Join(", ", armed.Select(n.DisplayName))));
        var seconds = section.Seconds(s.Tempo);
        if (section.StartBeat < 0 || seconds <= 0) blockers.Add(L.T("section.invalidBars"));
        if (seconds > MaxSeconds) blockers.Add(L.F("record.tooLong", seconds, MaxSeconds));
        var effects = new List<string> { L.F("record.effectTime", seconds), L.T("record.effectTrack"), L.T("record.effectPlayhead"), L.T("record.effectUndo") };
        if (Wraps(s, section)) effects.Add(L.T("record.effectLoop"));
        return new(section, seconds, blockers, effects);
    }

    // Sunucunun kuralıyla aynı: loop sonu aralığın içindeyse kayıt sırasında başa sarardı.
    private static bool Wraps(SessionInfo s, Section x) => s.LoopEnabled && x.StartBeat < s.LoopStart + s.LoopLength && s.LoopStart + s.LoopLength <= x.EndBeat;

    /// <param name="permitted">Kullanıcı bu aralık ve etkiler için açık izin verdi.</param>
    public async Task<RecordingResult> RecordAsync(Section section, AudioRole role, IReadOnlyList<FeatureState> features, bool permitted, IProgress<double>? progress, CancellationToken ct)
    {
        if (!permitted) throw new InvalidOperationException(L.T("record.needsPermission"));
        var plan = await PrepareAsync(section, features, ct).ConfigureAwait(false);
        if (!plan.CanRecord) return new(RecordingStatus.Failed, null, null, string.Join(" ", plan.Blockers), []);
        var before = await live.GetSessionAsync(ct).ConfigureAwait(false);
        var tracks = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        JsonObject state;
        string? job = null;
        try
        {
            // wait_seconds=0 kısa aralıkta da iptal edilebilir bir job_id döndürür.
            state = await live.CallAsync("record_section", new() { ["start_beat"] = section.StartBeat, ["end_beat"] = section.EndBeat, ["wait_seconds"] = 0 }, TimeSpan.FromSeconds(45), CancellationToken.None).ConfigureAwait(false);
            job = LiveGateway.S(state["job_id"]);
            while (LiveGateway.S(state["status"]) == "recording" && job is not null)
            {
                progress?.Report(LiveGateway.D(state["progress"]) ?? 0);
                state = await live.CallAsync("record_section", ct.IsCancellationRequested
                    ? new() { ["job_id"] = job, ["cancel"] = true }
                    : new() { ["job_id"] = job, ["wait_seconds"] = PollSeconds }, TimeSpan.FromSeconds(45), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (LiveToolException e)
        {
            var recovery = e.Error.Details?["recording_recovery"] as JsonObject;
            var status = e.Error.MayHaveApplied == false || recovery is not null || job is null ? RecordingStatus.Failed : RecordingStatus.Unknown;
            return new(status, null, LiveGateway.S(recovery?["raw_file_path"]), L.F("record.failed", e.Message), await VerifyAsync(before, tracks, recovery).ConfigureAwait(false));
        }
        catch (McpException e)
        {
            return new(RecordingStatus.Unknown, null, null, L.F("record.unknown", e.Message), await VerifyAsync(before, tracks, null).ConfigureAwait(false));
        }

        if (LiveGateway.S(state["status"]) == "cancelled")
        {
            var recovery = state["recording_recovery"] as JsonObject;
            return new(RecordingStatus.Cancelled, null, LiveGateway.S(recovery?["raw_file_path"]), L.T("record.cancelled"), await VerifyAsync(before, tracks, recovery).ConfigureAwait(false));
        }
        var problems = await VerifyAsync(before, tracks, state).ConfigureAwait(false);
        var path = LiveGateway.S(state["file_path"]);
        var exact = LiveGateway.B(state["capture"]?["cropped"]);
        if (path is null) return new(RecordingStatus.Unknown, null, LiveGateway.S(state["raw_file_path"]), L.T("record.noFile"), problems);
        var label = L.F("record.label", L.T("role." + role), section.Label);
        // Kırpma doğrulanmadıysa dosya aralıktan uzundur; A/B eşlemesine doğrulanmış aralık olarak girmez.
        var source = new AudioSource(path, role, label, exact ? new(section.StartBeat, section.EndBeat, before.Tempo, before.FilePath) : null);
        return new(RecordingStatus.Completed, source, LiveGateway.S(state["raw_file_path"]), L.T(exact ? "record.done" : "record.doneUncropped"), problems);
    }

    private async Task<IReadOnlyList<string>> VerifyAsync(SessionInfo before, Snapshot tracks, JsonObject? recovery)
    {
        var problems = new List<string>();
        foreach (var e in recovery?["cleanup_errors"] as JsonArray ?? []) problems.Add(L.F("record.cleanupError", (string?)e));
        try
        {
            var s = await live.GetSessionAsync(CancellationToken.None).ConfigureAwait(false);
            var n = await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false);
            if (s.IsPlaying) problems.Add(L.T("record.stillPlaying"));
            if (s.RecordMode) problems.Add(L.T("record.stillRecording"));
            if (s.LoopEnabled != before.LoopEnabled || Math.Abs(s.LoopStart - before.LoopStart) > 1e-6 || Math.Abs(s.LoopLength - before.LoopLength) > 1e-6) problems.Add(L.T("record.loopChanged"));
            var known = tracks.Tracks.Select(t => t.Id).ToHashSet();
            if (n.Tracks.Where(t => !known.Contains(t.Id)).ToList() is { Count: > 0 } extra) problems.Add(L.F("record.trackLeft", string.Join(", ", extra.Select(t => t.Name))));
            if (n.Tracks.Any(t => t.Armed)) problems.Add(L.T("record.stillArmed"));
        }
        catch (Exception e) when (e is LiveToolException or McpException) { problems.Add(L.F("record.verifyFailed", e.Message)); }
        return problems;
    }
}
