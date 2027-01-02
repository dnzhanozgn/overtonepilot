using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Execution;

/// <summary>Bir çağrının etkileyeceği durumu okur. Yalnız salt okunur araçları kullanır.</summary>
public sealed class ActionState(LiveGateway live)
{
    private static JsonObject Pick(JsonObject a, params string[] keys) => new(keys.Where(k => a[k] is not null).Select(k => KeyValuePair.Create(k, a[k]?.DeepClone())));

    private static readonly HashSet<string> Address = ["track_index", "track_type", "clip_index", "device_index", "chain_index", "chain_device_index", "expected_track_id", "note"];
    public static readonly string[] Routes = ["input_routing_type", "input_routing_channel", "output_routing_type", "output_routing_channel"];

    /// <summary>Ayar çağrısının istediği değerler, okunan hücrelerle aynı anahtarlarla.</summary>
    public static Dictionary<string, JsonNode?> Wanted(string tool, JsonObject a)
    {
        var w = new Dictionary<string, JsonNode?>();
        if (tool == "set_device_parameter")
        {
            if (a["values"] is JsonObject many) foreach (var (k, v) in many) w[k] = v;
            else if (a["parameter"] is { } p) w[p.ToString()] = a["value"];
            return w;
        }
        foreach (var (k, v) in a.Where(x => !Address.Contains(x.Key) && x.Value is not null))
            if (k == "sends" && v is JsonObject s) foreach (var (i, x) in s) w["sends." + i] = x;
            else w[k] = v;
        return w;
    }

