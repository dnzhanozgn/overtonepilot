using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>Bir okumayı, prodüktörün anlayacağı "şu an neye bakıyorum" cümlesine çevirir.</summary>
public static partial class ReadPhrase
{
    public static string For(ToolRead r, Snapshot? n)
    {
        var a = Object(r.Request);
        var tool = r.Tool == "live_read" ? LiveGateway.S(a["tool"]) ?? "" : r.Tool;
        if (r.Tool == "live_read") a = Object(LiveGateway.S(a["arguments"]));
        var track = Track(a, n);
        return tool switch
        {
            "search_library" => a["queries"] is JsonArray { Count: > 0 } qs && LiveGateway.S(qs[0]) is { Length: > 0 } book ? L.F("look.books", Short(book)) : L.T("look.book"),
            "open_guides" => L.T("look.guide"),
            "plan_denetimi" => L.T("look.check"),
            "search_browser" or "browse_library" or "preview_browser" => LiveGateway.S(a["query"]) is { Length: > 0 } q ? L.F("look.sound", Short(q)) : L.T("look.sounds"),
            "live_tools" or "live_devices" or "describe_device" or "list_recipes" => L.T("look.how"),
            "read_arrangement" or "get_arrangement_clips" or "read_clips" => track is null ? L.T("look.arrangement") : L.F("look.arrangementOf", track),
            _ when track is null => L.T("look.project"),
            "get_clip_notes" or "read_clip_notation" or "get_clip_info" or "detect_key" => L.F("look.notes", track),
            "read_track_devices" or "get_device_parameters" or "get_plugin_info" or "get_rack_info" => L.F("look.devices", track),
            _ => L.F("look.track", track),
        };
    }

    private static JsonObject Object(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonNode.Parse(json) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    private static string? Track(JsonObject a, Snapshot? n)
    {
        if (n is null) return null;
        var t = LiveGateway.S(a["track_id"]) is { } id ? n.Tracks.FirstOrDefault(x => x.Id == PayloadBuilder.FullId(id, n))
            : LiveGateway.D(a["track_index"]) is { } i ? n.Tracks.FirstOrDefault(x => x.Index == (int)i) : null;
        return t is null ? null : Short(Number().Replace(t.Name, ""));
    }

    private static string Short(string s) => s.Length > 34 ? s[..33].TrimEnd() + "…" : s;

    // Live, adsız kanalın başına sırasını yazar: "8-SubLab".
    [GeneratedRegex(@"^\d+-(?=.)")] private static partial Regex Number();
}
