using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Execution;

/// <summary>
/// Modelin çağrılarını sırayla denetler ve setin plan boyunca nasıl değişeceğini hesaplar; böylece üçüncü adımın hedefi
/// ilk adımda oluşacak kanal olabilir. Hiçbir şey yazmaz.
/// </summary>
public sealed partial class ActionPlanner(LiveGateway live, LockBook locks, HandleBook handles, DeviceCatalog devices)
{
    public const int Limit = 80;
    private readonly ActionState _state = new(live);

    private sealed class Track
    {
        public int? Live;
        public string? Id;
        public string Name = "";
        /// <summary>midi veya audio. Bilinmiyorsa null.</summary>
        public string? Type;
        public bool DevicesChanged;
        /// <summary>Planın bu noktasında beklenen cihaz zinciri. Kestirilemiyorsa null.</summary>
        public List<string>? Chain;
        public HashSet<int> NewSlots = [];
        /// <summary>Bu planda yazılan kliplerin bilinen uzunluğu.</summary>
        public Dictionary<int, double> Lengths = [];
        /// <summary>Planın bu noktasında Arrangement'ta beklenen klipler. Kestirilemiyorsa null.</summary>
        public List<(string Name, double Start, double End)>? Line;
        public bool LineKnown;
    }

    // Planın kendi açtığı return'ler, eklediği rack'ler ve dokunduğu yan zincirlerle otomasyonlar. Plan kurulurken sıfırlanır.
    private int _returns, _oldReturns;
    private readonly HashSet<string> _racks = [], _routed = [], _envelopes = [];
    /// <summary>Plandan önce üzerinde hiç cihaz bulunmayan kanallar.</summary>
    private HashSet<int> _bare = [];

    public async Task<(IReadOnlyList<ActionStep> Steps, IReadOnlyList<StepIssue> Issues)> BuildAsync(IReadOnlyList<DraftAction> drafts, SessionInfo session, Snapshot snapshot, CancellationToken ct)
    {
        var tracks = snapshot.Tracks.Select(t => new Track { Live = t.Index, Id = t.Id, Name = snapshot.DisplayName(t), Type = t.Type }).ToList();
        var masterChanged = new Dictionary<string, List<string>?>();
        var steps = new List<ActionStep>();
        var issues = new List<StepIssue>();
        _returns = _oldReturns = snapshot.Returns.Count;
        _racks.Clear(); _routed.Clear(); _envelopes.Clear();
        _bare = [.. snapshot.Tracks.Where(t => t.Devices.Count == 0).Select(t => t.Index)];
        if (drafts.Count > Limit) return ([], [new("", L.F("action.tooMany", drafts.Count, Limit))]);
        foreach (var (d, n) in drafts.Select((d, i) => (d, i + 1)))
        {
            ct.ThrowIfCancellationRequested();
            try { steps.Add(await StepAsync(d, session, tracks, masterChanged, ct).ConfigureAwait(false)); }
            catch (Rejected e) { issues.Add(new(L.F("action.nth", n, Name(d.Tool)), e.Message)); }
            catch (Exception e) when (e is ToolArgumentException or LiveToolException or ToolUnavailableException) { issues.Add(new(L.F("action.nth", n, Name(d.Tool)), e.Message)); }
            // Hatalı adımdan sonraki dizinler artık güvenilir değil.
            if (issues.Count > 0) break;
        }
        return (steps, issues);
    }

    private sealed class Rejected(string m) : Exception(m);

    private static string Name(string tool) => ActionCatalog.Names.Contains(tool) ? L.T("action." + tool) : tool;

    private async Task<List<(string Name, double Start, double End)>?> LineAsync(Track t, CancellationToken ct)
    {
        if (!t.LineKnown) (t.Line, t.LineKnown) = (t.Live is { } i ? await _state.ArrangementAsync(i, ct).ConfigureAwait(false) : [], true);
        return t.Line;
    }