    /// <summary>İstenen anahtarların şu anki değerleri. Sunucunun okutmadığı ayar sonuçta yer almaz.</summary>
    public async Task<(Dictionary<string, ActionCell> Cells, string? Problem)> ReadAsync(string tool, JsonObject a, CancellationToken ct)
    {
        var cells = new Dictionary<string, ActionCell>();
        var wanted = Wanted(tool, a);
        switch (tool)
        {
            case "set_device_parameter":
                var ps = (await live.ReadRawAsync("get_device_parameters", Pick(a, "track_index", "device_index", "track_type", "chain_index", "chain_device_index"), ct).ConfigureAwait(false))["parameters"] as JsonArray ?? [];
                foreach (var (k, want) in wanted)
                {
                    var p = ps.OfType<JsonObject>().FirstOrDefault(x => string.Equals(LiveGateway.S(x["name"]), k, StringComparison.OrdinalIgnoreCase)) ?? (int.TryParse(k, out var i) ? ps.OfType<JsonObject>().FirstOrDefault(x => LiveGateway.I(x["index"]) == i) : null);
                    if (p is null) return (cells, L.F("action.paramMissing", k));
                    var name = LiveGateway.S(p["name"]) ?? k;
                    if (p["is_enabled"] is not null && !LiveGateway.B(p["is_enabled"])) return (cells, L.F("action.paramDisabled", name));
                    if (LiveGateway.I(p["automation_state"]) is > 0) return (cells, $"{name}: {L.T("plan.automated")}");
                    if (LiveGateway.D(want) is { } n && LiveGateway.D(p["min"]) is { } min && LiveGateway.D(p["max"]) is { } max && (n < min - 1e-9 || n > max + 1e-9)) return (cells, L.F("action.paramRange", name, min, max));
                    cells[k] = new(p["value"]?.DeepClone(), LiveGateway.S(p["display"]), name);
                }
                return (cells, null);
            case "set_device_enabled":
                var on = ((await live.ReadRawAsync("get_device_parameters", Pick(a, "track_index", "device_index", "track_type"), ct).ConfigureAwait(false))["parameters"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => LiveGateway.I(x["index"]) == 0);
                if (LiveGateway.D(on?["value"]) is { } v) cells["enabled"] = new(v > 0.5, null, "enabled");
                return (cells, null);
            case "set_track_settings":
                var ask = Pick(a, "track_index", "track_type");
                // Yönlendirme ve monitör ayrıca istenmezse okunmaz; okunmayan ayar geri alınamaz.
                if (wanted.Keys.Any(k => k == "monitoring" || Routes.Contains(k)) && ((string?)a["track_type"] ?? "track") == "track") ask["include_routing"] = true;
                var t = await live.ReadRawAsync("get_track_info", ask, ct).ConfigureAwait(false);
                foreach (var k in wanted.Keys)
                    if (k == "monitoring") { if (t["routing"] is JsonObject m) Take(m, k, k); }
                    else if (Routes.Contains(k)) { if (t["routing"]?[k] is JsonObject way) Take(way, k, "display_name"); }
                    else
                    if (k.StartsWith("sends.", StringComparison.Ordinal)) { if (t["sends"] is JsonArray s && int.TryParse(k[6..], out var i) && i < s.Count) cells[k] = new(s[i]?.DeepClone(), null, k); }
                    else Take(t, k, k == "pan" ? "panning" : k);
                return (cells, null);
            case "set_drum_pad":
                var note = LiveGateway.I(a["note"]);
                var pad = ((await live.ReadRawAsync("get_rack_info", new() { ["track_index"] = a["track_index"]?.DeepClone(), ["device_index"] = a["device_index"]?.DeepClone(), ["kind"] = "drum_pads" }, ct).ConfigureAwait(false))["pads"] as JsonArray ?? [])
                    .OfType<JsonObject>().FirstOrDefault(x => LiveGateway.I(x["note"]) == note);
                if (pad is null) return (cells, L.F("action.noPad", note));
                foreach (var k in wanted.Keys) Take(pad, k, k);
                return (cells, null);
            case "set_session_settings":
                var o = await live.ReadRawAsync("get_session_info", [], ct).ConfigureAwait(false);
                foreach (var k in wanted.Keys) Take(o, k, k == "loop_enabled" ? "loop" : k);
                return (cells, null);
            case "set_clip_settings":
                var c = await live.ReadRawAsync("get_clip_info", Pick(a, "track_index", "clip_index"), ct).ConfigureAwait(false);
                foreach (var k in wanted.Keys) Take(c, k, k);
                return (cells, null);
            default: return (cells, null);
        }

        void Take(JsonObject from, string key, string field) { if (from[field] is { } x) cells[key] = new(x.DeepClone(), null, key); }
    }

    public static bool Same(JsonNode? a, JsonNode? b, double tolerance = 1e-6) =>
        LiveGateway.D(a) is { } x && LiveGateway.D(b) is { } y ? Math.Abs(x - y) <= tolerance * Math.Max(1, Math.Abs(x)) : JsonNode.DeepEquals(a, b);

    public static bool Reached(JsonNode? want, ActionCell now) =>
        Same(want, now.Value, 1e-3) || LiveGateway.S(want) is { } s && (DisplayValue.Close(s, now.Display) || string.Equals(s, now.Display, StringComparison.OrdinalIgnoreCase));

    public static string Show(ActionCell c) => c.Display ?? Show(c.Value);
    public static string Show(JsonNode? n) => LiveGateway.D(n) is { } d ? PlanStep.Format(d) : n is JsonValue v && v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? L.T(LiveGateway.B(n) ? "action.on" : "action.off") : n switch
    {
        JsonObject o => string.Join(", ", o.Select(x => $"{x.Key}: {Show(x.Value)}")),
        JsonArray l => string.Join("; ", l.Select(Show)),
        _ => LiveGateway.S(n) ?? n?.ToJsonString() ?? "–",
    };

    public async Task<List<string>> DevicesAsync(JsonObject a, CancellationToken ct) =>
        [.. ((await live.ReadRawAsync("get_track_info", Pick(a, "track_index", "track_type"), ct).ConfigureAwait(false))["devices"] as JsonArray ?? []).OfType<JsonObject>().Select(x => LiveGateway.S(x["name"]) ?? "")];

    /// <summary>Yuvadaki klip; yuva boşsa null.</summary>
    public async Task<JsonObject?> ClipAsync(int track, int slot, CancellationToken ct)
    {
        try { return await live.ReadRawAsync("get_clip_info", new() { ["track_index"] = track, ["clip_index"] = slot }, ct).ConfigureAwait(false); }
        catch (LiveToolException e) when (e.Error.Message.Contains("No clip", StringComparison.OrdinalIgnoreCase)) { return null; }
    }

    /// <summary>
    /// Session klibindeki parametre otomasyonu. Klip boyunca eşit aralıkla örneklenir; basamak sınırında Live eski değeri verebildiği için
    /// örnekler sınırlara denk gelmeyecek biçimde kaydırılır.
    /// </summary>
    public async Task<(bool Has, JsonArray Samples, double? Min, double? Max)> EnvelopeAsync(JsonObject a, CancellationToken ct)
    {
        const int count = 240;
        var clip = await ClipAsync(LiveGateway.I(a["track_index"]) ?? 0, LiveGateway.I(a["clip_index"]) ?? 0, ct).ConfigureAwait(false) ?? throw Empty();
        var end = new[] { "end_marker", "loop_end", "length" }.Select(k => LiveGateway.D(clip[k])).FirstOrDefault(x => x is > 0) ?? throw Empty();
        var ask = Pick(a, "track_index", "clip_index", "device_index", "parameter");
        ask["times"] = new JsonArray([.. Enumerable.Range(0, count).Select(i => (JsonNode)Math.Round((i + 0.37) * end / count, 6))]);
        var r = await live.ReadRawAsync("read_automation", ask, ct).ConfigureAwait(false);
        return (LiveGateway.B(r["has_envelope"]), new([.. (r["samples"] as JsonArray ?? []).Select(x => x?["value"]?.DeepClone())]), LiveGateway.D(r["min"]), LiveGateway.D(r["max"]));
    }

    private static LiveToolException Empty() => new("read_automation", new("AbletonCommandError", L.T("action.emptySlot"), MayHaveApplied: false));
    public static bool SameSamples(JsonNode? a, JsonNode? b) => a is JsonArray x && b is JsonArray y && x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second, 1e-4));

    /// <summary>Cihazın yan zincir girişi ve seçilebilecek adlar.</summary>
    public async Task<(string? Type, string? Channel, List<string> Types, List<string> Channels)> RoutingAsync(JsonObject a, CancellationToken ct)
    {
        var r = await live.ReadRawAsync("get_device_routing", Pick(a, "track_index", "device_index"), ct).ConfigureAwait(false);
        static List<string> All(JsonNode? n) => [.. (n as JsonArray ?? []).Select(LiveGateway.S).OfType<string>()];
        return (LiveGateway.S(r["input_routing_type"]), LiveGateway.S(r["input_routing_channel"]), All(r["available_input_routing_types"]), All(r["available_input_routing_channels"]));
    }

    /// <summary>Kanal yönlendirmesinde istenen adları Live'ın sunduğu adlarla eşler. Eşi olmayan ilk adı ve seçenekleri döndürür.</summary>
    public async Task<(string Name, List<string> Options)?> MatchRoutesAsync(JsonObject a, CancellationToken ct)
    {
        if (!Routes.Any(k => a[k] is not null) || ((string?)a["track_type"] ?? "track") != "track") return null;
        var t = (await live.ReadRawAsync("get_track_info", new() { ["track_index"] = a["track_index"]?.DeepClone(), ["include_routing"] = true }, ct).ConfigureAwait(false))["routing"];
        foreach (var k in Routes)
        {
            // Kanal seçenekleri türe bağlıdır; tür aynı çağrıda değişiyorsa henüz bilinmez.
            if (LiveGateway.S(a[k]) is not { } want || k.EndsWith("channel", StringComparison.Ordinal) && a[k.Replace("channel", "type")] is not null) continue;
            var options = (t?["available_" + k + "s"] as JsonArray ?? []).Select(x => LiveGateway.S(x?["display_name"])).OfType<string>().ToList();
            if (ActionCatalog.Pick(options, want) is not { } name) return (want, options);
            a[k] = name;
        }
        return null;
    }

    /// <summary>Rack zincirleri ve içlerindeki cihazların adları. Yalnız normal kanallarda okunur, başka yerde null.</summary>
    public async Task<List<List<string>>?> ChainsAsync(JsonObject where, int rack, CancellationToken ct)
    {
        if (((string?)where["track_type"] ?? "track") != "track") return null;
        var r = await live.ReadRawAsync("get_rack_info", new() { ["track_index"] = where["track_index"]?.DeepClone(), ["device_index"] = rack, ["kind"] = "chains" }, ct).ConfigureAwait(false);
        return [.. (r["chains"] as JsonArray ?? []).Select(c => (c?["devices"] as JsonArray ?? []).Select(d => LiveGateway.S(d?["name"]) ?? "").ToList())];
    }

    public async Task<JsonArray?> NotesAsync(int track, int slot, CancellationToken ct)
    {
        try { return (await live.ReadRawAsync("get_clip_notes", new() { ["track_index"] = track, ["clip_index"] = slot }, ct).ConfigureAwait(false))["notes"]?.DeepClone() as JsonArray; }
        catch (LiveToolException) { return null; }
    }

    public async Task<List<(string Name, double Start, double End)>> ArrangementAsync(int track, CancellationToken ct) =>
        [.. (await live.GetArrangementAsync(track, ct).ConfigureAwait(false)).Select(c => (c.Name, c.Start, c.End))];

    // can_be_frozen ayar değil, Live'ın çıkarımıdır: kanal bir yan zincire kaynak olunca kendiliğinden değişir.
    private static readonly HashSet<string> Volatile = ["index", "can_be_frozen", "playing_slot_index", "fired_slot_index", "is_playing", "is_recording", "playing_position", "meters", "slot_count", "empty_slots_omitted", "solo", "arm"];

    /// <summary>Kanalın içeriğinin özeti: ayarlar, cihaz değerleri, klipler ve notalar. Pilot'un bıraktığı hâl değişti mi diye bakılır.</summary>
    public async Task<string> FingerprintAsync(int track, CancellationToken ct)
    {
        var b = new StringBuilder();
        var t = await live.ReadRawAsync("get_track_info", new() { ["track_index"] = track }, ct).ConfigureAwait(false);
        Write(b, t);
        foreach (var d in (t["devices"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (var p in ((await live.ReadRawAsync("get_device_parameters", new() { ["track_index"] = track, ["device_index"] = LiveGateway.I(d["index"]) }, ct).ConfigureAwait(false))["parameters"] as JsonArray ?? []).OfType<JsonObject>())
                b.Append(Round(p["value"])).Append(';');
        foreach (var c in (t["clip_slots"] as JsonArray ?? []).OfType<JsonObject>())
            if (LiveGateway.I(c["index"]) is { } slot) Write(b, await NotesAsync(track, slot, ct).ConfigureAwait(false));
        foreach (var (n, s, e) in await ArrangementAsync(track, ct).ConfigureAwait(false)) b.Append(CultureInfo.InvariantCulture, $"{n}|{s:0.####}|{e:0.####};");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString())));

        static void Write(StringBuilder b, JsonNode? n)
        {
            if (n is JsonObject o) foreach (var (k, v) in o) { if (!Volatile.Contains(k)) { b.Append(k).Append('='); Write(b, v); } }
            else if (n is JsonArray a) foreach (var x in a) Write(b, x);
            else b.Append(Round(n)).Append(';');
        }
        static string Round(JsonNode? n) => LiveGateway.D(n) is { } d ? d.ToString("0.#####", CultureInfo.InvariantCulture) : n?.ToJsonString() ?? "";
    }

    public static bool SameNotes(JsonNode? a, JsonNode? b)
    {
        // Kullanıcının sonradan verdiği vurgu da bir değişikliktir; yalnız perde ve yere bakmak onu gözden kaçırır.
        static List<string> Key(JsonNode? n) => [.. (n as JsonArray ?? []).OfType<JsonObject>().Select(x => string.Join('|', new[] { "pitch", "start_time", "duration", "velocity", "probability", "velocity_deviation", "release_velocity" }
            .Select(k => LiveGateway.D(x[k])?.ToString("0.###", CultureInfo.InvariantCulture))) + '|' + LiveGateway.B(x["mute"])).Order(StringComparer.Ordinal)];
        return Key(a).SequenceEqual(Key(b));
    }
}
