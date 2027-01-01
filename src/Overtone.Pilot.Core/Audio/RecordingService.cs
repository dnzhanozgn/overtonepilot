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

public sealed record RecordingResult(RecordingStatus Status, AudioSource? Source, string? RawPath, string Message, IReadOnlyList<string> CleanupProblems)
{
    /// <summary>Kırpılmamış kayıtta bölümün dosya içinde başladığı saniye. Kayıt kırpıldıysa ya da yeri bilinmiyorsa null.</summary>
    public double? Offset { get; init; }
}

/// <summary>Arrangement aralığını Resampling ile kaydeder. Transport'u ve kayıt kollarını yalnız <see cref="ListenAsync"/> düzeltir, kolları sonunda geri açar.</summary>
public sealed class RecordingService(LiveGateway live)
{
    public const double MaxSeconds = 300;
    public double PollSeconds { get; init; } = 1;
    /// <summary>Bölümden önceki bir locator'dan çalmak bu kadar sürüyorsa araya geçici locator konmaz.</summary>
    private const double ShortLeadSeconds = 4;
    private const double Same = 1e-3;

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
    public async Task<RecordingResult> RecordAsync(Section section, AudioRole role, IReadOnlyList<FeatureState> features, bool permitted, IProgress<double>? progress, CancellationToken ct, bool tidy = false)
    {
        if (!permitted) throw new InvalidOperationException(L.T("record.needsPermission"));
        var plan = await PrepareAsync(section, features, ct).ConfigureAwait(false);
        if (!plan.CanRecord) return new(RecordingStatus.Failed, null, null, string.Join(" ", plan.Blockers), []);
        var before = await live.GetSessionAsync(ct).ConfigureAwait(false);
        var tracks = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        JsonObject state;
        string? job = null;
        try { await AlignAsync(section, before).ConfigureAwait(false); }
        catch (Exception e) when (e is LiveToolException or McpException) { return new(RecordingStatus.Failed, null, null, L.F("record.failed", e.Message), await VerifyAsync(before, tracks, null).ConfigureAwait(false)); }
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
        var path = LiveGateway.S(state["file_path"]);
        var exact = LiveGateway.B(state["capture"]?["cropped"]);
        var (covered, offset) = exact ? (true, null) : await LocateAsync(section, before.Tempo, state, tidy).ConfigureAwait(false);
        var problems = await VerifyAsync(before, tracks, state).ConfigureAwait(false);
        // Başka bir yeri kaydettiyse o dosya bu bölüm diye ne dinlenir ne ölçülür.
        if (covered == false || tidy && covered is null) return new(RecordingStatus.Failed, null, LiveGateway.S(state["raw_file_path"]), L.T("record.missed"), problems);
        if (path is null) return new(RecordingStatus.Unknown, null, LiveGateway.S(state["raw_file_path"]), L.T("record.noFile"), problems);
        var label = L.F("record.label", L.T("role." + role), section.Label);
        // Kırpma doğrulanmadıysa dosya aralıktan uzundur; A/B eşlemesine doğrulanmış aralık olarak girmez.
        var source = new AudioSource(path, role, label, exact ? new(section.StartBeat, section.EndBeat, before.Tempo, before.FilePath) : null);
        return new(RecordingStatus.Completed, source, LiveGateway.S(state["raw_file_path"]), L.T(exact ? "record.done" : "record.doneUncropped"), problems) { Offset = offset };
    }

