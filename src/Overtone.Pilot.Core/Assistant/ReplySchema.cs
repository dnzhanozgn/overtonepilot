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
      "required":["reply","goal","constraints","section_question","options","screen_action"],
      "properties":{
        "reply":{"type":"string"},
        "goal":{"type":"string"},
        "constraints":{"type":"array","items":{"type":"string"}},
        "section_question":{"anyOf":[{"type":"string"},{"type":"null"}]},
        "options":{"type":"array","items":{
          "type":"object","additionalProperties":false,
          "required":["title","goal","section","basis","basis_kind","expected_effect","risk","verification","advice","source_ids","steps","actions"],
          "properties":{
            "title":{"type":"string"},"goal":{"type":"string"},"section":{"type":"string"},"basis":{"type":"string"},
            "basis_kind":{"type":"string","enum":["session_data","measurement","user_heard","source_quote","hypothesis"]},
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
              "properties":{"tool":{"type":"string"},"arguments":{"type":"string"},"summary":{"type":"string"}}}}
          }}},
        "screen_action":{"anyOf":[{"type":"null"},{
          "type":"object","additionalProperties":false,"required":["x","y","target","reason"],
          "properties":{"x":{"type":"integer"},"y":{"type":"integer"},"target":{"type":"string"},"reason":{"type":"string"}}}]}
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
                    [.. ((JsonArray)x["source_ids"]!).Select(s => (string)s!)]) { Actions = Actions((JsonArray)x["actions"]!) })],
                o["screen_action"] is JsonObject a ? new((int)a["x"]!, (int)a["y"]!, Req(a, "target"), Req(a, "reason")) : null);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or InvalidCastException or NullReferenceException)
        {
            throw new ModelException(ModelFailure.BadOutput, L.T("model.badOutput"), e);
        }
    }

    public static IReadOnlyList<DraftAction> Actions(JsonArray a) => [.. a.Select(x => (JsonObject)x!).Select(x => new DraftAction((string)x["tool"]!, LiveReads.Parse((string)x["arguments"]!), (string?)x["summary"] ?? ""))];

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
