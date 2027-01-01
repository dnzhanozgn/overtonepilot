using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Live;

public enum Feature { SessionRead, DeviceParameters, Arrangement, AudioAnalysis, AudioCompare, Record, TrackWrite, DeviceWrite, InsertDevice, Bridge, NativeSave }

public sealed record FeatureState(Feature Feature, bool Enabled, string Reason)
{
    public string Name => L.T("feature." + Feature);
}

/// <summary>Bağlı sunucu ve Live sürümünde neyin çalıştığını, çalışmıyorsa gerekçesini üretir.</summary>
public static class FeatureTable
{
    public static IReadOnlyList<FeatureState> Evaluate(IToolClient? client, SessionInfo? live)
    {
        return [.. Enum.GetValues<Feature>().Select(f =>
        {
            var reason = Reason(f);
            return new FeatureState(f, reason is null, reason ?? L.T("feature.ok"));
        })];

        string? Reason(Feature f)
        {
            string? Tool(params string[] names) => names.FirstOrDefault(n => client?.Tools.ContainsKey(n) != true) is { } m ? L.F("feature.toolMissing", m) : null;
            if (client is null) return L.T("feature.noServer");
            if (f == Feature.AudioAnalysis) return Tool("analyze_audio_file");
            if (f == Feature.AudioCompare) return Tool("compare_audio_files");
            if (live is null) return L.T("feature.noLive");
            string? Capability(string c) => live.Capabilities.Contains(c) ? null : L.F("feature.capabilityMissing", c);
            string? Protocol() => live.BridgeProtocol < LiveInstallation.ExpectedProtocol ? L.F("feature.protocol", live.BridgeProtocol) : null;
            return f switch
            {
                Feature.SessionRead => Tool("get_session_info", "get_session_snapshot", "get_track_info"),
                Feature.DeviceParameters => Tool("get_device_parameters"),
                Feature.Arrangement => Tool("get_arrangement_clips"),
                Feature.Record => Tool("record_section") ?? Protocol() ?? Capability("recording_sample_bounds") ?? Capability("confirmed_transport") ?? Capability("stable_track_guards"),
                Feature.TrackWrite => Tool("set_track_settings") ?? Protocol() ?? Capability("stable_track_guards") ?? Capability("operation_receipts"),
                Feature.DeviceWrite => Tool("set_device_parameter") ?? Protocol() ?? Capability("operation_receipts"),
                Feature.InsertDevice => Tool("load_browser_item", "browse_library") ?? Protocol(),
                Feature.Bridge => live.Capabilities.Contains(PilotBridge.Capability) ? null : L.T("action.needsBridge"),
                Feature.NativeSave => L.F("feature.saveManual", live.LiveVersion),
                _ => null,
            };
        }
    }

    public static bool IsEnabled(this IReadOnlyList<FeatureState> table, Feature f) => table.FirstOrDefault(x => x.Feature == f)?.Enabled == true;
}
