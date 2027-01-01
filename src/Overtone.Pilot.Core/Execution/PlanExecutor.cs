using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Execution;

/// <summary>
/// Uygulamadaki tek yazma yolu. Her adımdan hemen önce set, sıra, kimlik, kilit, otomasyon ve eski değer yeniden okunur.
/// Otomatik yeniden deneme yoktur.
/// </summary>
public sealed class PlanExecutor(ILiveReader live, ILiveWriter writer, Journal journal, LockBook locks, StopGate stop)
{
    private readonly SemaphoreSlim _single = new(1, 1);
    private readonly TargetReader _reader = new(live);
    /// <summary>Belirsiz bir yazmadan sonra gerçek durumu okumadan önceki bekleme.</summary>
    public TimeSpan ProbeDelay { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <param name="automationAcknowledged">Kullanıcı, okunamayan mikser otomasyonunu Live'da kontrol ettiğini bu plan için onayladı.</param>
    public async Task<ExecutionReport> ApplyAsync(string title, PlanContext context, IReadOnlyList<PlanStep> steps, bool automationAcknowledged, IProgress<StepResult>? progress, CancellationToken ct, string? basis = null)
    {
        await _single.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = new List<StepResult>();
            var halted = false;
            foreach (var step in steps)
            {
                var r = halted ? new StepResult(step, StepOutcome.NotRun, null, null, L.T("exec.notRun")) : await RunStepAsync(title, basis, context, step, automationAcknowledged, ct).ConfigureAwait(false);
                halted |= !r.Ok;
                results.Add(r);
                progress?.Report(r);
            }
            return new(results);
        }
        finally { _single.Release(); }
    }

