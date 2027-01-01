using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Live;

/// <summary>Sunucunun araç hatası. MayHaveApplied true ise ya da bilinmiyorsa yazma uygulanmış olabilir.</summary>
public sealed class LiveToolException(string tool, ToolError error) : Exception(error.Message)
{
    public string Tool { get; } = tool;
    public ToolError Error { get; } = error;
    public bool LiveUnreachable => Error.Type is "AbletonNotConnectedError" or "AbletonConnectionLostError" or "AbletonTimeoutError";
}

/// <summary>Live okumaları. Bu arayüzde setin durumunu değiştiren hiçbir üye yoktur.</summary>
public interface ILiveReader
{
    Task<SessionInfo> GetSessionAsync(CancellationToken ct);
    Task<Snapshot> GetSnapshotAsync(CancellationToken ct);
    Task<TrackDetail> GetTrackAsync(int index, CancellationToken ct);
    Task<DeviceParameters> GetDeviceParametersAsync(int track, int device, string? query, CancellationToken ct);
    Task<IReadOnlyList<ArrangementClip>> GetArrangementAsync(int track, CancellationToken ct);
    /// <summary>Kayıtlı .als dosyasındaki otomasyon şeridi sayısı. Okunamıyorsa null.</summary>
    Task<int?> GetSavedAutomationLanesAsync(string alsPath, int track, string trackName, CancellationToken ct);
    Task<string?> GetOperationStateAsync(string operationId, CancellationToken ct);
}

/// <summary>Set yazmaları. Yalnız işlem yürütücüsü ve kayıt servisi kullanır.</summary>
public interface ILiveWriter
{
    Task SetTrackAsync(int index, string expectedId, string field, JsonNode value, CancellationToken ct);
    Task<string?> SetDeviceParameterAsync(int track, int device, int parameter, JsonNode value, CancellationToken ct);
}

public sealed class LiveGateway(IToolClient client) : ILiveReader, ILiveWriter
{
    // Live kapalıyken sunucu yaklaşık 17 saniye yeniden bağlanmayı dener.
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan WriteTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public async Task<JsonObject> CallAsync(string tool, JsonObject args, TimeSpan timeout, CancellationToken ct)
    {
        var r = await client.CallAsync(tool, args, timeout, ct).ConfigureAwait(false);
        return r.Error is null ? r.Data : throw new LiveToolException(tool, r.Error);
    }

    public IReadOnlyDictionary<string, ToolDefinition> Tools => client.Tools;

    /// <summary>Aynı okumayı bir kez yapan görünüm. Yalnız hiçbir şeyin yazılmadığı kısa bir iş için kullanılır.</summary>
    public LiveGateway Frozen() => new(new FrozenReads(client)) { ReadTimeout = ReadTimeout, WriteTimeout = WriteTimeout };

    /// <summary>Sunucunun salt okunur diye bildirdiği araçları çağırır, başkasını reddeder.</summary>
    public Task<JsonObject> ReadRawAsync(string tool, JsonObject args, CancellationToken ct) =>
        client.Tools.TryGetValue(tool, out var d) && d.ReadOnly ? Read(tool, args, ct) : throw new ToolUnavailableException(L.F("feature.toolMissing", tool));

    private Task<JsonObject> Read(string tool, JsonObject args, CancellationToken ct) => CallAsync(tool, args, ReadTimeout, ct);

    public async Task<SessionInfo> GetSessionAsync(CancellationToken ct)
    {
        var d = await Read("get_session_info", new() { ["include_locators"] = true }, ct).ConfigureAwait(false);
        var master = d["master_track"] as JsonObject;
        return new(
            D(d["tempo"]) ?? throw Missing("tempo"), I(d["signature_numerator"]) ?? 4, I(d["signature_denominator"]) ?? 4,
            B(d["is_playing"]), B(d["record_mode"]), D(d["current_song_time"]) ?? 0, D(d["song_length"]) ?? 0,
            B(d["loop"]), D(d["loop_start"]) ?? 0, D(d["loop_length"]) ?? 0, S(d["live_version"]) ?? "?", S(d["set_name"]), S(d["file_path"]),
            S(d["bridge_version"]) ?? "?", I(d["bridge_protocol"]) ?? 1,
            (d["capabilities"] as JsonArray ?? []).Select(x => (string)x!).ToHashSet(),
            [.. (d["locators"]?["locators"] as JsonArray ?? []).OfType<JsonObject>().Select(x => new Locator(S(x["name"]) ?? "", D(x["time"]) ?? 0))],
            D(master?["volume"]), Names(master?["devices"]));
    }

    public async Task<Snapshot> GetSnapshotAsync(CancellationToken ct)
    {
        var d = await Read("get_session_snapshot", [], ct).ConfigureAwait(false);
        return new(S(d["snapshot_scope"]) ?? throw Missing("snapshot_scope"),
            [.. (d["tracks"] as JsonArray ?? []).OfType<JsonObject>().Select(t => new TrackSummary(
                I(t["index"]) ?? throw Missing("index"), S(t["id"]) ?? throw Missing("id"), S(t["name"]) ?? "", S(t["type"]) ?? "?",
                B(t["muted"]), B(t["soloed"]), B(t["armed"]), D(t["volume"]), I(t["session_clip_count"]) ?? 0,
                [.. (t["devices"] as JsonArray ?? []).Select(x => (string)x!)]))],
            [.. (d["return_tracks"] as JsonArray ?? []).Select(x => (string)x!)]);
    }

