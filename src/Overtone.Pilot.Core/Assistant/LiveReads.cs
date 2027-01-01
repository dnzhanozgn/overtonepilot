using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>Modelin AbletonMCP'yi tanıması, ve seti okuması. Buradan yazma yapılamaz.</summary>
public sealed class LiveReads(LiveGateway live, HandleBook handles, DeviceCatalog devices)
{
    private const int MaxChars = 16000;
    // Ölçüm yalnız kullanıcının seçtiği kaynakta, Pilot'un kendi akışından yapılır.
    private static readonly HashSet<string> Closed = ["analyze_audio_file", "compare_audio_files", "visualize_audio_file"];
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public async Task<string> CatalogAsync(IReadOnlyList<string> names, CancellationToken ct) => Catalog(names, await live.GetSessionAsync(ct).ConfigureAwait(false));

    private string Catalog(IReadOnlyList<string> names, SessionInfo session)
    {
        var b = new StringBuilder();
        if (names.Count > 0)
        {
            foreach (var n in names.Distinct().Take(12))
                if (live.Tools.TryGetValue(n, out var t))
                {
                    b.AppendLine($"## {n}").AppendLine(t.Description).AppendLine(Compact(t.InputSchema).ToJsonString(Json));
                    if (!t.ReadOnly && ActionCatalog.Blocked(n, null, session, live.Tools) is { } why) b.AppendLine("KULLANILAMAZ: " + why);
                }
                else b.AppendLine($"## {n}\nSunucuda yok.");
            return b.ToString();
        }
        b.AppendLine($"Live {session.LiveVersion}. Parametreler için adları live_tools aracına ver.");
        b.AppendLine("OKUYANLAR (live_read ile):");
        foreach (var t in live.Tools.Values.Where(t => t.ReadOnly && !Closed.Contains(t.Name))) b.AppendLine($"- {t.Name}: {First(t)}");
        b.AppendLine("YAZANLAR (yalnız actions içinde, kullanıcı onayıyla):");
        foreach (var t in live.Tools.Values.Where(t => !t.ReadOnly && t.Name != PilotBridge.Remover))
            b.AppendLine($"- {t.Name}: {(ActionCatalog.Blocked(t.Name, null, session, live.Tools) is { } why ? "KULLANILAMAZ: " + why : First(t))}");
        return b.ToString();

        static string First(ToolDefinition t) { var s = t.Description.Trim().Split('\n')[0]; return s.Length > 170 ? s[..170] + "…" : s; }
    }

    // Şemadaki başlık ve boş varsayılanlar modele bir şey katmaz.
    private static JsonNode Compact(JsonNode n) => n switch
    {
        JsonObject o => new JsonObject(o.Where(x => (x.Value as JsonObject)?["x-pilot"] is null).Where(x => x.Key != "title" || x.Value is JsonObject).Where(x => !(x.Key == "default" && x.Value is null)).Select(x => KeyValuePair.Create(x.Key, x.Value is null ? null : Compact(x.Value)))),
        JsonArray a => new JsonArray([.. a.Select(x => x is null ? null : Compact(x))]),
        _ => n.DeepClone(),
    };

    public async Task<string> ReadAsync(string tool, string arguments, CancellationToken ct)
    {
        if (Closed.Contains(tool)) throw new InvalidOperationException(L.T("action.closed.audio"));
        if (!live.Tools.TryGetValue(tool, out var d) || !d.ReadOnly) throw new InvalidOperationException(L.F("action.notRead", tool));
        var a = Parse(arguments);
        foreach (var (k, v) in a.ToList())
            if (LiveGateway.S(v) is { } s)
            {
                if (handles.Resolve(s) is { } h) a[k] = h.Value;
                else if (HandleBook.IsPath(s)) throw new InvalidOperationException(L.F("action.badHandle", "file"));
            }
        SchemaCheck.FillMaster(d, a);
        var r = await live.ReadRawAsync(tool, a, ct).ConfigureAwait(false);
        var text = handles.Mask(r)!.ToJsonString(Json);
        return text.Length <= MaxChars ? text : text[..MaxChars] + $"\n… kesildi, toplam {text.Length} karakter. Aralığı veya sorguyu daralt.";
    }

