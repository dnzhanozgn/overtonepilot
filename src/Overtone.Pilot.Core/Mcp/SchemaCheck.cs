using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Mcp;

/// <summary>Çağrıdan önce argümanları sunucunun tools/list ile bildirdiği şemaya göre denetler.</summary>
public static class SchemaCheck
{
    public static void Validate(ToolDefinition tool, JsonObject args)
    {
        var props = tool.InputSchema["properties"] as JsonObject ?? [];
        foreach (var r in tool.InputSchema["required"] as JsonArray ?? [])
            if (!args.ContainsKey((string)r!)) throw new ToolArgumentException(L.F("mcp.argMissing", tool.Name, (string)r!));
        foreach (var (name, value) in args)
        {
            if (props[name] is not JsonObject schema) throw new ToolArgumentException(L.F("mcp.argUnknown", tool.Name, name));
            if (!Matches(schema, value)) throw new ToolArgumentException(L.F("mcp.argInvalid", tool.Name, name));
        }
    }

    /// <summary>Master'ın kanal numarası yoktur, ama bazı araçlar yine de ister ve değerini kullanmaz.</summary>
    public static void FillMaster(ToolDefinition tool, JsonObject args)
    {
        if (args["track_type"]?.ToString() == "master" && args["track_index"] is null && tool.InputSchema["required"] is JsonArray r && r.Any(x => (string?)x == "track_index")) args["track_index"] = 0;
    }

    private static bool Matches(JsonObject schema, JsonNode? value)
    {
        if (schema["anyOf"] is JsonArray any) return any.OfType<JsonObject>().Any(s => Matches(s, value));
        if (schema["enum"] is JsonArray allowed && !allowed.Any(a => JsonNode.DeepEquals(a, value))) return false;
        var kind = value?.GetValueKind() ?? System.Text.Json.JsonValueKind.Null;
        var ok = (string?)schema["type"] switch
        {
            null => true,
            "null" => value is null,
            "string" => kind == System.Text.Json.JsonValueKind.String,
            "boolean" => kind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False,
            "integer" => kind == System.Text.Json.JsonValueKind.Number && Number(value!) % 1 == 0,
            "number" => kind == System.Text.Json.JsonValueKind.Number,
            "object" => value is JsonObject,
            "array" => value is JsonArray,
            _ => true,
        };
        if (!ok || kind != System.Text.Json.JsonValueKind.Number) return ok;
        var n = Number(value!);
        return double.IsFinite(n)
            && (schema["minimum"] is null || n >= Number(schema["minimum"]!))
            && (schema["maximum"] is null || n <= Number(schema["maximum"]!));
    }

    private static double Number(JsonNode n) => double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
}