    public async Task<TrackDetail> GetTrackAsync(int index, CancellationToken ct)
    {
        var d = await Read("get_track_info", new() { ["track_index"] = index }, ct).ConfigureAwait(false);
        return new(index, S(d["name"]) ?? "", D(d["volume"]) ?? throw Missing("volume"), D(d["panning"]) ?? throw Missing("panning"), B(d["mute"]),
            d["arm"] is null ? null : B(d["arm"]), B(d["is_frozen"]), [.. (d["sends"] as JsonArray ?? []).Select(x => D(x) ?? 0)],
            [.. (d["devices"] as JsonArray ?? []).OfType<JsonObject>().Select(x => new DeviceRef(I(x["index"]) ?? 0, S(x["name"]) ?? "", S(x["class_name"]) ?? "", S(x["type"]) ?? ""))]);
    }

    public async Task<DeviceParameters> GetDeviceParametersAsync(int track, int device, string? query, CancellationToken ct)
    {
        var args = new JsonObject { ["track_index"] = track, ["device_index"] = device };
        if (!string.IsNullOrWhiteSpace(query)) args["query"] = query;
        var d = await Read("get_device_parameters", args, ct).ConfigureAwait(false);
        return new(S(d["device"]) ?? "", S(d["class_name"]) ?? "",
            [.. (d["parameters"] as JsonArray ?? []).OfType<JsonObject>().Select(p => new DeviceParameter(
                I(p["index"]) ?? throw Missing("index"), S(p["name"]) ?? "", D(p["value"]) ?? throw Missing("value"), D(p["min"]) ?? 0, D(p["max"]) ?? 0,
                B(p["is_quantized"]), B(p["is_enabled"]), I(p["automation_state"]) ?? 0, S(p["display"]), S(p["display_min"]), S(p["display_max"]),
                [.. (p["value_items"] as JsonArray ?? []).Select(x => (string)x!)]))]);
    }

    public async Task<IReadOnlyList<ArrangementClip>> GetArrangementAsync(int track, CancellationToken ct)
    {
        var d = await Read("get_arrangement_clips", new() { ["track_index"] = track }, ct).ConfigureAwait(false);
        return [.. (d["clips"] as JsonArray ?? []).OfType<JsonObject>().Select(c => new ArrangementClip(S(c["name"]) ?? "", D(c["start_time"]) ?? 0, D(c["end_time"]) ?? 0, B(c["is_midi_clip"])))];
    }

    public async Task<int?> GetSavedAutomationLanesAsync(string alsPath, int track, string trackName, CancellationToken ct)
    {
        try
        {
            var d = await Read("inspect_als", new() { ["path"] = alsPath, ["view"] = "details", ["track_index"] = track }, ct).ConfigureAwait(false);
            var t = (d["tracks"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
            return t is not null && S(t["name"]) is { } n && Same(n, trackName) ? I(t["automation_lanes"]) : null;
        }
        catch (Exception e) when (e is LiveToolException or McpException) { return null; }

        // Kayıtlı ad, Live'ın eklediği "3-" önekini taşımayabilir.
        static bool Same(string a, string b) => a == b || b.EndsWith("-" + a, StringComparison.Ordinal) || a.EndsWith("-" + b, StringComparison.Ordinal);
    }

    public async Task<string?> GetOperationStateAsync(string operationId, CancellationToken ct)
    {
        var d = await Read("get_session_info", new() { ["operation_id"] = operationId }, ct).ConfigureAwait(false);
        return S(d["operation"]?["state"]);
    }

    public Task SetTrackAsync(int index, string expectedId, string field, JsonNode value, CancellationToken ct) =>
        CallAsync("set_track_settings", new() { ["track_index"] = index, ["expected_track_id"] = expectedId, [field] = value }, WriteTimeout, ct);

    public async Task<string?> SetDeviceParameterAsync(int track, int device, int parameter, JsonNode value, CancellationToken ct)
    {
        var d = await CallAsync("set_device_parameter", new() { ["track_index"] = track, ["device_index"] = device, ["parameter"] = parameter, ["value"] = value }, WriteTimeout, ct).ConfigureAwait(false);
        return S(d["warning"]);
    }

    private static McpException Missing(string f) => new(L.F("live.fieldMissing", f));
    internal static double? D(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number ? double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) : null;
    internal static int? I(JsonNode? n) => D(n) is { } d ? (int)d : null;
    internal static bool B(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.True;
    internal static string? S(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string?)v : null;
    private static List<string> Names(JsonNode? n) => [.. (n as JsonArray ?? []).OfType<JsonObject>().Select(x => S(x["name"]) ?? "")];
}
