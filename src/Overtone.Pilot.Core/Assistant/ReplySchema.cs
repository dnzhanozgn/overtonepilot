using System.Text.Json;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

public static class ReplySchema
{
    private const string Json = """
    {
      "type":"object","additionalProperties":false,
      "required":["reply","source_ids","goal","constraints","section_question","options","screen_action","sound"],
      "properties":{
        "reply":{"type":"string"},
        "source_ids":{"type":"array","items":{"type":"string"}},
        "goal":{"type":"string"},
        "constraints":{"type":"array","items":{"type":"string"}},
        "section_question":{"anyOf":[{"type":"string"},{"type":"null"}]},
        "options":{"type":"array","items":{
          "type":"object","additionalProperties":false,
          "required":["title","goal","section","basis","basis_kind","expected_effect","risk","verification","advice","source_ids","steps","actions","next"],
          "properties":{
            "title":{"type":"string"},"goal":{"type":"string"},"section":{"type":"string"},"basis":{"type":"string"},
            "basis_kind":{"type":"string","enum":["session_data","measurement","listening","user_heard","source_quote","hypothesis"]},
            "expected_effect":{"type":"string"},"risk":{"type":"string"},"verification":{"type":"string"},
            "advice":{"anyOf":[{"type":"string"},{"type":"null"}]},
            "source_ids":{"type":"array","items":{"type":"string"}},
            "steps":{"type":"array","items":{
              "type":"object","additionalProperties":false,
              "required":["kind","track_id","new_value","new_display","send_index","device_index","parameter_index","parameter_name"],
              "properties":{
                "kind":{"type":"string","enum":["track_volume","track_pan","track_mute","track_send","device_parameter"]},
                "track_id":{"type":"string"},
                "new_value":{"anyOf":[{"type":"number"},{"type":"null"}]},
                "new_display":{"anyOf":[{"type":"string"},{"type":"null"}]},
                "send_index":{"anyOf":[{"type":"integer"},{"type":"null"}]},
                "device_index":{"anyOf":[{"type":"integer"},{"type":"null"}]},
                "parameter_index":{"anyOf":[{"type":"integer"},{"type":"null"}]},
                "parameter_name":{"anyOf":[{"type":"string"},{"type":"null"}]}
              }}},
            "actions":{"type":"array","items":{
              "type":"object","additionalProperties":false,"required":["tool","arguments","summary"],
              "properties":{"tool":{"type":"string"},"arguments":{"type":"string"},"summary":{"type":"string"}}}},
            "next":{"anyOf":[{"type":"string"},{"type":"null"}]}
          }}},
        "screen_action":{"anyOf":[{"type":"null"},{
          "type":"object","additionalProperties":false,"required":["x","y","target","reason"],
          "properties":{"x":{"type":"integer"},"y":{"type":"integer"},"target":{"type":"string"},"reason":{"type":"string"}}}]},
        "sound":{"anyOf":[{"type":"null"},{
          "type":"object","additionalProperties":false,"required":["description","title","loop","key","follow_tempo","beat","at_end","until_beat"],
          "properties":{"description":{"type":"string"},"title":{"type":"string"},"loop":{"type":"boolean"},"key":{"anyOf":[{"type":"string"},{"type":"null"}]},"follow_tempo":{"type":"boolean"},
            "beat":{"type":"number"},"at_end":{"type":"boolean"},"until_beat":{"anyOf":[{"type":"number"},{"type":"null"}]}}}]}
      }
    }
    """;

