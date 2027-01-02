using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Execution;

public enum ActionKind { Settings, AddsTracks, AddsDevice, WritesClip, WritesArrangement, Passing, Permanent, Bridge, Automation, Routing, Moves }

/// <summary>
/// AbletonMCP'nin yazan araçları ve Pilot'un onları nasıl ele aldığı. Tabloda olmayan araç çalıştırılmaz;
/// sunucu güncellenip yeni araç getirirse önce burada tanımlanmalıdır.
/// </summary>
public static class ActionCatalog
{
    private static readonly Dictionary<string, ActionKind> Kinds = new()
    {
        ["set_track_settings"] = ActionKind.Settings, ["set_session_settings"] = ActionKind.Settings, ["set_clip_settings"] = ActionKind.Settings, ["set_device_parameter"] = ActionKind.Settings, ["set_device_enabled"] = ActionKind.Settings,
        ["create_track"] = ActionKind.AddsTracks, ["duplicate_track"] = ActionKind.AddsTracks, ["setup_session"] = ActionKind.AddsTracks, ["apply_recipe"] = ActionKind.AddsTracks,
        ["load_browser_item"] = ActionKind.AddsDevice, ["load_drum_kit"] = ActionKind.AddsDevice, ["insert_device"] = ActionKind.AddsDevice,
        ["create_clip"] = ActionKind.WritesClip, ["write_clip_notation"] = ActionKind.WritesClip, ["edit_notes"] = ActionKind.WritesClip, ["transform_clip"] = ActionKind.WritesClip, ["clip_operation"] = ActionKind.WritesClip,
        ["generate_drums"] = ActionKind.WritesClip, ["generate_chords"] = ActionKind.WritesClip, ["generate_bass"] = ActionKind.WritesClip, ["generate_melody"] = ActionKind.WritesClip, ["generate_process"] = ActionKind.WritesClip,
        ["duplicate_to_arrangement"] = ActionKind.WritesArrangement,
        ["transport"] = ActionKind.Passing, ["clip_playback"] = ActionKind.Passing, ["preview_browser"] = ActionKind.Passing,
        ["delete_track"] = ActionKind.Permanent, ["delete_device"] = ActionKind.Permanent, ["delete_clip"] = ActionKind.Permanent, ["delete_scene"] = ActionKind.Permanent, ["delete_arrangement_clip"] = ActionKind.Permanent,
        ["write_automation"] = ActionKind.Automation, ["clear_automation"] = ActionKind.Automation, ["create_locator"] = ActionKind.Permanent, ["manage_scene"] = ActionKind.Permanent,
        ["set_drum_pad"] = ActionKind.Settings, ["rack_variation"] = ActionKind.Permanent, ["set_simpler_playback_mode"] = ActionKind.Permanent, ["replace_simpler_sample"] = ActionKind.Permanent,
        ["copy_arrangement_clip"] = ActionKind.Bridge, ["move_arrangement_clip"] = ActionKind.Bridge, ["set_arrangement_clip"] = ActionKind.Bridge, ["write_arrangement_notes"] = ActionKind.Bridge,
        ["edit_warp_markers"] = ActionKind.Bridge, ["create_arrangement_clip"] = ActionKind.Bridge, ["edit_locator"] = ActionKind.Bridge,
        ["set_device_routing"] = ActionKind.Routing, ["set_plugin_state"] = ActionKind.Permanent, ["move_device"] = ActionKind.Moves, ["insert_rack_chain"] = ActionKind.Permanent,
    };

    /// <summary>Müziği değiştirmeyen, sonraki adımların dayanmadığı araçlar. Live bunlardan birini reddederse plan sürer.</summary>
    public static bool Minor(string tool) => tool is "create_locator" or "edit_locator" || Kinds.GetValueOrDefault(tool) == ActionKind.Passing;

    /// <summary>Live 11 locator eklenmesine izin verir, adının yazılmasına vermez.</summary>
    public static bool NamesLocators(SessionInfo live) => AtLeast(live, "12.0");

    /// <summary>Dosyadan ses klibi açılabiliyor mu? Açılamıyorsa Suno'ya ses ürettirilmez; kredi harcanır ama ses projeye konamaz.</summary>
    public static bool PlacesAudio(SessionInfo live) => AtLeast(live, AudioClips);

    private const string AudioClips = "12.0.5";
    private static bool AtLeast(SessionInfo live, string v) => Version.TryParse(live.LiveVersion, out var have) && have >= Version.Parse(v);

    /// <summary>Live 12.3'ten önce cihaz adıyla eklenemez, ama zincirin sonuna tarayıcıdan yüklenebilir. Yeri belirtilmiş cihaz çevrilmez.</summary>
    public static DraftAction ForThisLive(DraftAction d, SessionInfo live)
    {
        if (d.Tool != "insert_device" || AtLeast(live, "12.3") || LiveGateway.S(d.Arguments["device_name"]) is not { Length: > 0 } name) return d;
        if (d.Arguments["rack_index"] is not null || d.Arguments["chain_index"] is not null || (LiveGateway.I(d.Arguments["device_index"]) ?? -1) != -1) return d;
        var a = new JsonObject { ["uri"] = "device:" + name.Trim() };
        foreach (var k in new[] { "track_index", "track_type" }) if (d.Arguments[k] is { } v) a[k] = v.DeepClone();
        return d with { Tool = "load_browser_item", Arguments = a };
    }

    /// <summary>Kendi akışı olan ya da onaylanan plandan fazlasını yapabilen araçlar.</summary>
    private static readonly HashSet<string> Closed = ["batch_commands", "history", "save_set", "record_section"];

    public static IEnumerable<string> Names => Kinds.Keys;
    public static ActionKind KindOf(string tool) => Kinds[tool];

