using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Execution;

/// <summary>
/// Onaylanan araç çağrılarını sırayla yürütür. Her çağrıdan önce set, sıra, kilit, hedef cihaz ve eski değer yeniden okunur.
/// Bir adım kesinleşmezse kalanlar çalışmaz; yalnız locator ve transport gibi başka adımın dayanmadığı bir çağrının açıkça reddi planı durdurmaz.
/// Hiçbir çağrı kendiliğinden yinelenmez.
/// </summary>
public sealed class ActionRunner(LiveGateway live, ActionJournal journal, LockBook locks, StopGate stop)
{
    private readonly SemaphoreSlim _single = new(1, 1);
    private readonly ActionState _state = new(live);
    public TimeSpan ProbeDelay { get; init; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(90);

    public async Task<IReadOnlyList<ActionResult>> ApplyAsync(string batch, string title, PlanContext context, IReadOnlyList<ActionStep> steps, IProgress<ActionResult>? progress, CancellationToken ct, string? basis = null)
    {
        await _single.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = new List<ActionResult>();
            var created = new List<(ActionRecord Record, string Id)>();
            var order = context.TrackOrder;
            foreach (var s in steps)
            {
                ActionResult r;
                if (results.Any(Halts)) r = new(s, ActionOutcome.NotRun, L.T("exec.notRun"));
                else (r, order) = await RunAsync(batch, title, basis, context.Set, order, s, created, ct).ConfigureAwait(false);
                results.Add(r);
                progress?.Report(r);
            }
            // Yeni kanallara sonraki adımlar da yazar; geri almanın karşılaştıracağı son hâl bu yüzden en sonda alınır.
            foreach (var (record, id) in created)
                try
                {
                    var n = await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false);
                    if (n.Tracks.FirstOrDefault(t => t.Id == id) is not { } t) continue;
                    var print = await _state.FingerprintAsync(t.Index, CancellationToken.None).ConfigureAwait(false);
                    var now = journal.Items.First(x => x.Id == record.Id);
                    var data = (JsonObject)now.Undo!.Data.DeepClone();
                    ((JsonObject)data["tracks"]!)[id] = print;
                    journal.Record(now with { Undo = new(UndoKind.Track, data) });
                }
                catch (Exception e) when (e is LiveToolException or McpException) { journal.Record(journal.Items.First(x => x.Id == record.Id) with { Undo = null, Note = L.T("action.noUndoRead") }); }
            return results;
        }
        finally { _single.Release(); }
    }

    /// <summary>Bu sonuçtan sonra kalan adımlar çalıştırılmaz mı?</summary>
    public static bool Halts(ActionResult r) => !r.Ok && !(ActionCatalog.Minor(r.Step.Tool) && r.Outcome is ActionOutcome.NotApplied or ActionOutcome.Mismatch);

    private async Task<(ActionResult, IReadOnlyList<string>)> RunAsync(string batch, string title, string? basis, SetIdentity set, IReadOnlyList<string> order, ActionStep s, List<(ActionRecord, string)> created, CancellationToken ct)
    {
        (ActionResult, IReadOnlyList<string>) Fail(ActionOutcome o, string m) => (new(s, o, m), order);
        if (stop.IsStopped || ct.IsCancellationRequested) return Fail(ActionOutcome.Stopped, L.T("exec.stopped"));
        var kind = ActionCatalog.KindOf(s.Tool);
        var a = (JsonObject)s.Arguments.DeepClone();
        var ids = new List<string>();
        Dictionary<string, ActionCell>? cells = null;
        List<string>? devices = null;
        List<(string, double, double)>? clips = null;
        double? cursor = null;
        JsonObject? clip = null;
        JsonArray? notes = null;
        string? name = null;
        var had = false;
        List<List<string>>? chains = null;
        List<string>? target = null;
        (string? Type, string? Channel, List<string> Types, List<string> Channels)? route = null;
        var returns = 0;
        var slot = kind == ActionKind.WritesClip ? ActionCatalog.Slot(s.Tool, a) : null;
        try
        {
            if (s.Item is { } item) await FreshenAsync(item, LiveGateway.S(a["uri"]) ?? LiveGateway.S(a["rack_uri"]), ct).ConfigureAwait(false);
            var session = await live.GetSessionAsync(ct).ConfigureAwait(false);
            var n = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
            if (new SetIdentity(n.Scope, session.FilePath, session.SetName) != set) return Fail(ActionOutcome.Stale, L.T("exec.setChanged"));
            if (!n.Tracks.Select(t => t.Id).SequenceEqual(order)) return Fail(ActionOutcome.Stale, L.T("exec.orderChanged"));
            foreach (var t in s.Tracks)
            {
                if (t.Index >= n.Tracks.Count || t.Id is not null && n.Tracks[t.Index].Id != t.Id) return Fail(ActionOutcome.Stale, L.T("exec.orderChanged"));
                ids.Add(n.Tracks[t.Index].Id);
                name ??= n.Tracks[t.Index].Name;
            }
            returns = n.Returns.Count;
            if (s.DeviceName is not null && ActionCatalog.Target(s.Tool, a) is var (at, di) && (await _state.DevicesAsync(at, ct).ConfigureAwait(false)).ElementAtOrDefault(di) != s.DeviceName) return Fail(ActionOutcome.Stale, L.F("action.deviceMoved", s.DeviceName));
            switch (kind)
            {
                case ActionKind.Settings:
                    if (s.Tool == "set_track_settings" && await _state.MatchRoutesAsync(a, ct).ConfigureAwait(false) is { } lost) return Fail(ActionOutcome.Blocked, L.F("action.noRoute", lost.Name, string.Join(", ", lost.Options.Take(40))));
                    (cells, var problem) = await _state.ReadAsync(s.Tool, a, ct).ConfigureAwait(false);
                    if (problem is not null) return Fail(ActionOutcome.Blocked, problem);
                    foreach (var (k, old) in s.Before ?? new Dictionary<string, ActionCell>())
                        if (!cells.TryGetValue(k, out var c) || !ActionState.Same(old.Value, c.Value)) return Fail(ActionOutcome.Stale, L.F("exec.valueChanged", ActionState.Show(old), cells.TryGetValue(k, out var now) ? ActionState.Show(now) : "–"));
                    break;
                case ActionKind.Automation:
                    had = (await _state.EnvelopeAsync(a, ct).ConfigureAwait(false)).Has;
                    // Onaydan sonra çizilen otomasyonun üstüne yazılmaz.
                    if (had && s.Warning is null) return Fail(ActionOutcome.Stale, L.F("action.automationAppeared", a["parameter"]));
                    devices = await _state.DevicesAsync(a, ct).ConfigureAwait(false);
                    break;
                case ActionKind.Routing:
                    var way = await _state.RoutingAsync(a, ct).ConfigureAwait(false);
                    route = way;
                    if (s.Before is { } b && (!ActionState.Same(b["type"].Value, way.Type) || !ActionState.Same(b["channel"].Value, way.Channel))) return Fail(ActionOutcome.Stale, L.F("exec.valueChanged", ActionState.Show(b["type"]), way.Type));
                    var options = (string?)a["field"] == "input_routing_type" ? way.Types : way.Channels;
                    if (ActionCatalog.Pick(options, (string?)a["display_name"] ?? "") is not { } offered) return Fail(ActionOutcome.Blocked, L.F("action.noRoute", a["display_name"], string.Join(", ", options.Take(40))));
                    a["display_name"] = offered;
                    devices = await _state.DevicesAsync(a, ct).ConfigureAwait(false);
                    break;
                case ActionKind.Moves:
                    devices = await _state.DevicesAsync(ActionCatalog.Target(s.Tool, a)!.Value.Where, ct).ConfigureAwait(false);
                    target = await _state.DevicesAsync(Destination(a), ct).ConfigureAwait(false);
                    break;
                case ActionKind.Permanent when s.Tool == "insert_rack_chain": chains = await _state.ChainsAsync(a, LiveGateway.I(a["device_index"]) ?? 0, ct).ConfigureAwait(false); break;
                case ActionKind.AddsDevice when a["rack_index"] is not null: chains = await _state.ChainsAsync(a, LiveGateway.I(a["rack_index"]) ?? 0, ct).ConfigureAwait(false); break;
                case ActionKind.AddsDevice: devices = await _state.DevicesAsync(a, ct).ConfigureAwait(false); break;
                case ActionKind.WritesClip:
                    clip = await _state.ClipAsync(slot!.Value.Track, slot.Value.Slot, ct).ConfigureAwait(false);
                    if (clip is not null) notes = await _state.NotesAsync(slot.Value.Track, slot.Value.Slot, ct).ConfigureAwait(false);
                    // Onaydan sonra yuvaya klip konduysa üstüne yazılmaz.
                    if (clip is not null && s.Warning is null && !WrittenHere(batch, ids, slot.Value.Slot)) return Fail(ActionOutcome.Stale, L.F("action.slotTaken", LiveGateway.S(clip["name"]) is { Length: > 0 } cn ? cn : L.T("action.unnamed")));
                    break;
                case ActionKind.Permanent when s.Tool == "delete_device": devices = await _state.DevicesAsync(a, ct).ConfigureAwait(false); break;
                case ActionKind.Permanent when s.Tool == "delete_arrangement_clip":
                    clips = await _state.ArrangementAsync(s.Tracks[0].Index, ct).ConfigureAwait(false);
                    if (LiveGateway.I(a["arrangement_clip_index"]) is not { } ci || ci < 0 || ci >= clips.Count || s.Before?["clip"].Value is JsonArray want && !SameClip(want, clips[ci])) return Fail(ActionOutcome.Stale, L.T("action.clipMoved"));
                    break;
                case ActionKind.WritesArrangement:
                    clips = await _state.ArrangementAsync(s.Tracks[0].Index, ct).ConfigureAwait(false);
                    if (!session.IsPlaying) cursor = session.SongTime;
                    var start = LiveGateway.D(a["destination_time"]) ?? 0;
                    var length = LiveGateway.D((await _state.ClipAsync(s.Tracks[0].Index, LiveGateway.I(a["clip_index"]) ?? 0, ct).ConfigureAwait(false))?["length"]);
                    if (length is null) return Fail(ActionOutcome.Blocked, L.T("action.emptySlot"));
                    if ((s.Warning is null || s.Reversible) && clips.Any(c => c.Item2 < start + length - 1e-6 && c.Item3 > start + 1e-6)) return Fail(ActionOutcome.Stale, L.T("action.rangeTaken"));
                    break;
            }
        }
        catch (OperationCanceledException) { return Fail(ActionOutcome.Stopped, L.T("exec.stopped")); }
        catch (Exception e) when (e is LiveToolException or McpException) { return Fail(ActionOutcome.Blocked, L.F("exec.preReadFailed", e.Message)); }

        if (ids.FirstOrDefault(locks.IsLocked) is not null || ActionCatalog.TouchesAll(s.Tool) && locks.All.Count > 0) return Fail(ActionOutcome.Blocked, L.T("plan.locked"));
        if (stop.IsStopped || ct.IsCancellationRequested) return Fail(ActionOutcome.Stopped, L.T("exec.stopped"));
        if (ids.Count > 0 && ((string?)a["track_type"] ?? "track") == "track" && live.Tools[s.Tool].InputSchema["properties"]?["expected_track_id"] is not null) a["expected_track_id"] = ids[0];

        if (kind == ActionKind.Bridge && s.Tracks.Count > 0) a["expected_track_name"] = name;

        var record = new ActionRecord(s.Id, batch, DateTimeOffset.Now, set, title, s.Tool, s.Arguments, s.Title, s.Detail, ids) { Basis = basis };
        journal.Record(record);
        JsonObject reply = [];
        string? uncertain = null, operation = null;
        // Başlayan çağrı iptal edilmez; sonucu okunmadan bırakmak daha belirsizdir.
        try { reply = await live.CallAsync(s.Tool, a, CallTimeout, CancellationToken.None).ConfigureAwait(false); }
        catch (LiveToolException e) when (e.Error.MayHaveApplied == false) { journal.Record(record with { Status = JournalStatus.NotApplied, Note = e.Message }); return Fail(ActionOutcome.NotApplied, L.F("exec.rejected", e.Message)); }
        catch (LiveToolException e) { (uncertain, operation) = (e.Message, e.Error.OperationId); }
        catch (McpException e) when (e is ToolArgumentException or ToolUnavailableException) { journal.Record(record with { Status = JournalStatus.NotApplied, Note = e.Message }); return Fail(ActionOutcome.NotApplied, L.F("exec.rejected", e.Message)); }
        catch (McpException e) { uncertain = e.Message; }

        if (uncertain is not null)
        {
            await Task.Delay(ProbeDelay).ConfigureAwait(false);
            string? state = null;
            if (operation is not null) try { state = await live.GetOperationStateAsync(operation, CancellationToken.None).ConfigureAwait(false); } catch (Exception e) when (e is LiveToolException or McpException) { }
            if (state is "failed" or "cancelled_before_start") { journal.Record(record with { Status = JournalStatus.NotApplied, Note = uncertain }); return Fail(ActionOutcome.NotApplied, L.F("exec.rejected", uncertain)); }
            journal.Record(record with { Status = JournalStatus.Unknown, Note = uncertain });
            return Fail(ActionOutcome.Unknown, L.F("action.unknownResult", uncertain));
        }

        try
        {
            var after = await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false);
            var next = after.Tracks.Select(t => t.Id).ToList();
            // Çağrı sürerken sette başka bir değişiklik de olduysa hangisinin Pilot'a ait olduğu bilinemez; geri alma da kapalı kalır.
            if (!Expected(s, order, next))
            {
                journal.Record(record with { Status = JournalStatus.Unknown, Note = L.T("action.setMoved") });
                return Fail(ActionOutcome.Unknown, L.T("action.setMoved"));
            }
            var (outcome, message, undo) = kind switch
            {
                ActionKind.Automation => await AutomatedAsync(s, a, had, devices!).ConfigureAwait(false),
                ActionKind.Routing => await RoutedAsync(s, a, route!.Value, devices!).ConfigureAwait(false),
                ActionKind.Moves => await MovedAsync(a, devices!, target!).ConfigureAwait(false),
                _ when s.Tool == "insert_rack_chain" || a["rack_index"] is not null => await RackedAsync(s, a, chains, reply).ConfigureAwait(false),
                _ when s.Tool == "create_track" && (string?)a["kind"] == "return" => after.Returns.Count != returns + 1 ? (ActionOutcome.Mismatch, L.T("action.noNewTrack"), null)
                    : (ActionOutcome.Verified, L.F("action.addedTracks", after.Returns[^1]), new ActionUndo(UndoKind.Return, new() { ["index"] = returns, ["name"] = after.Returns[^1] })),
                _ => await VerifyAsync(s, a, kind, order, after, cells, devices, clips, clip, notes, slot, ids, reply).ConfigureAwait(false),
            };
            // Live, klibi yerleştirirken imleci de oraya taşır; geri alma onu eski yerine koyabilsin diye iki konum da saklanır.
            if (undo is not null && cursor is { } from && await live.GetSessionAsync(CancellationToken.None).ConfigureAwait(false) is { IsPlaying: false } moved && Math.Abs(moved.SongTime - from) > 1e-3) (undo.Data["cursor_old"], undo.Data["cursor_left"]) = (from, moved.SongTime);
            record = record with { Status = outcome == ActionOutcome.Mismatch ? JournalStatus.Mismatch : JournalStatus.Verified, Undo = undo, Note = message };
            journal.Record(record);
            if (undo?.Kind == UndoKind.Track) created.AddRange(((JsonObject)undo.Data["tracks"]!).Select(t => (record, t.Key)));
            return (new(s, outcome, message), next);
        }
        catch (Exception e) when (e is LiveToolException or McpException)
        {
            journal.Record(record with { Status = JournalStatus.Unknown, Note = e.Message });
            return Fail(ActionOutcome.Unknown, L.F("action.unknownResult", e.Message));
        }
    }

    /// <summary>
    /// Sunucu tarayıcı öğelerini bir dakika hatırlar; onay daha uzun sürerse adresi bulamaz ve yüklemeyi reddeder. Öğenin klasörü yeniden okununca
    /// ya da aynı ad aranınca hatırlar. Live 11'de efektler alt klasörlerdedir ve arama oraya inmez; bu yüzden önce klasöre bakılır.
    /// Yalnız okur. Arama olmazsa yükleme yine denenir, son sözü Live söyler.
    /// </summary>
    private async Task FreshenAsync(string item, string? uri, CancellationToken ct)
    {
        if (uri is null) return;
        if (HandleBook.FolderOf(uri) is { } folder && live.Tools.ContainsKey("browse_library"))
            try
            {
                var found = await live.ReadRawAsync("browse_library", new() { ["path"] = folder }, ct).ConfigureAwait(false);
                if ((found["items"] as JsonArray ?? []).Any(x => LiveGateway.S(x?["uri"]) == uri)) return;
            }
            catch (Exception e) when (e is LiveToolException or McpException) { }
        if (!live.Tools.ContainsKey("search_browser")) return;
        try { await live.ReadRawAsync("search_browser", new() { ["query"] = item, ["category"] = HandleBook.RootOf(uri), ["max_results"] = 100 }, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is LiveToolException or McpException) { }
    }

    // Planın kendi yerleştirdiği klibin adı önceden bilinmeyebilir; yeri her zaman bilinir.
    private static bool SameClip(JsonArray want, (string Name, double Start, double End) c) =>
        Math.Abs((double)want[1]! - c.Start) < 1e-3 && Math.Abs((double)want[2]! - c.End) < 1e-3 && ((string?)want[0] is null or "" || (string?)want[0] == c.Name);

    /// <summary>Kanal listesi yalnız bu adımın yapacağı kadar mı değişti?</summary>
    private static bool Expected(ActionStep s, IReadOnlyList<string> order, List<string> next)
    {
        if (s.Tool == "delete_track" && s.Tracks.Count > 0) return next.SequenceEqual(order) || next.SequenceEqual(order.Where((_, i) => i != s.Tracks[0].Index));
        if (ActionCatalog.KindOf(s.Tool) != ActionKind.AddsTracks) return next.SequenceEqual(order);
        var most = s.Tool switch { "setup_session" => (s.Arguments["tracks"] as JsonArray)?.Count ?? 0, "apply_recipe" => 3, _ => 1 };
        return next.Where(order.Contains).SequenceEqual(order) && next.Count - order.Count <= most;
    }

    private bool WrittenHere(string batch, List<string> ids, int slot) => journal.Items.Any(r => r.Batch == batch && r.Status == JournalStatus.Verified && r.TrackIds.Intersect(ids).Any()
        && (r.Tool == "apply_recipe" || ActionCatalog.KindOf(r.Tool) == ActionKind.WritesClip && ActionCatalog.Slot(r.Tool, r.Arguments)?.Slot == slot)) || journal.Items.Any(r => r.Batch == batch && r.Undo?.Kind == UndoKind.Track && ids.Any(((JsonObject)r.Undo.Data["tracks"]!).ContainsKey));

    private async Task<(ActionOutcome, string, ActionUndo?)> VerifyAsync(ActionStep s, JsonObject a, ActionKind kind, IReadOnlyList<string> order, Snapshot after, Dictionary<string, ActionCell>? cells, List<string>? devices,
        List<(string Name, double Start, double End)>? clips, JsonObject? clip, JsonArray? notes, (int Track, int Slot)? slot, List<string> ids, JsonObject reply)
    {
        var ct = CancellationToken.None;
        (ActionOutcome, string, ActionUndo?) Verified(ActionUndo? u, string? m = null) => (ActionOutcome.Verified, m ?? L.T("action.verified"), u);
        (ActionOutcome, string, ActionUndo?) Accepted(string? m = null) => (ActionOutcome.Accepted, m ?? L.T("action.accepted"), null);
        switch (kind)
        {
            case ActionKind.Settings:
                var (now, _) = await _state.ReadAsync(s.Tool, a, ct).ConfigureAwait(false);
                var wanted = ActionState.Wanted(s.Tool, a);
                var old = new JsonObject();
                var left = new JsonObject();
                foreach (var (k, c) in cells!) if (now.TryGetValue(k, out var x)) { old[k] = c.Value?.DeepClone(); left[k] = x.Value?.DeepClone(); }
                var undo = old.Count == wanted.Count ? new ActionUndo(UndoKind.Settings, new() { ["old"] = old, ["left"] = left }) : null;
                if (now.Where(x => !ActionState.Reached(wanted[x.Key], x.Value)).Select(x => L.F("exec.mismatch", ActionState.Show(wanted[x.Key]), ActionState.Show(x.Value))).ToList() is { Count: > 0 } off) return (ActionOutcome.Mismatch, string.Join(" ", off), undo);
                return now.Count == wanted.Count ? Verified(undo) : Accepted();
            case ActionKind.AddsTracks:
                var fresh = after.Tracks.Where(t => !order.Contains(t.Id)).ToList();
                if (fresh.Count == 0) return (string?)a["kind"] is "return" or "take_lane" ? Accepted() : (ActionOutcome.Mismatch, L.T("action.noNewTrack"), null);
                return Verified(new(UndoKind.Track, new() { ["tracks"] = new JsonObject(fresh.Select(t => KeyValuePair.Create(t.Id, (JsonNode?)null))) }), L.F("action.addedTracks", string.Join(", ", fresh.Select(t => t.Name))));
            case ActionKind.AddsDevice:
                var list = await _state.DevicesAsync(a, ct).ConfigureAwait(false);
                if (list.SequenceEqual(devices!)) return (ActionOutcome.Mismatch, L.T("action.noNewDevice"), null);
                if (list.Count != devices!.Count + 1) return Accepted(L.F("action.devicesNow", string.Join(", ", list)));
                var at = 0;
                while (at < devices.Count && devices[at] == list[at]) at++;
                return Verified(new(UndoKind.Device, new() { ["index"] = at, ["type"] = (string?)a["track_type"] ?? "track", ["track"] = LiveGateway.I(a["track_index"]) ?? 0, ["left"] = new JsonArray([.. list.Select(x => (JsonNode)x)]) }), L.F("action.addedDevice", list[at]));
            case ActionKind.WritesClip:
                var (t0, c0) = slot!.Value;
                if (await _state.ClipAsync(t0, c0, ct).ConfigureAwait(false) is not { } made) return (ActionOutcome.Mismatch, L.T("action.noClip"), null);
                var written = await _state.NotesAsync(t0, c0, ct).ConfigureAwait(false);
                var data = new JsonObject { ["slot"] = c0, ["left"] = written?.DeepClone(), ["length"] = made["length"]?.DeepClone() };
                if (clip is null) return Verified(new(UndoKind.Clip, data), written is null ? null : L.F("action.clipNotes", written.Count));
                if (notes is null || written is null) return Accepted();
                data["old"] = notes;
                data["loop_start"] = clip["loop_start"]?.DeepClone();
                data["loop_end"] = clip["loop_end"]?.DeepClone();
                return Verified(new(UndoKind.Notes, data), L.F("action.clipNotes", written.Count));
            case ActionKind.WritesArrangement:
                var line = await _state.ArrangementAsync(s.Tracks[0].Index, ct).ConfigureAwait(false);
                var rest = line.ToList();
                foreach (var c in clips!) rest.Remove(c);
                if (rest.Count == 0) return (ActionOutcome.Mismatch, L.T("action.noClip"), null);
                return Verified(rest.Count == 1 && line.Count == clips.Count + 1 ? new(UndoKind.Arrangement, new() { ["name"] = rest[0].Name, ["start"] = rest[0].Start, ["end"] = rest[0].End }) : null);
            case ActionKind.Bridge:
                // Köprü sonucu kendisi geri okur; kanalın işlemden önceki ve sonraki özeti geri almayı denetler.
                var back = reply["undo"] is JsonObject u ? new ActionUndo(UndoKind.Bridge, new() { ["tool"] = u["tool"]?.DeepClone(), ["arguments"] = u["arguments"]?.DeepClone(), ["old"] = reply["digest_before"]?.DeepClone(), ["left"] = reply["digest_after"]?.DeepClone() }) : null;
                return reply["mismatch"] is JsonArray { Count: > 0 } wrong ? (ActionOutcome.Mismatch, string.Join(" ", wrong.Select(x => (string?)x)), back) : Verified(back);
            case ActionKind.Permanent:
                if (s.Tool == "delete_track" && ids.Count > 0) return after.Tracks.Any(t => t.Id == ids[0]) ? (ActionOutcome.Mismatch, L.T("action.stillThere"), null) : Verified(null);
                switch (s.Tool)
                {
                    case "create_locator":
                        var cue = LiveGateway.D(a["time"]) ?? 0;
                        return (await live.GetSessionAsync(ct).ConfigureAwait(false)).Locators.Any(l => Math.Abs(l.Time - cue) < 1e-2) ? Verified(null) : (ActionOutcome.Mismatch, L.T("action.noLocator"), null);
                    case "delete_arrangement_clip":
                        var kept = clips!.Where((_, i) => i != LiveGateway.I(a["arrangement_clip_index"])).ToList();
                        return (await _state.ArrangementAsync(s.Tracks[0].Index, ct).ConfigureAwait(false)).SequenceEqual(kept) ? Verified(null) : (ActionOutcome.Mismatch, L.T("action.stillThere"), null);
                    case "delete_clip":
                        return await _state.ClipAsync(s.Tracks[0].Index, LiveGateway.I(a["clip_index"]) ?? 0, ct).ConfigureAwait(false) is null ? Verified(null) : (ActionOutcome.Mismatch, L.T("action.stillThere"), null);
                    case "delete_device":
                        return (await _state.DevicesAsync(a, ct).ConfigureAwait(false)).SequenceEqual(devices!.Where((_, i) => i != LiveGateway.I(a["device_index"]))) ? Verified(null) : (ActionOutcome.Mismatch, L.T("action.stillThere"), null);
                    default: return Accepted();
                }
            case ActionKind.Passing when s.Tool == "transport" && (string?)a["action"] is "play" or "continue" or "stop" or "seek":
                var t1 = await live.GetSessionAsync(ct).ConfigureAwait(false);
                var there = (string?)a["action"] switch { "stop" => !t1.IsPlaying, "seek" => t1.IsPlaying || Math.Abs(t1.SongTime - (LiveGateway.D(a["time"]) ?? 0)) < 1e-2, _ => t1.IsPlaying };
                return there ? Verified(null) : (ActionOutcome.Mismatch, L.T("action.transportOff"), null);
            default: return Accepted();
        }
    }

    /// <summary>
    /// Planın eklediği cihazların açık ayarları. Live cihazı kendi varsayılanlarıyla yükler; model bunları bir sonraki iletide hazır bulur,
    /// görmediği bir varsayılan (ör. dedektör filtresi) yüzünden yanlış karar vermez.
    /// </summary>
    public async Task<IReadOnlyList<string>> NewDevicesAsync(string batch, CancellationToken ct)
    {
        const int most = 6, longest = 1400;
        var lines = new List<string>();
        try
        {
            var n = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
            foreach (var r in journal.Items.Where(r => r.Batch == batch && r.Status == JournalStatus.Verified && r.Undo?.Kind == UndoKind.Device).Take(most))
            {
                var d = r.Undo!.Data;
                var type = (string?)d["type"] ?? "track";
                var track = r.TrackIds.Count > 0 ? n.Tracks.FirstOrDefault(t => t.Id == r.TrackIds[0])?.Index : LiveGateway.I(d["track"]);
                if (track is null || LiveGateway.I(d["index"]) is not { } at || (d["left"] as JsonArray)?.ElementAtOrDefault(at)?.ToString() is not { } name) continue;
                var where = new JsonObject { ["track_index"] = track, ["track_type"] = type };
                // Sonraki adımlar zinciri kaydırdıysa yalnız adı tek olan cihaz okunur.
                var chain = await _state.DevicesAsync(where, ct).ConfigureAwait(false);
                if (chain.ElementAtOrDefault(at) != name) { if (chain.Count(x => x == name) != 1) continue; at = chain.IndexOf(name); }
                where["device_index"] = at;
                var ps = (await live.ReadRawAsync("get_device_parameters", where, ct).ConfigureAwait(false))["parameters"] as JsonArray ?? [];
                var text = string.Join(", ", ps.OfType<JsonObject>().Where(p => p["is_enabled"] is null || LiveGateway.B(p["is_enabled"])).Select(p => $"{LiveGateway.S(p["name"])}: {LiveGateway.S(p["display"]) ?? ActionState.Show(p["value"])}"));
                lines.Add($"{r.Title}, {name}: {(text.Length > longest ? text[..longest] + "…" : text)}");
            }
        }
        catch (Exception e) when (e is LiveToolException or McpException or OperationCanceledException) { }
        return lines;
    }

    /// <summary>Son geri almada klip kalktığı hâlde Arrangement'ta kalan otomasyon çizgileri. Live bunları dışarıdan sildirmez; kullanıcıya söylenir.</summary>
    public IReadOnlyList<string> LeftBehind { get; private set; } = [];

    /// <summary>Kaldırılan Arrangement klibinin kaynağındaki otomasyonlardan kanalda hâlâ etkin olanlar.</summary>
    private async Task<IEnumerable<string>> LanesAsync(ActionRecord r, Snapshot n)
    {
        var left = new List<string>();
        if (n.Tracks.FirstOrDefault(t => t.Id == r.TrackIds.ElementAtOrDefault(0)) is not { } t || LiveGateway.I(r.Arguments["clip_index"]) is not { } slot) return left;
        try
        {
            for (var i = 0; i < t.Devices.Count; i++)
                foreach (var p in (await live.GetDeviceParametersAsync(t.Index, i, null, CancellationToken.None).ConfigureAwait(false)).Parameters.Where(p => p.AutomationState != 0))
                    if (LiveGateway.B((await live.ReadRawAsync("read_automation", new() { ["track_index"] = t.Index, ["clip_index"] = slot, ["device_index"] = i, ["parameter"] = p.Name, ["times"] = new JsonArray(0.5) }, CancellationToken.None).ConfigureAwait(false))["has_envelope"])) left.Add($"{t.Name}: {t.Devices[i]} {p.Name}");
        }
        catch (Exception e) when (e is LiveToolException or McpException) { }
        return left;
    }

    /// <summary>Bir planın Pilot'un ekleyip değiştirdiği kısmını sondan başa geri alır. Sonradan değişen parçaya dokunmaz.</summary>
    /// <param name="trackId">Verilirse yalnız bu kanaldaki değişiklikler geri alınır.</param>
    public async Task<IReadOnlyList<(ActionRecord Record, bool Restored, string Message)>> UndoAsync(string batch, CancellationToken ct, string? trackId = null)
    {
        await _single.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var output = new List<(ActionRecord, bool, string)>();
            var gone = new HashSet<string>();
            var kept = new HashSet<string>();
            var lanes = new List<string>();
            var asked = new HashSet<string>();
            LeftBehind = lanes;
            var all = journal.Items.Where(r => r.Batch == batch && r.CanUndo && (trackId is null || Of(r, trackId))).Reverse().ToList();
            var added = all.Where(r => r.Undo!.Kind == UndoKind.Track).SelectMany(r => ((JsonObject)r.Undo!.Data["tracks"]!).Select(t => t.Key)).ToHashSet();
            // Var olan kanalın çıkışı ve yan zinciri, bağlandığı kanal silinmeden önce eski yerine döner. Live hedefi silinen kanalı kendiliğinden "Sends Only" yapar; kanal ana çıkışta susar.
            bool First(ActionRecord r) => !r.TrackIds.Any(added.Contains) && (r.Undo!.Kind == UndoKind.Routing || r.Undo.Kind == UndoKind.Settings && ((JsonObject)r.Undo.Data["old"]!).Any(x => x.Key.Contains("_routing_")));
            // Pilot'un eklediği kanal dokunulmadan duruyorsa içindekilerle birlikte tek seferde kalkar.
            foreach (var r in all.OrderBy(r => r.Undo!.Kind == UndoKind.Track ? 1 : First(r) ? 0 : 2))
            {
                if (ct.IsCancellationRequested) { output.Add((r, false, L.T("exec.stopped"))); continue; }
                if (r.Undo!.Kind != UndoKind.Track && r.TrackIds.Any(gone.Contains)) { await CursorAsync(r).ConfigureAwait(false); Done(r, L.T("action.goneWithTrack")); continue; }
                if (r.Undo.Kind != UndoKind.Track && r.TrackIds.Any(kept.Contains)) { output.Add((r, false, L.T("action.trackChanged"))); continue; }
                try
                {
                    var n = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
                    if (n.Scope != r.Set.Scope) { output.Add((r, false, L.T("action.undoSetChanged"))); continue; }
                    if (r.TrackIds.Any(locks.IsLocked)) { output.Add((r, false, L.T("plan.locked"))); continue; }
                    var problem = await UndoOneAsync(r, n, added, gone, kept, ct).ConfigureAwait(false);
                    if (problem is null)
                    {
                        await CursorAsync(r).ConfigureAwait(false);
                        Done(r, L.T("action.undone"));
                        if (r is { Tool: "duplicate_to_arrangement", Undo.Kind: UndoKind.Arrangement } && asked.Add($"{r.TrackIds.ElementAtOrDefault(0)}:{r.Arguments["clip_index"]}")) lanes.AddRange((await LanesAsync(r, n).ConfigureAwait(false)).Except(lanes));
                    }
                    else output.Add((r, false, problem));
                }
                catch (Exception e) when (e is LiveToolException or McpException) { output.Add((r, false, L.F("undo.failed", e.Message))); }
            }
            return output;

            void Done(ActionRecord r, string m) { journal.Record(r with { Status = JournalStatus.Undone, Note = m }); output.Add((r, true, m)); }
        }
        finally { _single.Release(); }
    }

    /// <summary>İmleci klip yerleştirilmeden önceki yerine koyar. Live çalıyorsa ya da imleç sonradan taşındıysa dokunmaz; başarısızlığı geri almayı bozmaz.</summary>
    private async Task CursorAsync(ActionRecord r)
    {
        if (LiveGateway.D(r.Undo!.Data["cursor_old"]) is not { } old || LiveGateway.D(r.Undo.Data["cursor_left"]) is not { } left) return;
        try
        {
            var s = await live.GetSessionAsync(CancellationToken.None).ConfigureAwait(false);
            if (!s.IsPlaying && Math.Abs(s.SongTime - left) <= 1e-3) await Write("transport", new() { ["action"] = "seek", ["time"] = old }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is LiveToolException or McpException) { }
    }

    private static JsonObject Destination(JsonObject a) => new() { ["track_index"] = LiveGateway.I(a["dst_track_index"]) ?? 0, ["track_type"] = LiveGateway.S(a["dst_track_type"]) ?? "track" };

    private async Task<(ActionOutcome, string, ActionUndo?)> AutomatedAsync(ActionStep s, JsonObject a, bool had, List<string> devices)
    {
        var now = await _state.EnvelopeAsync(a, CancellationToken.None).ConfigureAwait(false);
        if (s.Tool == "clear_automation") return now.Has ? (ActionOutcome.Mismatch, L.T("action.stillThere"), null) : (ActionOutcome.Verified, L.T("action.verified"), null);
        if (!now.Has) return (ActionOutcome.Mismatch, L.F("action.noAutomation", a["parameter"]), null);
        // Üstüne yazılan çizim Live'dan nokta nokta geri okunamaz; yalnız boşken yazılan otomasyon geri alınır.
        return (ActionOutcome.Verified, L.T("action.verified"), had ? null : new(UndoKind.Automation, new() { ["left"] = now.Samples, ["device"] = devices.ElementAtOrDefault(LiveGateway.I(a["device_index"]) ?? 0) }));
    }

    private async Task<(ActionOutcome, string, ActionUndo?)> RoutedAsync(ActionStep s, JsonObject a, (string? Type, string? Channel, List<string>, List<string>) old, List<string> devices)
    {
        var now = await _state.RoutingAsync(a, CancellationToken.None).ConfigureAwait(false);
        var undo = old.Type is null ? null : new ActionUndo(UndoKind.Routing, new() { ["old"] = new JsonArray(old.Type, old.Channel), ["left"] = new JsonArray(now.Type, now.Channel), ["device"] = devices.ElementAtOrDefault(LiveGateway.I(a["device_index"]) ?? 0) });
        var got = (string?)a["field"] == "input_routing_type" ? now.Type : now.Channel;
        return got == (string?)a["display_name"] ? (ActionOutcome.Verified, L.T("action.verified"), undo) : (ActionOutcome.Mismatch, L.F("exec.mismatch", a["display_name"], got ?? "–"), undo);
    }

    private async Task<(ActionOutcome, string, ActionUndo?)> MovedAsync(JsonObject a, List<string> from, List<string> to)
    {
        var (src, at) = ActionCatalog.Target("move_device", a)!.Value;
        var dst = Destination(a);
        var same = JsonNode.DeepEquals(src, dst) || (string?)src["track_type"] == "master" && (string?)dst["track_type"] == "master";
        var rest = from.Where((_, i) => i != at).ToList();
        if (same) to = rest;
        var index = LiveGateway.I(a["dst_device_index"]) is >= 0 and var x ? Math.Min(x, to.Count) : to.Count;
        List<string> want = [.. to.Take(index), from[at], .. to.Skip(index)];
        var now = await _state.DevicesAsync(dst, CancellationToken.None).ConfigureAwait(false);
        if (!now.SequenceEqual(want) || !same && !(await _state.DevicesAsync(src, CancellationToken.None).ConfigureAwait(false)).SequenceEqual(rest)) return (ActionOutcome.Mismatch, L.F("action.devicesNow", string.Join(", ", now)), null);
        return (ActionOutcome.Verified, L.F("action.devicesNow", string.Join(", ", now)), same ? new(UndoKind.Move, new() { ["type"] = src["track_type"]?.DeepClone(), ["track"] = src["track_index"]?.DeepClone(), ["from"] = index, ["to"] = at, ["left"] = new JsonArray([.. now.Select(d => (JsonNode)d)]) }) : null);
    }

    /// <summary>Rack'in içi: zincir eklendi mi, cihaz istenen zincire girdi mi? Pilot rack içinden tek parça silemez; rack'i kendisi açtıysa onunla kaldırır.</summary>
    private async Task<(ActionOutcome, string, ActionUndo?)> RackedAsync(ActionStep s, JsonObject a, List<List<string>>? before, JsonObject reply)
    {
        var chain = s.Tool == "insert_rack_chain";
        var now = before is null ? null : await _state.ChainsAsync(a, LiveGateway.I(a[chain ? "device_index" : "rack_index"]) ?? 0, CancellationToken.None).ConfigureAwait(false);
        if (now is null) return (ActionOutcome.Accepted, L.T("action.accepted"), null);
        if (chain) return now.Count == before!.Count + 1 ? (ActionOutcome.Verified, L.T("action.verified"), null) : (ActionOutcome.Mismatch, L.T("action.noChain"), null);
        var at = LiveGateway.I(a["chain_index"]) ?? 0;
        var (had, has) = (before!.ElementAtOrDefault(at), now.ElementAtOrDefault(at));
        return had is not null && has is not null && has.Count == had.Count + 1 ? (ActionOutcome.Verified, L.F("action.devicesNow", string.Join(", ", has)), null) : (ActionOutcome.Mismatch, L.T("action.noNewDevice"), null);
    }

    /// <summary>Bu planın açmadığı bir kanal sesini buraya gönderiyorsa onun adı. Böyle bir bus silinirse o kanal ana çıkışta susar.</summary>
    private async Task<string?> FedAsync(Snapshot n, TrackSummary bus, HashSet<string> added, CancellationToken ct)
    {
        if (bus.Type != "audio") return null;
        foreach (var t in n.Tracks.Where(t => !added.Contains(t.Id)))
            if (LiveGateway.S((await live.ReadRawAsync("get_track_info", new() { ["track_index"] = t.Index, ["include_routing"] = true }, ct).ConfigureAwait(false))["routing"]?["output_routing_type"]?["display_name"]) is { } to && ActionCatalog.Pick([to], bus.Name) is not null) return t.Name;
        return null;
    }

    private Task<JsonObject> Write(string tool, JsonObject a) => live.CallAsync(tool, a, CallTimeout, CancellationToken.None);

    private async Task<string?> UndoOneAsync(ActionRecord r, Snapshot n, HashSet<string> added, HashSet<string> gone, HashSet<string> kept, CancellationToken ct)
    {
        var d = r.Undo!.Data;
        var a = (JsonObject)r.Arguments.DeepClone();
        // Kimlik sabittir; kanal taşındıysa güncel sırası kullanılır.
        int? index = null;
        if (r.TrackIds.Count > 0)
        {
            if (n.Tracks.FirstOrDefault(t => t.Id == r.TrackIds[^1]) is not { } track) return L.T("plan.trackMissing");
            index = track.Index;
            if (a["track_index"] is not null) a["track_index"] = index;
        }
        switch (r.Undo.Kind)
        {
            case UndoKind.Track:
                foreach (var (id, print) in ((JsonObject)d["tracks"]!).Reverse())
                {
                    var now = await live.GetSnapshotAsync(ct).ConfigureAwait(false);
                    if (now.Tracks.FirstOrDefault(t => t.Id == id) is not { } t) continue;
                    if (locks.IsLocked(id)) { kept.Add(id); return L.T("plan.locked"); }
                    if (print is null || await _state.FingerprintAsync(t.Index, ct).ConfigureAwait(false) != (string?)print) { kept.Add(id); return L.T("action.trackChanged"); }
                    if (await FedAsync(now, t, added, ct).ConfigureAwait(false) is { } from) { kept.Add(id); return L.F("action.trackFed", from); }
                    await Write("delete_track", new() { ["track_index"] = t.Index, ["expected_track_id"] = id }).ConfigureAwait(false);
                    if ((await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false)).Tracks.Any(x => x.Id == id)) return L.T("action.stillThere");
                    gone.Add(id);
                }
                return null;
            case UndoKind.Settings:
                var (cells, problem) = await _state.ReadAsync(r.Tool, a, ct).ConfigureAwait(false);
                if (problem is not null) return problem;
                foreach (var (k, v) in (JsonObject)d["left"]!) if (!cells.TryGetValue(k, out var c) || !ActionState.Same(v, c.Value, 1e-5)) return L.F("undo.changedSince", c is null ? "–" : ActionState.Show(c));
                await Write(r.Tool, Restore(r.Tool, a, (JsonObject)d["old"]!)).ConfigureAwait(false);
                (cells, _) = await _state.ReadAsync(r.Tool, a, CancellationToken.None).ConfigureAwait(false);
                return ((JsonObject)d["old"]!).All(x => cells.TryGetValue(x.Key, out var c) && ActionState.Same(x.Value, c.Value, 1e-4)) ? null : L.F("undo.failed", L.T("action.valuesDiffer"));
            case UndoKind.Device:
                var at = new JsonObject { ["track_index"] = index ?? LiveGateway.I(d["track"]), ["track_type"] = (string?)d["type"] };
                var list = await _state.DevicesAsync(at, ct).ConfigureAwait(false);
                if (!list.SequenceEqual(((JsonArray)d["left"]!).Select(x => (string)x!))) return L.T("action.devicesChanged");
                var di = LiveGateway.I(d["index"])!.Value;
                at["device_index"] = di;
                await Write("delete_device", at).ConfigureAwait(false);
                list.RemoveAt(di);
                at.Remove("device_index");
                return (await _state.DevicesAsync(at, CancellationToken.None).ConfigureAwait(false)).SequenceEqual(list) ? null : L.T("action.stillThere");
            case UndoKind.Automation:
                if ((await _state.DevicesAsync(a, ct).ConfigureAwait(false)).ElementAtOrDefault(LiveGateway.I(a["device_index"]) ?? 0) != (string?)d["device"]) return L.T("action.devicesChanged");
                var drawn = await _state.EnvelopeAsync(a, ct).ConfigureAwait(false);
                if (!drawn.Has || !ActionState.SameSamples(drawn.Samples, d["left"])) return L.T("action.automationChanged");
                await Write("clear_automation", new(new[] { "track_index", "clip_index", "device_index", "parameter" }.Select(k => KeyValuePair.Create(k, a[k]?.DeepClone())))).ConfigureAwait(false);
                return (await _state.EnvelopeAsync(a, CancellationToken.None).ConfigureAwait(false)).Has ? L.T("action.stillThere") : null;
            case UndoKind.Routing:
                if ((await _state.DevicesAsync(a, ct).ConfigureAwait(false)).ElementAtOrDefault(LiveGateway.I(a["device_index"]) ?? 0) != (string?)d["device"]) return L.T("action.devicesChanged");
                var (was, mineNow) = ((JsonArray)d["old"]!, (JsonArray)d["left"]!);
                var way = await _state.RoutingAsync(a, ct).ConfigureAwait(false);
                if (way.Type != (string?)mineNow[0] || way.Channel != (string?)mineNow[1]) return L.F("undo.changedSince", $"{way.Type}, {way.Channel}");
                // Kaynak değişince Live kanalı kendiliğinden seçer; bu yüzden önce kaynak, sonra gerekiyorsa kanal yazılır.
                foreach (var (field, i) in new[] { ("input_routing_type", 0), ("input_routing_channel", 1) })
                {
                    if ((string?)was[i] is not { } value || (i == 0 ? way.Type : way.Channel) == value) continue;
                    await Write("set_device_routing", new() { ["track_index"] = index, ["device_index"] = a["device_index"]?.DeepClone(), ["field"] = field, ["display_name"] = value }).ConfigureAwait(false);
                    way = await _state.RoutingAsync(a, CancellationToken.None).ConfigureAwait(false);
                }
                return way.Type == (string?)was[0] && way.Channel == (string?)was[1] ? null : L.F("undo.failed", L.T("action.valuesDiffer"));
            case UndoKind.Move:
                var box = new JsonObject { ["track_index"] = index ?? LiveGateway.I(d["track"]), ["track_type"] = (string?)d["type"] };
                var chain = await _state.DevicesAsync(box, ct).ConfigureAwait(false);
                if (!chain.SequenceEqual(((JsonArray)d["left"]!).Select(x => (string)x!))) return L.T("action.devicesChanged");
                var (fromAt, toAt) = (LiveGateway.I(d["from"])!.Value, LiveGateway.I(d["to"])!.Value);
                await Write("move_device", new() { ["src_track_index"] = box["track_index"]?.DeepClone(), ["src_device_index"] = fromAt, ["dst_track_index"] = box["track_index"]?.DeepClone(), ["dst_device_index"] = toAt, ["src_track_type"] = (string?)d["type"], ["dst_track_type"] = (string?)d["type"] }).ConfigureAwait(false);
                var moved = chain[fromAt];
                chain.RemoveAt(fromAt);
                chain.Insert(toAt, moved);
                return (await _state.DevicesAsync(box, CancellationToken.None).ConfigureAwait(false)).SequenceEqual(chain) ? null : L.F("undo.failed", L.T("action.valuesDiffer"));
            case UndoKind.Return:
                // Pilot'un içine koydukları daha önce geri alınmıştır. Hâlâ cihaz varsa ya da bir kanal buraya ses gönderiyorsa return kullanıcınındır.
                var ri = LiveGateway.I(d["index"])!.Value;
                if (n.Returns.ElementAtOrDefault(ri) != (string?)d["name"]) return L.T("action.trackChanged");
                var mineR = new JsonObject { ["track_index"] = ri, ["track_type"] = "return" };
                if ((await _state.DevicesAsync(mineR, ct).ConfigureAwait(false)).Count > 0) return L.T("action.trackChanged");
                foreach (var t in n.Tracks)
                    if (((await live.ReadRawAsync("get_track_info", new() { ["track_index"] = t.Index }, ct).ConfigureAwait(false))["sends"] as JsonArray)?.ElementAtOrDefault(ri) is { } send && LiveGateway.D(send) > 1e-6) return L.T("action.trackChanged");
                await Write("delete_track", mineR).ConfigureAwait(false);
                return (await live.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(false)).Returns.Count == n.Returns.Count - 1 ? null : L.T("action.stillThere");
            case UndoKind.Clip or UndoKind.Notes:
                var slot = LiveGateway.I(d["slot"])!.Value;
                if (await _state.ClipAsync(index!.Value, slot, ct).ConfigureAwait(false) is not { } clip) return L.T("action.noClip");
                if (!ActionState.SameNotes(await _state.NotesAsync(index.Value, slot, ct).ConfigureAwait(false), d["left"]) || !ActionState.Same(clip["length"], d["length"], 1e-4)) return L.T("action.clipChanged");
                var where = new JsonObject { ["track_index"] = index, ["clip_index"] = slot };
                if (r.Undo.Kind == UndoKind.Clip)
                {
                    await Write("delete_clip", where).ConfigureAwait(false);
                    return await _state.ClipAsync(index.Value, slot, CancellationToken.None).ConfigureAwait(false) is null ? null : L.T("action.stillThere");
                }
                var notes = (JsonObject)where.DeepClone();
                notes["add"] = d["old"]!.DeepClone();
                notes["replace"] = true;
                await Write("edit_notes", notes).ConfigureAwait(false);
                if (!ActionState.Same(clip["loop_end"], d["loop_end"]) || !ActionState.Same(clip["loop_start"], d["loop_start"]))
                {
                    var loop = (JsonObject)where.DeepClone();
                    (loop["loop_start"], loop["loop_end"]) = (d["loop_start"]?.DeepClone(), d["loop_end"]?.DeepClone());
                    await Write("set_clip_settings", loop).ConfigureAwait(false);
                }
                return ActionState.SameNotes(await _state.NotesAsync(index.Value, slot, CancellationToken.None).ConfigureAwait(false), d["old"]) ? null : L.F("undo.failed", L.T("action.valuesDiffer"));
            case UndoKind.Bridge:
                var scope = index is null ? [] : new JsonObject { ["track_index"] = index };
                if ((string?)(await live.ReadRawAsync("read_clips", scope, ct).ConfigureAwait(false))["digest"] != (string?)d["left"]) return L.T("action.clipChanged");
                var inverse = (JsonObject)d["arguments"]!.DeepClone();
                if (index is not null) inverse["track_index"] = index;
                return (string?)(await Write((string)d["tool"]!, inverse).ConfigureAwait(false))["digest_after"] == (string?)d["old"] ? null : L.F("undo.failed", L.T("action.valuesDiffer"));
            default:
                var mine = ((string?)d["name"] ?? "", LiveGateway.D(d["start"])!.Value, LiveGateway.D(d["end"])!.Value);
                var line = await _state.ArrangementAsync(index!.Value, ct).ConfigureAwait(false);
                if (line.Count(c => c == mine) != 1) return L.T("action.clipChanged");
                await Write("delete_arrangement_clip", new() { ["track_index"] = index, ["arrangement_clip_index"] = line.IndexOf(mine) }).ConfigureAwait(false);
                return (await _state.ArrangementAsync(index.Value, CancellationToken.None).ConfigureAwait(false)).Contains(mine) ? L.T("action.stillThere") : null;
        }
    }

    private static JsonObject Restore(string tool, JsonObject a, JsonObject old)
    {
        var r = new JsonObject(a.Where(x => x.Key is "track_index" or "track_type" or "clip_index" or "device_index" or "chain_index" or "chain_device_index" or "note").Select(x => KeyValuePair.Create(x.Key, x.Value?.DeepClone())));
        if (tool == "set_device_parameter") { r["values"] = old.DeepClone(); return r; }
        foreach (var (k, v) in old)
            if (k.StartsWith("sends.", StringComparison.Ordinal)) { r["sends"] ??= new JsonObject(); r["sends"]![k[6..]] = v?.DeepClone(); }
            else r[k] = v?.DeepClone();
        return r;
    }

    /// <summary>Kayıt yalnız bu kanala mı dokundu? Yeni kanal açan adım tek kanala ait sayılmaz.</summary>
    public static bool Of(ActionRecord r, string trackId) => r.Undo?.Kind != UndoKind.Track && r.TrackIds.Count == 1 && r.TrackIds[0] == trackId;

    public void Keep(string batch) { foreach (var r in journal.Items.Where(x => x.Batch == batch && x.CanUndo)) journal.Record(r with { Kept = true }); }
}