    private async Task<ActionStep> StepAsync(DraftAction d, SessionInfo session, List<Track> tracks, Dictionary<string, List<string>?> otherChanged, CancellationToken ct)
    {
        d = ActionCatalog.ForThisLive(d, session);
        var labels = new Dictionary<string, string>();
        var a = (JsonObject)(await ResolveAsync(d.Arguments, labels, ct).ConfigureAwait(false))!;
        a.Remove("expected_track_id");
        foreach (var k in Private(d.Tool)) a.Remove(k);
        if (ActionCatalog.Blocked(d.Tool, a, session, live.Tools) is { } why) throw new Rejected(why);
        SchemaCheck.FillMaster(live.Tools[d.Tool], a);
        SchemaCheck.Validate(live.Tools[d.Tool], a);
        string? noName = null;
        if (d.Tool == "create_locator" && LiveGateway.S(a["name"]) is { Length: > 0 } cue && !ActionCatalog.NamesLocators(session)) { noName = L.F("action.locatorUnnamed", cue); a.Remove("name"); }
        if (d.Tool == "set_session_settings" && a.Any(x => x.Key is "record_mode" or "session_record" or "trigger_session_record" && x.Value is not null && !JsonNode.DeepEquals(x.Value, false))) throw new Rejected(L.T("action.closed.record_section"));

        var kind = ActionCatalog.KindOf(d.Tool);
        var targets = new List<Track>();
        foreach (var i in ActionCatalog.TrackIndexes(d.Tool, a))
        {
            if (i >= tracks.Count) throw new Rejected(L.F("action.noTrack", i + 1));
            if (tracks[i].Id is { } id && locks.IsLocked(id)) throw new Rejected($"{tracks[i].Name}: {L.T("plan.locked")}");
            targets.Add(tracks[i]);
        }
        foreach (var k in (a["sends"] as JsonObject ?? []).Select(x => x.Key))
            if (int.TryParse(k, out var send) && send >= _returns) throw new Rejected(L.F("action.noReturn", (char)('A' + send)));
        if (ActionCatalog.TouchesAll(d.Tool) && locks.All.Count > 0) throw new Rejected(L.T("action.lockedScene"));

        var type = (string?)a["track_type"] ?? "track";
        var container = type == "track" ? null : type == "master" ? "master" : $"return {LiveGateway.I(a["track_index"]) ?? 0}";
        var where = container is null ? string.Join(" → ", targets.Select(t => t.Name)) : type == "master" ? "Master" : L.F("action.return", (char)('A' + (LiveGateway.I(a["track_index"]) ?? 0)));
        var first = targets.FirstOrDefault();
        // Bu planın açacağı return henüz okunamaz.
        var known = container is not null ? type == "master" || (LiveGateway.I(a["track_index"]) ?? 0) < _oldReturns : first?.Live is not null;
        if (type == "return" && (LiveGateway.I(a["track_index"]) ?? 0) >= _returns) throw new Rejected(L.F("action.noReturn", (char)('A' + (LiveGateway.I(a["track_index"]) ?? 0))));
        bool reversible = kind is ActionKind.Passing or ActionKind.AddsTracks or ActionKind.AddsDevice;
        string? warning = null, device = null, change = null;
        Dictionary<string, ActionCell>? before = null;

        // Diziniyle çağrılan araç güncel kanala, okuma ise setin şu anki dizinine göre yapılır.
        JsonObject Now() { var c = (JsonObject)a.DeepClone(); if (first?.Live is { } l && c["track_index"] is not null) c["track_index"] = l; return c; }
        var devicesChanged = container is null ? first?.DevicesChanged == true : otherChanged.ContainsKey(container);

        // Rack içine eklenen cihazda denetlenecek olan rack'tir; device_index orada zincirdeki yerdir.
        var into0 = d.Tool == "insert_device" && a["rack_index"] is not null;
        var spot = d.Tool is "load_browser_item" or "insert_device" ? into0 ? LiveGateway.I(a["rack_index"]) : null : LiveGateway.I(a["device_index"]);
        if (spot is { } di && known && !devicesChanged)
        {
            var list = await _state.DevicesAsync(Now(), ct).ConfigureAwait(false);
            if (di >= list.Count) throw new Rejected(L.F("action.noDevice", where, di + 1));
            device = list[di];
        }
        // Planın kendi yüklediği cihaz: adı buradan bilinir, uygulamada yazmadan önce o sırada durduğu denetlenir.
        else if (spot is { } ni && devicesChanged) device = (container is null ? first!.Chain : otherChanged[container])?.ElementAtOrDefault(ni);

        // Grup silinince ya da çoğaltılınca içindekiler de silinir veya çoğalır; kilitler ve sonraki dizinler bunu göremez.
        if (d.Tool is "delete_track" or "duplicate_track" && container is null && first?.Live is { } gi)
        {
            var g = await live.ReadRawAsync("get_track_info", new() { ["track_index"] = gi, ["include_group"] = true }, ct).ConfigureAwait(false);
            if (LiveGateway.B(g["is_foldable"]) || LiveGateway.B(g["group"]?["is_foldable"])) throw new Rejected(L.F("action.group", where));
        }

        // Çalgısı olmayan MIDI kanalı ses vermez; Live onu ne yan zincir kaynağı ne de bir bus'a gidecek kanal olarak gösterir.
        bool Silent(Track t) => t.Type == "midi" && (t.DevicesChanged ? t.Chain is { Count: 0 } : t.Live is { } l && _bare.Contains(l));
        void Route(string ask, List<string>? options, bool output)
        {
            var named = tracks.Where(t => ActionCatalog.Pick([t.Name], ask) is not null).ToList();
            if (output ? Silent(first!) && named.Any(t => t.Type == "audio") : named.Count > 0 && named.All(Silent) && !(d.Tool == "set_track_settings" && first!.Type == "midi")) throw new Rejected(L.F("action.noSound", output ? where : Clean(named[0].Name)));
            // Kaynak ya da hedef bu planın açtığı veya ses verdiği kanalsa adı yazmadan hemen önce eşlenir.
            if (options is not null && !named.Any(t => t.Live is null || t.DevicesChanged) && !(output && named.Count > 0 && first!.DevicesChanged)) throw new Rejected(Options(ask, options));
        }
        string Rack() => $"{container ?? $"{tracks.IndexOf(first!)}"}:{device}";
        if (d.Tool == "set_track_settings" && container is null)
        {
            var routes = Now();
            if (known && await _state.MatchRoutesAsync(routes, ct).ConfigureAwait(false) is { } unmatched)
            {
                if (unmatched.Name != LiveGateway.S(a["input_routing_type"]) && unmatched.Name != LiveGateway.S(a["output_routing_type"])) throw new Rejected(Options(unmatched.Name, unmatched.Options));
                Route(unmatched.Name, unmatched.Options, unmatched.Name == LiveGateway.S(a["output_routing_type"]));
            }
            if (!known) foreach (var k in new[] { "input_routing_type", "output_routing_type" }) if (LiveGateway.S(a[k]) is { } ask) Route(ask, null, k[0] == 'o');
            foreach (var k in ActionState.Routes) if (routes[k] is { } way) a[k] = way.DeepClone();
        }

        switch (kind)
        {
            case ActionKind.Settings:
                if (d.Tool == "set_session_settings" || known && !(a["device_index"] is not null && devicesChanged) && !(d.Tool == "set_clip_settings" && first!.NewSlots.Contains(LiveGateway.I(a["clip_index"]) ?? -1)))
                {
                    var (cells, problem) = await _state.ReadAsync(d.Tool, Now(), ct).ConfigureAwait(false);
                    if (problem is not null) throw new Rejected(problem);
                    before = cells;
                    var wanted = ActionState.Wanted(d.Tool, a);
                    // Bu planın açtığı return'e giden send henüz yoktur; yazmadan hemen önce okunur ve geri alınabilir.
                    reversible = wanted.Keys.All(k => cells.ContainsKey(k) || k.StartsWith("sends.", StringComparison.Ordinal) && int.Parse(k[6..]) >= _oldReturns);
                    change = string.Join(", ", wanted.Select(w => cells.TryGetValue(w.Key, out var c) ? $"{Label(c.Label)}: {(w.Key == "monitoring" ? Monitor(c.Value) : ActionState.Show(c))} → {Text(w.Key, w.Value)}" : $"{Label(w.Key)}: {Text(w.Key, w.Value)}"));
                }
                // Bu planın eklediği kanal veya cihazın ayarı; eski değer uygulama sırasında okunur, kanal ya da cihazla birlikte geri alınır.
                else reversible = true;
                break;
            case ActionKind.AddsTracks:
                var at = d.Tool == "duplicate_track" ? (LiveGateway.I(a["track_index"]) ?? 0) + 1 : LiveGateway.I(a["index"]) is >= 0 and var x ? Math.Min(x, tracks.Count) : tracks.Count;
                if (d.Tool == "create_track" && (string?)a["kind"] == "return") { otherChanged[$"return {_returns++}"] = []; break; }
                if (d.Tool == "create_track" && (string?)a["kind"] == "take_lane") { reversible = false; break; }
                var names = d.Tool switch
                {
                    "duplicate_track" => [first!.Name],
                    "setup_session" => [.. (a["tracks"] as JsonArray ?? []).Select(t => LiveGateway.S(t?["name"]) ?? "")],
                    "apply_recipe" => ["Drums", "Bass", "Chords"],
                    _ => new[] { LiveGateway.S(a["name"]) ?? L.T("action.newTrack") },
                };
                // Kopya kanal kaynağının kliplerini taşır; plan fazla olanları oradan çıkarabilir.
                var copied = d.Tool == "duplicate_track" ? await LineAsync(first!, ct).ConfigureAwait(false) : [];
                // setup_session ve apply_recipe kanalları sona ekler ve tempoyu da değiştirir.
                tracks.InsertRange(d.Tool is "setup_session" or "apply_recipe" ? tracks.Count : at, names.Select(n => new Track { Name = n, Type = d.Tool == "create_track" ? LiveGateway.S(a["kind"]) : d.Tool == "duplicate_track" ? first!.Type : null, DevicesChanged = true, Chain = d.Tool == "create_track" ? [] : null, LineKnown = true, Line = copied is null ? null : [.. copied], NewSlots = [.. d.Tool == "apply_recipe" ? [0] : Array.Empty<int>()] }));
                if (d.Tool is "setup_session" or "apply_recipe") warning = L.T("action.changesTempo");
                break;
            case ActionKind.AddsDevice when into0:
                // Kanalın zinciri değişmez, yalnız rack'in içi dolar. Rack bu planınsa onunla birlikte kalkar.
                reversible = _racks.Contains(Rack());
                break;
            case ActionKind.Automation:
                var spotKey = $"{tracks.IndexOf(first!)}:{LiveGateway.I(a["clip_index"])}:{LiveGateway.I(a["device_index"])}:{a["parameter"]}";
                if (!_envelopes.Add(spotKey)) throw new Rejected(L.F("action.automationTwice", a["parameter"]));
                reversible = d.Tool == "write_automation";
                if (known && !devicesChanged && !first!.NewSlots.Contains(LiveGateway.I(a["clip_index"]) ?? -1))
                {
                    if (await _state.ClipAsync(first.Live!.Value, LiveGateway.I(a["clip_index"]) ?? 0, ct).ConfigureAwait(false) is null) throw new Rejected(L.T("action.emptySlot"));
                    var env = await _state.EnvelopeAsync(Now(), ct).ConfigureAwait(false);
                    if (!reversible && !env.Has) throw new Rejected(L.F("action.noAutomation", a["parameter"]));
                    if (reversible && env is { Min: { } low, Max: { } high } && (a["points"] as JsonArray ?? []).Any(p => LiveGateway.D(p?["value"]) is { } v && (v < low - 1e-6 || v > high + 1e-6))) throw new Rejected(L.F("action.paramRange", a["parameter"], low, high));
                    if (env.Has) (reversible, warning) = (false, L.F("action.replacesAutomation", a["parameter"]));
                }
                break;
            case ActionKind.Routing:
                reversible = true;
                var (isType, ask) = ((string?)a["field"] == "input_routing_type", LiveGateway.S(a["display_name"]) ?? "");
                change = $"{device ?? "?"}, {L.T(isType ? "action.sidechainFrom" : "action.sidechainPoint")}: {ask}";
                if (isType && !(known && !devicesChanged)) Route(ask, null, false);
                if (known && !devicesChanged)
                {
                    var way = await _state.RoutingAsync(Now(), ct).ConfigureAwait(false);
                    var fresh = !_routed.Contains(Rack());
                    // Kanal seçenekleri kaynağa bağlıdır; kaynak bu planda değiştiyse ad yazmadan hemen önce eşlenir.
                    if (isType || fresh)
                    {
                        var options = isType ? way.Types : way.Channels;
                        if (ActionCatalog.Pick(options, ask) is { } name) a["display_name"] = ask = name;
                        else if (isType) Route(ask, options, false);
                        else throw new Rejected(Options(ask, options));
                    }
                    if (fresh) before = new() { ["type"] = new(way.Type, null, "type"), ["channel"] = new(way.Channel, null, "channel") };
                    reversible = way.Type is not null;
                    change = $"{device}, {L.T(isType ? "action.sidechainFrom" : "action.sidechainPoint")}: {(fresh ? (isType ? way.Type : way.Channel) + " → " : "")}{ask}";
                }
                _routed.Add(Rack());
                break;
            case ActionKind.Moves:
                var (srcType, dstType) = (LiveGateway.S(a["src_track_type"]) ?? "track", LiveGateway.S(a["dst_track_type"]) ?? "track");
                var (src, dst) = (srcType == "master" ? 0 : LiveGateway.I(a["src_track_index"]) ?? 0, dstType == "master" ? 0 : LiveGateway.I(a["dst_track_index"]) ?? 0);
                string Box(string t, int i) => t == "master" ? "master" : $"return {i}";
                async Task<List<string>?> ChainAsync(string t, int i)
                {
                    if (t == "track" ? tracks[i].DevicesChanged : otherChanged.ContainsKey(Box(t, i))) return t == "track" ? tracks[i].Chain : otherChanged[Box(t, i)];
                    return await _state.DevicesAsync(new() { ["track_index"] = t == "track" ? tracks[i].Live : i, ["track_type"] = t }, ct).ConfigureAwait(false);
                }
                void Leave(string t, int i, List<string>? c) { if (t == "track") (tracks[i].DevicesChanged, tracks[i].Chain) = (true, c); else otherChanged[Box(t, i)] = c; }
                var (out0, in0) = (await ChainAsync(srcType, src).ConfigureAwait(false), await ChainAsync(dstType, dst).ConfigureAwait(false));
                var (at0, to0) = (LiveGateway.I(a["src_device_index"]) ?? 0, LiveGateway.I(a["dst_device_index"]) ?? -1);
                string Place(string t, int i) => t == "track" ? tracks[i].Name : t == "master" ? "Master" : L.F("action.return", (char)('A' + i));
                if (out0 is not null && at0 >= out0.Count) throw new Rejected(L.F("action.noDevice", Place(srcType, src), at0 + 1));
                device = out0?[at0];
                var same = srcType == dstType && src == dst;
                // Başka kanala taşınan cihaz kendiliğinden geri dönmez; aynı zincirde yer değiştirmek geri alınır.
                reversible = same;
                if (out0 is not null && in0 is not null && to0 <= in0.Count - (same ? 1 : 0))
                {
                    var rest = out0.Where((_, i) => i != at0).ToList();
                    if (same) in0 = rest; else Leave(srcType, src, rest);
                    Leave(dstType, dst, [.. in0.Take(to0 < 0 ? in0.Count : to0), device!, .. in0.Skip(to0 < 0 ? in0.Count : to0)]);
                }
                else { Leave(srcType, src, null); Leave(dstType, dst, null); }
                change = $"{device ?? "?"}: {Place(srcType, src)} {at0 + 1} → {(same ? "" : Place(dstType, dst) + " ")}{(to0 < 0 ? L.T("action.chainEnd") : $"{to0 + 1}")}";
                break;
            case ActionKind.AddsDevice:
                // Ses dosyası ses kanalında cihaz olmaz: Live onu bir yuvaya klip diye koyabilir ve Pilot bunu geri alamaz.
                if (labels.GetValueOrDefault("uri") is { } sample && HandleBook.IsSample(sample) && (container is not null || first!.Type == "audio")) throw new Rejected(L.F("action.sampleNeedsMidi", sample));
                if (container is null && first!.Live is { } li && !first.DevicesChanged)
                {
                    var info = await live.ReadRawAsync("get_track_info", new() { ["track_index"] = li }, ct).ConfigureAwait(false);
                    var uri = LiveGateway.S(a["uri"]) ?? LiveGateway.S(a["rack_uri"]) ?? "";
                    var old = (info["devices"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => LiveGateway.S(x["type"]) is "instrument" or "drum_machine");
                    if (old is not null && !uri.Contains("AudioFx", StringComparison.OrdinalIgnoreCase) && !uri.Contains("MidiFx", StringComparison.OrdinalIgnoreCase)) (reversible, warning) = (false, L.F("action.replaces", LiveGateway.S(old["name"])));
                }
                var chain = container is null ? first!.Chain : otherChanged.GetValueOrDefault(container);
                if (!devicesChanged && known) chain = await _state.DevicesAsync(Now(), ct).ConfigureAwait(false);
                // Yerleşik ses efekti zincirin sonuna gelir. Başka türlerin yeri ve hazır ayarların adı kestirilmez.
                var native = LiveGateway.S(d.Arguments["uri"])?.StartsWith("device:", StringComparison.OrdinalIgnoreCase) == true;
                if (d.Tool == "insert_device")
                {
                    // Adıyla eklenen yerleşik cihaz da aynı kurala uyar; sonraki adım onu adıyla denetleyebilsin.
                    var place = LiveGateway.I(a["device_index"]) ?? -1;
                    var asked = LiveGateway.S(a["device_name"])!.Trim();
                    var into = (await devices.GetAsync(ct).ConfigureAwait(false)).TryGetValue(asked, out var built) ? chain?.Count == 0 || built.Root == "audio_effects" ? built.Name : null
                        // Boş ses rack'ini tarayıcı her sürümde cihaz olarak listelemez; adı bellidir.
                        : asked.Equals("Audio Effect Rack", StringComparison.OrdinalIgnoreCase) ? "Audio Effect Rack" : null;
                    if (chain is not null && into is not null && place <= chain.Count) chain = [.. chain.Take(place < 0 ? chain.Count : place), into, .. chain.Skip(place < 0 ? chain.Count : place)]; else chain = null;
                }
                else if (chain is not null && native && (chain.Count == 0 || LiveGateway.S(a["uri"])!.Contains("AudioFx", StringComparison.OrdinalIgnoreCase))) chain = [.. chain, labels["uri"]]; else chain = null;
                if (container is null) (first!.DevicesChanged, first.Chain) = (true, chain); else otherChanged[container] = chain;
                // Adı zincirde tek olan yeni rack, sonraki adımlarda adıyla tanınır.
                if (LiveGateway.S(a["device_name"]) is { } rack && rack.EndsWith("Rack", StringComparison.OrdinalIgnoreCase) && chain?.Where(x => x.Equals(rack.Trim(), StringComparison.OrdinalIgnoreCase)).ToList() is [var one]) _racks.Add($"{container ?? $"{tracks.IndexOf(first!)}"}:{one}");
                break;
            case ActionKind.WritesClip:
                if (ActionCatalog.Slot(d.Tool, a) is not { } slot) throw new Rejected(L.T("action.noSlot"));
                if (slot.Track >= tracks.Count) throw new Rejected(L.F("action.noTrack", slot.Track + 1));
                var owner = tracks[slot.Track];
                reversible = true;
                if (owner.Live is { } ol && !owner.NewSlots.Contains(slot.Slot) && await _state.ClipAsync(ol, slot.Slot, ct).ConfigureAwait(false) is { } clip)
                {
                    reversible = LiveGateway.B(clip["is_midi_clip"]);
                    warning = L.F("action.changesClip", Clean(LiveGateway.S(clip["name"])));
                }
                else owner.NewSlots.Add(slot.Slot);
                if (d.Tool is "create_clip" or "write_clip_notation" && LiveGateway.D(a["length"]) is { } len) owner.Lengths[slot.Slot] = len;
                break;
            case ActionKind.WritesArrangement:
                reversible = true;
                var line = await LineAsync(first!, ct).ConfigureAwait(false);
                var from = LiveGateway.I(a["clip_index"]) ?? 0;
                var start = LiveGateway.D(a["destination_time"]) ?? 0;
                double? length = first!.Lengths.TryGetValue(from, out var known0) ? known0 : null;
                var source = "";
                if (first.Live is { } al && !first.NewSlots.Contains(from))
                {
                    var clip0 = await _state.ClipAsync(al, from, ct).ConfigureAwait(false) ?? throw new Rejected(L.T("action.emptySlot"));
                    (length, source) = (length ?? LiveGateway.D(clip0["length"]), LiveGateway.S(clip0["name"]) ?? "");
                }
                // Uzunluğu henüz bilinmeyen klip için denetim uygulama sırasında yapılır.
                // Live, klipteki otomasyonu kanalın Arrangement otomasyonuna yazar; klip geri alınsa da o çizgi kalabilir.
                if (first.Live is not null && _envelopes.Any(e => e.StartsWith($"{tracks.IndexOf(first)}:{from}:", StringComparison.Ordinal))) warning = L.T("action.leavesAutomation");
                var end = start + (length ?? 1e-3);
                var hit = (line ?? []).Where(c => c.Start < end - 1e-6 && c.End > start + 1e-6).ToList();
                if (hit.Count > 0) (reversible, warning) = (false, L.F("action.overwrites", string.Join(", ", hit.Select(h => $"{Clean(h.Name)} ({BarMath.Describe(h.Start, h.End, session.BeatsPerBar)})"))));
                // Kısmen örtülen klibi Live kırpar; ondan sonraki sıra kestirilmez.
                if (line is null || length is null || hit.Any(h => h.Start < start - 1e-6 || h.End > end + 1e-6)) first.Line = null;
                else first.Line = [.. line.Except(hit).Append((source, start, end)).OrderBy(c => c.Item2)];
                break;
            case ActionKind.Bridge:
                (change, reversible, warning) = await BridgeAsync(d.Tool, a, session, first, ct).ConfigureAwait(false);
                break;
            case ActionKind.Permanent:
                if (d.Tool == "delete_track" && type == "track") tracks.Remove(first!);
                if (d.Tool == "delete_arrangement_clip" && await LineAsync(first!, ct).ConfigureAwait(false) is { } clips)
                {
                    // Hangi klibin silineceği onaydan önce adıyla görünür, silmeden hemen önce yeniden karşılaştırılır.
                    var gone = LiveGateway.I(a["arrangement_clip_index"]) is { } ci && ci >= 0 && ci < clips.Count ? clips[ci] : throw new Rejected(L.F("action.noArrangementClip", where, clips.Count));
                    change = $"{Clean(gone.Name)}, {L.F("action.bars", BarMath.Describe(gone.Start, gone.End, session.BeatsPerBar))}";
                    before = new() { ["clip"] = new(new JsonArray(gone.Name, gone.Start, gone.End), null, "clip") };
                    first!.Line = [.. clips.Where((_, i) => i != ci)];
                    // Kanalı bu plan açtıysa klip Pilot'un kopyasıdır; kanal geri alınınca birlikte gider.
                    reversible = first.Live is null;
                }
                if (d.Tool == "insert_rack_chain") reversible = _racks.Contains(Rack());
                if (d.Tool == "delete_device") { foreach (var t in targets) (t.DevicesChanged, t.Chain) = (true, null); if (container is not null) otherChanged[container] = null; }
                break;
        }

        return new(Guid.NewGuid().ToString("N"), d.Tool, a, where.Length > 0 ? $"{Name(d.Tool)} · {where}" : Name(d.Tool), (change ?? Describe(d.Tool, a, labels, device, session)) + (noName is null ? "" : ", " + noName), d.Summary,
            [.. ActionCatalog.TrackIndexes(d.Tool, a).Select((i, n) => new ActionTrack(i, targets[n].Id))], reversible, warning, device, before) { Item = kind == ActionKind.AddsDevice ? labels.GetValueOrDefault("uri") ?? labels.GetValueOrDefault("rack_uri") : null };
    }

    private static string Options(string wanted, List<string> options) => L.F("action.noRoute", wanted, options.Count == 0 ? "–" : string.Join(", ", options.Take(40)));

    /// <summary>Yalnız Pilot'un doldurduğu alanlar; model yazsa da dikkate alınmaz.</summary>
    private IEnumerable<string> Private(string tool) => live.Tools.TryGetValue(tool, out var t) ? (t.InputSchema["properties"] as JsonObject ?? []).Where(p => p.Value?["x-pilot"] is not null).Select(p => p.Key) : [];

    private static string Clean(string? s) => string.IsNullOrEmpty(s) ? L.T("action.unnamed") : s;
    private static string Label(string key) => key.StartsWith("sends.", StringComparison.Ordinal) && int.TryParse(key[6..], out var i) ? $"Send {(char)('A' + i)}" : L.Has("arg." + key) ? L.T("arg." + key) : key;

    private static string Text(string key, JsonNode? v) => key == "monitoring" ? Monitor(v) : ActionState.Show(v);
    private static string Monitor(JsonNode? v) => LiveGateway.I(v) switch { 0 => "In", 1 => "Auto", 2 => "Off", _ => ActionState.Show(v) };

    /// <summary>Çağrının gerçekte ne yapacağı. Modelin özetinden bağımsızdır.</summary>
    private static string Describe(string tool, JsonObject a, Dictionary<string, string> labels, string? device, SessionInfo s)
    {
        var parts = new List<string>();
        if (device is not null) parts.Add(device);
        foreach (var (k, v) in a)
        {
            if (v is null || k is "track_index" or "track_type" || device is not null && k == (a["rack_index"] is null ? "device_index" : "rack_index")) continue;
            // -1 "sona ekle" demektir; sıra numarası gibi gösterilmez.
            if (k is "device_index" or "index" && LiveGateway.I(v) is < 0) continue;
            // Çizginin nasıl örneklendiği kullanıcıyı ilgilendirmez; nereden nereye gittiği ilgilendirir.
            if (tool == "write_automation" && k is "mode" or "step_length") continue;
            if (k == "sends" && v is JsonObject sends) { parts.AddRange(sends.Select(x => $"{Label("sends." + x.Key)}: {ActionState.Show(x.Value)}")); continue; }
            var text = labels.GetValueOrDefault(k) ?? k switch
            {
                "destination_time" or "time" when tool is "duplicate_to_arrangement" or "create_locator" => L.F("action.atBar", BarMath.BeatToBar(LiveGateway.D(v) ?? 0, s.BeatsPerBar)),
                "clip_index" or "dst_scene" or "scene_index" or "arrangement_clip_index" or "device_index" or "dest_clip_index" or "rack_index" or "chain_index" or "chain_device_index" => $"{(LiveGateway.I(v) ?? 0) + 1}",
                "points" when v is JsonArray points => string.Join(" → ", points.Select(x => ActionState.Show(x?["value"]))),
                _ => Text(k, v),
            };
            if (text.Length > 160) text = text[..160] + "…";
            parts.Add(k is "uri" or "rack_uri" or "kit_path" or "device_name" ? text : $"{Label(k)}: {text}");
        }
        if (tool == "duplicate_to_arrangement") parts.Add(L.T("action.movesCursor"));
        return string.Join(", ", parts);
    }

    private async Task<JsonNode?> ResolveAsync(JsonNode? n, Dictionary<string, string> labels, CancellationToken ct, string? key = null)
    {
        switch (n)
        {
            case JsonObject o:
                var r = new JsonObject();
                foreach (var (k, v) in o) r[k] = await ResolveAsync(v, labels, ct, k).ConfigureAwait(false);
                return r;
            case JsonArray x:
                var list = new JsonArray();
                foreach (var v in x) list.Add(await ResolveAsync(v, labels, ct).ConfigureAwait(false));
                return list;
        }
        if (LiveGateway.S(n) is not { } s) return n?.DeepClone();
        if (s.StartsWith("device:", StringComparison.OrdinalIgnoreCase))
        {
            var name = s[7..].Trim();
            if (!(await devices.GetAsync(ct).ConfigureAwait(false)).TryGetValue(name, out var d)) throw new Rejected(L.F("action.noSuchDevice", name));
            if (key is not null) labels[key] = d.Name;
            return d.Uri;
        }
        if (s.StartsWith("item:", StringComparison.Ordinal) || s.StartsWith("file:", StringComparison.Ordinal))
        {
            var h = handles.Resolve(s) ?? throw new Rejected(L.F("action.badHandle", s));
            if (key is not null) labels[key] = h.Label;
            return h.Value;
        }
        // Modelin kendi yazdığı yol ya da adres kullanılmaz; yalnız Live'ın bu oturumda gösterdiği öğeler seçilebilir.
        if (HandleBook.IsPath(s) || key is "uri" or "rack_uri" or "item_uri" or "audio_path" or "path" && s.Length > 0) throw new Rejected(L.F("action.badHandle", s.Length > 40 ? s[..40] + "…" : s));
        return n!.DeepClone();
    }
}