    /// <summary>Araç bu sunucu ve Live sürümünde neden kullanılamaz? Kullanılabiliyorsa null.</summary>
    public static string? Blocked(string tool, JsonObject? a, SessionInfo live, IReadOnlyDictionary<string, ToolDefinition> tools)
    {
        if (Closed.Contains(tool)) return L.T("action.closed." + tool);
        if (!Kinds.ContainsKey(tool)) return L.F("action.unknown", tool);
        if (!tools.ContainsKey(tool) && Kinds[tool] == ActionKind.Bridge) return L.T(tools.ContainsKey("read_clips") ? "action.bridgeLive12" : "action.needsBridge");
        if (!tools.ContainsKey(tool)) return L.F("feature.toolMissing", tool);
        if (live.BridgeProtocol < LiveInstallation.ExpectedProtocol) return L.F("feature.protocol", live.BridgeProtocol);
        string? Needs(string v) => AtLeast(live, v) ? null : L.F("action.needsLive", v, live.LiveVersion);
        return tool switch
        {
            "insert_device" => Needs("12.3") is { } r ? r + " " + L.T("action.useBrowser") : null,
            "move_device" or "insert_rack_chain" => Needs("12.3"),
            "replace_simpler_sample" => Needs("12.4"),
            "create_clip" when a?["audio_path"] is not null => Needs(AudioClips),
            "create_track" when (string?)a?["kind"] == "take_lane" => Needs("12.2"),
            "load_browser_item" when a?["device_index"] is not null => Needs("12.3"),
            "write_automation" when (a?["points"] as JsonArray)?.OfType<JsonObject>().Any(p => LiveGateway.D(p["time"]) == 0) == true => live.Capabilities.Contains("automation_zero_boundary") ? null : L.T("action.automationZero"),
            _ => null,
        };
    }

    /// <summary>Çağrının dokunduğu normal kanalların dizinleri. Return ve master kilitlenemez, burada yer almaz.</summary>
    public static IReadOnlyList<int> TrackIndexes(string tool, JsonObject a)
    {
        var list = new List<int>();
        void Add(string key, string? typeKey) { if (LiveGateway.I(a[key]) is { } i && (typeKey is null || (string?)a[typeKey] is null or "track")) list.Add(i); }
        if (tool == "create_track") { if ((string?)a["kind"] == "take_lane") Add("track_index", null); return list; }
        if (tool == "set_track_settings" && a["track_index"] is null) return list;
        Add("track_index", "track_type");
        if (tool == "load_browser_item" && a["track_index"] is null && (string?)a["track_type"] is null or "track" && !list.Contains(0)) list.Add(0);
        Add("src_track_index", "src_track_type");
        Add("dst_track_index", "dst_track_type");
        Add("dst_track", null);
        return [.. list.Distinct()];
    }

    /// <summary>Çağrının hedef aldığı, zincirde zaten duran cihaz: kanalın adresi ve cihazın sırası. Rack içine eklenen cihazda hedef rack'tir.</summary>
    public static (JsonObject Where, int Device)? Target(string tool, JsonObject a)
    {
        var (track, type, device) = tool switch
        {
            "move_device" => ("src_track_index", "src_track_type", "src_device_index"),
            "insert_device" => ("track_index", "track_type", "rack_index"),
            "load_browser_item" => ("", "", ""),
            _ => ("track_index", "track_type", "device_index"),
        };
        if (device.Length == 0 || LiveGateway.I(a[device]) is not { } i) return null;
        return (new() { ["track_index"] = LiveGateway.I(a[track]) ?? 0, ["track_type"] = LiveGateway.S(a[type]) ?? "track" }, i);
    }

    /// <summary>
    /// İstenen yönlendirme, Live'ın sunduğu adlardan hangisi? Live kanal adının başına sıra numarası koyabilir ("3-Kick"); ad yine tek bir
    /// seçeneğe uyuyorsa o seçilir. Birden çok seçenek uyuyorsa tahmin edilmez.
    /// </summary>
    public static string? Pick(IEnumerable<string> options, string wanted)
    {
        var all = options.Distinct().ToList();
        static string Bare(string s) => s.TrimStart("0123456789".ToCharArray()) is ['-' or ' ', .. var rest] && s.Length > 0 && char.IsDigit(s[0]) ? rest.Trim() : s.Trim();
        if (all.Contains(wanted)) return wanted;
        // Ana çıkışın adı Live 11'de Master, Live 12'de Main.
        if (wanted.Trim().ToLowerInvariant() is "master" or "main" && all.Where(o => o is "Master" or "Main").ToList() is [var main]) return main;
        foreach (var by in new Func<string, bool>[] { o => o.Equals(wanted.Trim(), StringComparison.OrdinalIgnoreCase), o => Bare(o).Equals(Bare(wanted), StringComparison.OrdinalIgnoreCase) })
            if (all.Where(by).ToList() is { Count: > 0 } hit) return hit.Count == 1 ? hit[0] : null;
        return null;
    }

    /// <summary>Bütün kanalları birden etkileyen araçlar; tek bir kilit bile varsa çalışmaz.</summary>
    public static bool TouchesAll(string tool) => tool == "delete_scene";

    public static (int Track, int Slot)? Slot(string tool, JsonObject a)
    {
        int? t = LiveGateway.I(a["track_index"]), c = LiveGateway.I(a["clip_index"]);
        if (tool == "clip_operation" && (string?)a["op"] == "duplicate_to") (t, c) = (LiveGateway.I(a["dst_track"]) ?? t, LiveGateway.I(a["dst_scene"]));
        if (tool == "transform_clip" && LiveGateway.I(a["dest_clip_index"]) is { } d) c = d;
        return t is { } x && c is { } y ? (x, y) : null;
    }
}