    /// <summary>
    /// Live çalmaya, sunucunun taşıdığı konumdan değil kendi başlangıç işaretinden başlar. İşareti yalnız locator'a atlamak taşır; bu yüzden kayıttan önce bölümün başına atlanır.
    /// Orada locator yoksa az öncekinden çalınır (fazlası kırpılır) ya da köprüyle bir an için konup hemen silinir.
    /// </summary>
    private async Task AlignAsync(Section x, SessionInfo s)
    {
        var from = s.Locators.Where(l => l.Time <= x.StartBeat + Same).Select(l => (double?)l.Time).Max();
        double Lead(double at) => (x.StartBeat - at) * 60 / s.Tempo;
        // Loop sonu ikisinin arasındaysa çalma bölüme varmadan başa sarar.
        if (from is { } f && Lead(f) > Same && s.LoopEnabled && f < s.LoopStart + s.LoopLength && s.LoopStart + s.LoopLength <= x.StartBeat + Same) from = null;
        var temporary = live.Tools.ContainsKey("edit_locator");
        if (from is { } near && Lead(near) <= (temporary ? ShortLeadSeconds : x.Seconds(s.Tempo) + 20)) { await JumpAsync(s, near).ConfigureAwait(false); return; }
        if (!temporary) return; // İşaret zaten doğru yerde olabilir; kayıt bittiğinde nereyi kapsadığına bakılır.

        Task Edit(string op) => live.CallAsync("edit_locator", new() { ["op"] = op, ["time"] = x.StartBeat }, TimeSpan.FromSeconds(15), CancellationToken.None);
        try
        {
            await Edit("create").ConfigureAwait(false);
            await JumpAsync(await live.GetSessionAsync(CancellationToken.None).ConfigureAwait(false), x.StartBeat).ConfigureAwait(false);
        }
        finally
        {
            try { if ((await live.GetSessionAsync(CancellationToken.None).ConfigureAwait(false)).Locators.Any(l => Math.Abs(l.Time - x.StartBeat) < Same)) await Edit("delete").ConfigureAwait(false); }
            catch (Exception e) when (e is LiveToolException or McpException) { /* kalan locator'ı VerifyAsync bildirir */ }
        }
    }

    private async Task JumpAsync(SessionInfo s, double time)
    {
        for (var i = 0; i < s.Locators.Count; i++)
            if (Math.Abs(s.Locators[i].Time - time) < Same) { await live.CallAsync("transport", new() { ["action"] = "jump_to_locator", ["locator_index"] = i }, TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false); return; }
    }