    private async Task<StepResult> RunStepAsync(string title, string? basis, PlanContext context, PlanStep step, bool acknowledged, CancellationToken ct)
    {
        StepResult Fail(StepOutcome o, string m) => new(step, o, null, null, m);
        if (stop.IsStopped || ct.IsCancellationRequested) return Fail(StepOutcome.Stopped, L.T("exec.stopped"));
        TargetValue current;
        try
        {
            if (await CheckContextAsync(context, step.Target, ct).ConfigureAwait(false) is { } stale) return Fail(StepOutcome.Stale, stale);
            current = await _reader.ReadAsync(step.Target, context.Set.FilePath, true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return Fail(StepOutcome.Stopped, L.T("exec.stopped")); }
        catch (Exception e) when (e is LiveToolException or McpException) { return Fail(StepOutcome.Blocked, L.F("exec.preReadFailed", e.Message)); }

        if (current.Problem is { } p) return Fail(StepOutcome.Stale, p);
        if (current.Automation == AutomationEvidence.Automated) return Fail(StepOutcome.Stale, L.T("plan.automated"));
        if (current.Automation == AutomationEvidence.Unverifiable && !acknowledged) return Fail(StepOutcome.Blocked, L.T("exec.automationAck"));
        if (Math.Abs(current.Value - step.OldValue) > 1e-7 * Math.Max(1, current.Max - current.Min))
            return Fail(StepOutcome.Stale, L.F("exec.valueChanged", PlanStep.Format(step.OldValue), PlanStep.Format(current.Value)));
        if (TargetReader.CheckValue(step.Target.Kind, current, step.NewValue, step.NewDisplay) is { } invalid) return Fail(StepOutcome.Blocked, invalid);

        var entry = new JournalEntry(step.Id, DateTimeOffset.Now, context.Set, step.Target, title, current.Value, current.Display, step.NewValue, step.NewDisplay) { Basis = basis };
        // Kilit ve Durdur, okuma sürerken de değişmiş olabilir. Son denetim yazmaya bitişiktir.
        if (locks.IsLocked(step.Target.TrackId)) return Fail(StepOutcome.Blocked, L.T("plan.locked"));
        if (stop.IsStopped || ct.IsCancellationRequested) return Fail(StepOutcome.Stopped, L.T("exec.stopped"));
        journal.Record(entry);
        return await WriteAndVerifyAsync(step, entry, current).ConfigureAwait(false);
    }

    private async Task<StepResult> WriteAndVerifyAsync(PlanStep step, JournalEntry entry, TargetValue before)
    {
        string? uncertain = null, operation = null, warning = null;
        try { warning = await WriteAsync(step.Target, step.NewDisplay is { } d ? JsonValue.Create(d) : TargetReader.ToJson(step.Target.Kind, step.NewValue!.Value)).ConfigureAwait(false); }
        catch (LiveToolException e) when (e.Error.MayHaveApplied == false)
        {
            journal.Record(entry with { Status = JournalStatus.NotApplied, Note = e.Message });
            return new(step, e.Message.Contains("Stale track", StringComparison.OrdinalIgnoreCase) ? StepOutcome.Stale : StepOutcome.NotApplied, null, null, L.F("exec.rejected", e.Message));
        }
        catch (LiveToolException e) { uncertain = e.Message; operation = e.Error.OperationId; }
        // Şema denetiminde kalan çağrı sunucuya hiç gitmedi.
        catch (McpException e) when (e is ToolArgumentException or ToolUnavailableException)
        {
            journal.Record(entry with { Status = JournalStatus.NotApplied, Note = e.Message });
            return new(step, StepOutcome.NotApplied, null, null, L.F("exec.rejected", e.Message));
        }
        catch (McpException e) { uncertain = e.Message; }

        string? receipt = null;
        if (uncertain is not null)
        {
            await Task.Delay(ProbeDelay).ConfigureAwait(false);
            if (operation is not null)
                try { receipt = await live.GetOperationStateAsync(operation, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception e) when (e is LiveToolException or McpException) { }
        }

        TargetValue after;
        try
        {
            after = await _reader.ReadAsync(step.Target, null, false, CancellationToken.None).ConfigureAwait(false);
            if (after.Problem is not null) throw new McpException(after.Problem);
        }
        catch (Exception e) when (e is LiveToolException or McpException)
        {
            journal.Record(entry with { Status = JournalStatus.Unknown, OperationId = operation, Note = uncertain ?? e.Message });
            return new(step, StepOutcome.Unknown, null, null, L.F("exec.unknown", uncertain ?? e.Message));
        }

        var tolerance = TargetReader.Tolerance(before.Min, before.Max);
        var unchanged = Math.Abs(after.Value - before.Value) <= tolerance;
        var matches = step.NewDisplay is { } want ? DisplayValue.Close(want, after.Display) : Math.Abs(after.Value - step.NewValue!.Value) <= tolerance;
        var done = entry with { ReadBack = after.Value, ReadBackDisplay = after.Display, OperationId = operation, Note = uncertain ?? warning };
        if (matches)
        {
            journal.Record(done with { Status = JournalStatus.Verified });
            return uncertain is null
                ? new(step, StepOutcome.Verified, after.Value, after.Display, L.T("exec.verified"))
                : new(step, StepOutcome.VerifiedAfterUncertainty, after.Value, after.Display, L.F("exec.verifiedLate", uncertain));
        }
        if (unchanged)
        {
            // Makbuz tamamlanmadıysa yazma hâlâ kuyrukta olabilir; "uygulanmadı" demek yanlış olur.
            var settled = uncertain is null || receipt is "completed" or "failed" or "cancelled_before_start";
            journal.Record(done with { Status = settled ? JournalStatus.NotApplied : JournalStatus.Unknown });
            return new(step, settled ? StepOutcome.NotApplied : StepOutcome.Unknown, after.Value, after.Display, settled ? L.T("exec.notApplied") : L.F("exec.pendingUnknown", uncertain));
        }
        journal.Record(done with { Status = JournalStatus.Mismatch });
        return new(step, StepOutcome.Mismatch, after.Value, after.Display, L.F("exec.mismatch", step.NewText, after.Display ?? PlanStep.Format(after.Value)));
    }

    /// <summary>Yalnız Pilot'un yazdığı ve sonradan değişmemiş değerleri, yeniden eskiye doğru geri yükler.</summary>
    public async Task<IReadOnlyList<(JournalEntry Entry, bool Restored, string Message)>> UndoAsync(IEnumerable<string> entryIds, CancellationToken ct)
    {
        await _single.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ids = entryIds.ToHashSet();
            var output = new List<(JournalEntry, bool, string)>();
            foreach (var e in journal.Entries.Where(x => ids.Contains(x.Id)).Reverse())
            {
                if (ct.IsCancellationRequested) { output.Add((e, false, L.T("exec.stopped"))); continue; }
                output.Add(await UndoOneAsync(e, ct).ConfigureAwait(false));
            }
            return output;
        }
        finally { _single.Release(); }
    }

    private async Task<(JournalEntry, bool, string)> UndoOneAsync(JournalEntry e, CancellationToken ct)
    {
        if (!e.CanUndo) return (e, false, L.T("undo.notUndoable"));
        try
        {
            var snapshot = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
            // Uygulamadan sonra "farklı kaydet" yolu değiştirir ama açık set aynıdır; belirleyici olan scope.
            if (snapshot.Scope != e.Set.Scope) return (e, false, L.F("undo.setChanged", PlanStep.Format(e.OldValue)));
            var track = snapshot.Tracks.FirstOrDefault(t => t.Id == e.Target.TrackId);
            if (track is null) return (e, false, L.T("plan.trackMissing"));
            if (locks.IsLocked(track.Id)) return (e, false, L.T("plan.locked"));
            // Kimlik sabittir; kanal taşındıysa güncel sırası kullanılır.
            var target = e.Target with { TrackIndex = track.Index };
            var now = await _reader.ReadAsync(target, null, false, ct).ConfigureAwait(false);
            if (now.Problem is { } p) return (e, false, p);
            if (now.Automation == AutomationEvidence.Automated) return (e, false, L.T("plan.automated"));
            var tolerance = TargetReader.Tolerance(now.Min, now.Max);
            if (Math.Abs(now.Value - e.ReadBack!.Value) > tolerance) return (e, false, L.F("undo.changedSince", now.Display ?? PlanStep.Format(now.Value)));

            string? failure = null;
            try { await WriteAsync(target, TargetReader.ToJson(target.Kind, e.OldValue)).ConfigureAwait(false); }
            catch (Exception x) when (x is LiveToolException or McpException) { failure = x.Message; await Task.Delay(ProbeDelay, CancellationToken.None).ConfigureAwait(false); }
            var after = await _reader.ReadAsync(target, null, false, CancellationToken.None).ConfigureAwait(false);
            if (after.Problem is null && Math.Abs(after.Value - e.OldValue) <= tolerance)
            {
                journal.Record(e with { Status = JournalStatus.Undone, Note = L.F("undo.done", after.Display ?? PlanStep.Format(after.Value)) });
                return (e, true, L.F("undo.done", after.Display ?? PlanStep.Format(after.Value)));
            }
            return (e, false, L.F("undo.failed", failure ?? after.Problem ?? PlanStep.Format(after.Value)));
        }
        catch (Exception x) when (x is LiveToolException or McpException) { return (e, false, L.F("undo.failed", x.Message)); }
    }

    public void Keep(IEnumerable<string> entryIds)
    {
        var ids = entryIds.ToHashSet();
        foreach (var e in journal.Entries.Where(x => ids.Contains(x.Id) && x.CanUndo)) journal.Record(e with { Kept = true });
    }

    private async Task<string?> CheckContextAsync(PlanContext c, StepTarget t, CancellationToken ct)
    {
        var session = await live.GetSessionAsync(ct).ConfigureAwait(false);
        var snapshot = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
        if (new SetIdentity(snapshot.Scope, session.FilePath, session.SetName) != c.Set) return L.T("exec.setChanged");
        if (!snapshot.Tracks.Select(x => x.Id).SequenceEqual(c.TrackOrder)) return L.T("exec.orderChanged");
        var track = snapshot.Tracks[t.TrackIndex];
        return track.Id != t.TrackId ? L.T("exec.orderChanged") : snapshot.DisplayName(track) != t.TrackName ? L.F("exec.renamed", t.TrackName, track.Name) : null;
    }

    // Başlayan yazma iptal edilmez; sonucu okunmadan bırakmak daha belirsizdir.
    private async Task<string?> WriteAsync(StepTarget t, JsonNode value)
    {
        switch (t.Kind)
        {
            case StepKind.DeviceParameter:
                return await writer.SetDeviceParameterAsync(t.TrackIndex, t.DeviceIndex!.Value, t.ParameterIndex!.Value, value, CancellationToken.None).ConfigureAwait(false);
            case StepKind.TrackSend:
                await writer.SetTrackAsync(t.TrackIndex, t.TrackId, "sends", new JsonObject { [t.SendIndex!.Value.ToString()] = value }, CancellationToken.None).ConfigureAwait(false);
                return null;
            default:
                var field = t.Kind switch { StepKind.TrackVolume => "volume", StepKind.TrackPan => "pan", _ => "mute" };
                await writer.SetTrackAsync(t.TrackIndex, t.TrackId, field, value, CancellationToken.None).ConfigureAwait(false);
                return null;
        }
    }
}