    public static Dictionary<string, JsonElement> Schema => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Json)!;

    /// <summary>Şema API'de zorlansa da çıktı burada yeniden denetlenir. Üçten fazla seçenek kesilir.</summary>
    public static ModelReply Parse(string text)
    {
        try
        {
            var o = JsonNode.Parse(text) as JsonObject ?? throw new FormatException();
            string Req(JsonObject n, string k) => (string?)n[k] ?? throw new FormatException(k);
            return new(
                Req(o, "reply"), Req(o, "goal"), [.. ((JsonArray)o["constraints"]!).Select(x => (string)x!)], Blank((string?)o["section_question"]),
                [.. ((JsonArray)o["options"]!).Take(3).Select(x => (JsonObject)x!).Select(x => new DraftProposal(
                    Req(x, "title"), Req(x, "goal"), Req(x, "section"), Req(x, "basis"), Req(x, "basis_kind"), Req(x, "expected_effect"), Req(x, "risk"), Req(x, "verification"), Blank((string?)x["advice"]),
                    [.. ((JsonArray)x["steps"]!).Select(s => (JsonObject)s!).Select(s => new DraftStep(Req(s, "kind"), Req(s, "track_id"), (double?)s["new_value"], Blank((string?)s["new_display"]), (int?)s["send_index"], (int?)s["device_index"], (int?)s["parameter_index"], Blank((string?)s["parameter_name"])))],
                    [.. ((JsonArray)x["source_ids"]!).Select(s => (string)s!)]) { Actions = Actions((JsonArray)x["actions"]!), Next = Blank((string?)x["next"]) })],
                o["screen_action"] is JsonObject a ? new((int)a["x"]!, (int)a["y"]!, Req(a, "target"), Req(a, "reason")) : null)
                { SourceIds = o["source_ids"] is JsonArray ids ? [.. ids.Select(x => (string)x!)] : [], Sound = o["sound"] is JsonObject s1 ? Sound(s1) : null };
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or InvalidCastException or NullReferenceException)
        {
            throw new ModelException(ModelFailure.BadOutput, L.T("model.badOutput"), e);
        }
    }

    /// <summary>Tarifi olmayan ya da yeri anlamsız olan ses isteği düşer; bilinmeyen ton Suno'ya bırakılır.</summary>
    private static Suno.SoundDraft? Sound(JsonObject o)
    {
        if (Blank((string?)o["description"]) is not { } what || (double?)o["beat"] is not (>= 0 and < 100_000 and var beat)) return null;
        var key = (string?)o["key"];
        return new(what.Trim(), Blank((string?)o["title"])?.Trim() ?? "Suno", (bool?)o["loop"] == true, Suno.SoundDraft.Keys.FirstOrDefault(k => k == key), (bool?)o["follow_tempo"] == true, beat, (bool?)o["at_end"] == true, (double?)o["until_beat"] is { } u && u > beat ? u : null);
    }

    /// <summary>Yazılmakta olan JSON'dan yanıt metninin şimdiye kadarki kısmı. Henüz başlamadıysa boş.</summary>
    public static string PartialReply(string json)
    {
        var i = json.IndexOf("\"reply\"", StringComparison.Ordinal);
        if (i < 0 || (i = json.IndexOf(':', i)) < 0 || (i = json.IndexOf('"', i)) < 0) return "";
        var b = new System.Text.StringBuilder();
        for (i++; i < json.Length && json[i] != '"'; i++)
        {
            if (json[i] != '\\') { b.Append(json[i]); continue; }
            if (++i >= json.Length) break;
            if (json[i] == 'u')
            {
                if (i + 4 >= json.Length) break;
                if (ushort.TryParse(json.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var c)) b.Append((char)c);
                i += 4;
            }
            else b.Append(json[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' or 'f' => ' ', var c => c });
        }
        return b.ToString();
    }

    /// <summary>Yazılmakta olan yanıtta plana geçildiyse şimdiye kadar yazılan adım sayısı, geçilmediyse null.</summary>
    public static int? PartialSteps(string json)
    {
        var i = json.IndexOf("\"options\"", StringComparison.Ordinal);
        if (i < 0 || json.IndexOf("\"title\"", i, StringComparison.Ordinal) < 0) return null;
        var n = 0;
        foreach (var key in new[] { "\"tool\"", "\"track_id\"" })
            for (var at = json.IndexOf(key, i, StringComparison.Ordinal); at >= 0; at = json.IndexOf(key, at + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    public static IReadOnlyList<DraftAction> Actions(JsonArray a) => [.. a.Select(x => (JsonObject)x!).Select(x => new DraftAction((string)x["tool"]!, LiveReads.Parse((string)x["arguments"]!), (string?)x["summary"] ?? ""))];

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