    public async Task<string> DevicesAsync(CancellationToken ct) =>
        string.Join("\n", (await devices.GetAsync(ct).ConfigureAwait(false)).Values.GroupBy(x => x.Root).Select(g => $"{g.Key}: {string.Join(", ", g.Select(x => x.Name).Order())}"))
        + "\nEklemek için insert_device içinde device_name alanına adı yaz; o araç kullanılamıyorsa load_browser_item içinde uri alanına \"device:Ad\" yaz.";

    // Aranjman, miks ve zincir planlarının neredeyse hepsinde geçen araçlar.
    private static readonly string[] Common = ["copy_arrangement_clip", "move_arrangement_clip", "set_arrangement_clip", "create_track", "create_clip", "write_clip_notation", "edit_notes", "clip_operation", "duplicate_to_arrangement", "delete_arrangement_clip", "create_locator", "set_track_settings", "set_session_settings", "insert_device", "load_browser_item", "set_device_parameter"];

    /// <summary>Konuşmanın başında bir kez giden araç listesi, sık kullanılan şemalar ve yerleşik cihazlar.</summary>
    public async Task<string> ReferenceAsync(CancellationToken ct)
    {
        var s = await live.GetSessionAsync(ct).ConfigureAwait(false);
        // Metin yalnız Live'ın sürümüne ve yeteneklerine bağlıdır; her konuşmada yeniden kurulmaz.
        var key = string.Join('|', [L.Language, s.LiveVersion, $"{s.BridgeProtocol}", $"{live.Tools.Count}", .. s.Capabilities.Order()]);
        if (_reference is { } r && r.Key == key) return r.Text;
        var text = string.Join("\n\n", Catalog([], s), "Sık kullanılanların şemaları:\n" + Catalog([.. Common.Where(t => live.Tools.ContainsKey(t) && ActionCatalog.Blocked(t, null, s, live.Tools) is null)], s), "Yerleşik cihazlar:\n" + await DevicesAsync(ct).ConfigureAwait(false));
        _reference = new(key, text);
        return text;
    }

    private sealed record Reference(string Key, string Text);
    private Reference? _reference;

    private const int MaxMusic = 9000;

    public async Task<string> MusicAsync(Snapshot n, double beatsPerBar, CancellationToken ct)
    {
        if (!live.Tools.TryGetValue("read_clip_notation", out var tool) || !tool.ReadOnly) return "";
        var b = new StringBuilder();
        foreach (var t in n.Tracks.Where(t => t.Type == "midi" && t.SessionClips > 0))
        {
            var d = await live.ReadRawAsync("get_track_info", new() { ["track_index"] = t.Index }, ct).ConfigureAwait(false);
            foreach (var slot in (d["clip_slots"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (LiveGateway.D(slot["index"]) is not { } i) continue;
                if (b.Length > MaxMusic) return b.Append("… kalan klipleri live_read read_clip_notation ile oku").ToString();
                try
                {
                    var c = await live.ReadRawAsync("read_clip_notation", new() { ["track_index"] = t.Index, ["clip_index"] = (int)i, ["beats_per_bar"] = beatsPerBar }, ct).ConfigureAwait(false);
                    var notes = LiveGateway.S(c["notation"]) ?? "";
                    b.AppendLine($"{PayloadBuilder.ShortId(t.Id)} {t.Name}, Session klibi {(int)i}, {LiveGateway.D(c["length"])?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} vuruş: {(notes.Length > 900 ? notes[..900] + " …" : notes).ReplaceLineEndings(" / ")}");
                }
                catch (LiveToolException) { }
            }
        }
        return b.ToString().TrimEnd();
    }

    public static JsonObject Parse(string json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException(L.T("action.badJson")); }
        catch (JsonException e) { throw new InvalidOperationException(L.T("action.badJson"), e); }
    }
}
