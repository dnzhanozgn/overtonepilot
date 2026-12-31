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

/// <summary>Modelin AbletonMCP'yi tanıması, okuması ve planını denetletmesi. Buradan yazma yapılamaz.</summary>
public sealed class LiveReads(LiveGateway live, HandleBook handles, DeviceCatalog devices, ActionPlanner planner)
{
    private const int MaxChars = 16000;
    // Ölçüm yalnız kullanıcının seçtiği kaynakta, Pilot'un kendi akışından yapılır.
    private static readonly HashSet<string> Closed = ["analyze_audio_file", "compare_audio_files", "visualize_audio_file"];
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public async Task<string> CatalogAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        var session = await live.GetSessionAsync(ct).ConfigureAwait(false);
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
        foreach (var t in live.Tools.Values.Where(t => !t.ReadOnly))
            b.AppendLine($"- {t.Name}: {(ActionCatalog.Blocked(t.Name, null, session, live.Tools) is { } why ? "KULLANILAMAZ: " + why : First(t))}");
        return b.ToString();

        static string First(ToolDefinition t) { var s = t.Description.Trim().Split('\n')[0]; return s.Length > 170 ? s[..170] + "…" : s; }
    }

    // Şemadaki başlık ve boş varsayılanlar modele bir şey katmaz.
    private static JsonNode Compact(JsonNode n) => n switch
    {
        JsonObject o => new JsonObject(o.Where(x => x.Key != "title" || x.Value is JsonObject).Where(x => !(x.Key == "default" && x.Value is null)).Select(x => KeyValuePair.Create(x.Key, x.Value is null ? null : Compact(x.Value)))),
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
        var r = await live.ReadRawAsync(tool, a, ct).ConfigureAwait(false);
        var text = handles.Mask(r)!.ToJsonString(Json);
        return text.Length <= MaxChars ? text : text[..MaxChars] + $"\n… kesildi, toplam {text.Length} karakter. Aralığı veya sorguyu daralt.";
    }

    public async Task<string> DevicesAsync(CancellationToken ct) =>
        string.Join("\n", (await devices.GetAsync(ct).ConfigureAwait(false)).Values.GroupBy(x => x.Root).Select(g => $"{g.Key}: {string.Join(", ", g.Select(x => x.Name).Order())}"))
        + "\nYüklemek için load_browser_item içinde uri alanına \"device:Ad\" yaz.";

    public async Task<string> CheckAsync(IReadOnlyList<DraftAction> actions, CancellationToken ct)
    {
        var session = await live.GetSessionAsync(ct).ConfigureAwait(false);
        var (steps, issues) = await planner.BuildAsync(actions, session, await live.GetSnapshotAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        var b = new StringBuilder();
        foreach (var (s, i) in steps.Select((s, i) => (s, i + 1))) b.AppendLine($"{i}. TAMAM {s.Title}: {s.Detail}{(s.Warning is null ? "" : " | UYARI " + s.Warning)}{(s.Reversible ? "" : " | Pilot geri alamaz")}");
        foreach (var i in issues) b.AppendLine($"HATA {i.Target}: {i.Reason}");
        return PayloadBuilder.Clean(b.ToString());
    }

    public static JsonObject Parse(string json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? [] : JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException(L.T("action.badJson")); }
        catch (JsonException e) { throw new InvalidOperationException(L.T("action.badJson"), e); }
    }
}