    /// <summary>Sunucu kırpamadığında ham klibin bölümü kapsayıp kapsamadığına bakar. İstenirse geride kalan geçici kanalı siler; ses dosyası diskte kalır.</summary>
    /// <returns>Kapsama bilinmiyorsa null.</returns>
    private async Task<(bool? Covered, double? Offset)> LocateAsync(Section x, double tempo, JsonObject state, bool tidy)
    {
        try
        {
            var id = LiveGateway.S(state["track_id"]);
            if (id is null || (await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false)).Tracks.FirstOrDefault(t => t.Id == id) is not { } track) return (null, null);
            var clips = await live.GetArrangementAsync(track.Index, CancellationToken.None).ConfigureAwait(false);
            if (tidy && clips.Count <= 1) await live.CallAsync("delete_track", new() { ["track_index"] = track.Index, ["expected_track_id"] = id }, TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);
            if (clips is not [.., var c]) return (null, null);
            // Son anda birkaç milisaniye eksik kalması dinlemeyi bozmaz.
            var covered = c.Start <= x.StartBeat + 0.05 && c.End >= x.EndBeat - 0.25;
            return (covered, covered ? Math.Max(0, (x.StartBeat - c.Start) * 60 / tempo) : null);
        }
        catch (Exception e) when (e is LiveToolException or McpException) { return (null, null); }
    }

    /// <summary>
    /// Kullanıcı "dinle" dediğinde kart çıkarmadan kaydeder: çalan Live durdurulur, açık kayıt kolları kayıt boyunca kapatılır ve sonunda geri açılır.
    /// Live o anda kayıttaysa ya da kolu açık kanal kilitliyse dokunmaz, nedenini bildirir.
    /// </summary>
    public async Task<RecordingResult> ListenAsync(Section section, IReadOnlyList<FeatureState> features, IReadOnlySet<string> locked, IProgress<double>? progress, CancellationToken ct)
    {
        static RecordingResult No(string why) => new(RecordingStatus.Failed, null, null, why, []);
        var s = await live.GetSessionAsync(ct).ConfigureAwait(false);
        if (s.RecordMode) return No(L.T("record.recordMode"));
        var n = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
        var armed = n.Tracks.Where(t => t.Armed).ToList();
        if (armed.Where(t => locked.Contains(t.Id)).ToList() is { Count: > 0 } kept) return No(L.F("record.armed", string.Join(", ", kept.Select(n.DisplayName))));
        // Düzeltilemeyecek bir engel varsa Live'a hiç dokunulmaz.
        if (features.FirstOrDefault(f => f.Feature == Feature.Record) is not { Enabled: true }) return No(features.FirstOrDefault(f => f.Feature == Feature.Record)?.Reason ?? L.T("feature.noLive"));
        if (section.StartBeat < 0 || section.Seconds(s.Tempo) <= 0) return No(L.T("section.invalidBars"));
        if (section.Seconds(s.Tempo) > MaxSeconds) return No(L.F("record.tooLong", section.Seconds(s.Tempo), MaxSeconds));

        var off = new List<TrackSummary>();
        RecordingResult r;
        try
        {
            if (s.IsPlaying)
            {
                await live.CallAsync("transport", new() { ["action"] = "stop" }, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                for (var i = 0; i < 10 && (await live.GetSessionAsync(ct).ConfigureAwait(false)).IsPlaying; i++) await Task.Delay(100, ct).ConfigureAwait(false);
            }
            // Yanıt gelmese de kol kapanmış olabilir; bu yüzden önce listeye girer.
            foreach (var t in armed) { ct.ThrowIfCancellationRequested(); off.Add(t); await live.SetTrackAsync(t.Index, t.Id, "arm", false, CancellationToken.None).ConfigureAwait(false); }
            r = await RecordAsync(section, AudioRole.File, features, true, progress, ct, tidy: true).ConfigureAwait(false);
        }
        catch (Exception e) when (e is LiveToolException or McpException) { r = No(L.F("record.failed", e.Message)); }
        catch (OperationCanceledException) { await RearmAsync(off).ConfigureAwait(false); throw; }
        return await RearmAsync(off).ConfigureAwait(false) is { Length: > 0 } left ? r with { CleanupProblems = [.. r.CleanupProblems, L.F("record.rearmFailed", left)] } : r;
    }

    /// <returns>Kolu geri açılamayan kanalların adları; hepsi açıldıysa boş.</returns>
    private async Task<string> RearmAsync(IReadOnlyList<TrackSummary> off)
    {
        if (off.Count == 0) return "";
        try
        {
            foreach (var t in (await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false)).Tracks.Where(t => !t.Armed && off.Any(o => o.Id == t.Id)))
                try { await live.SetTrackAsync(t.Index, t.Id, "arm", true, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception e) when (e is LiveToolException or McpException) { /* aşağıda yeniden okunur */ }
            var now = await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false);
            return string.Join(", ", off.Where(o => now.Tracks.Any(t => t.Id == o.Id && !t.Armed)).Select(o => o.Name));
        }
        catch (Exception e) when (e is LiveToolException or McpException) { return string.Join(", ", off.Select(o => o.Name)); }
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
            if (s.Locators.Any(l => !before.Locators.Any(b => Math.Abs(b.Time - l.Time) < Same))) problems.Add(L.T("record.locatorLeft"));
            var known = tracks.Tracks.Select(t => t.Id).ToHashSet();
            if (n.Tracks.Where(t => !known.Contains(t.Id)).ToList() is { Count: > 0 } extra) problems.Add(L.F("record.trackLeft", string.Join(", ", extra.Select(t => t.Name))));
            if (n.Tracks.Any(t => t.Armed)) problems.Add(L.T("record.stillArmed"));
        }
        catch (Exception e) when (e is LiveToolException or McpException) { problems.Add(L.F("record.verifyFailed", e.Message)); }
        return problems;
    }
}
