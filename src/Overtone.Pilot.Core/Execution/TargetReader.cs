using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Execution;

public sealed record TargetValue(double Value, string? Display, double Min, double Max, bool Quantized, IReadOnlyList<string> Items, string? DisplayMin, string? DisplayMax, AutomationEvidence Automation, string? Problem);

/// <summary>Bir hedefin tam hassasiyetli değerini ve yazılabilirliğini Live'dan okur.</summary>
public sealed class TargetReader(ILiveReader live)
{
    public async Task<TargetValue> ReadAsync(StepTarget t, string? alsPath, bool includeAutomation, CancellationToken ct)
    {
        var track = await live.GetTrackAsync(t.TrackIndex, ct).ConfigureAwait(false);
        string? problem = track.Frozen ? L.F("plan.frozen", t.TrackName) : null;
        if (t.Kind != StepKind.DeviceParameter)
        {
            if (t.Kind == StepKind.TrackSend && (t.SendIndex is not { } s || s < 0 || s >= track.Sends.Count))
                return new(0, null, 0, 1, false, [], null, null, AutomationEvidence.None, L.T("plan.sendMissing"));
            var automation = AutomationEvidence.Unverifiable;
            if (includeAutomation && alsPath is not null && await live.GetSavedAutomationLanesAsync(alsPath, t.TrackIndex, track.Name, ct).ConfigureAwait(false) == 0)
                automation = AutomationEvidence.SavedSetClean;
            return t.Kind switch
            {
                StepKind.TrackVolume => new(track.Volume, null, 0, 1, false, [], null, null, automation, problem),
                StepKind.TrackPan => new(track.Pan, null, -1, 1, false, [], null, null, automation, problem),
                StepKind.TrackMute => new(track.Mute ? 1 : 0, null, 0, 1, true, [], null, null, automation, problem),
                _ => new(track.Sends[t.SendIndex!.Value], null, 0, 1, false, [], null, null, automation, problem),
            };
        }

        var d = t.DeviceIndex is { } di && di < track.Devices.Count ? track.Devices[di] : null;
        if (d is null || d.Name != t.DeviceName || (t.DeviceClass is not null && d.ClassName != t.DeviceClass))
            return new(0, null, 0, 0, false, [], null, null, AutomationEvidence.None, L.F("plan.deviceChanged", t.DeviceName));
        var all = await live.GetDeviceParametersAsync(t.TrackIndex, d.Index, t.ParameterName, ct).ConfigureAwait(false);
        var p = all.Parameters.FirstOrDefault(x => x.Index == t.ParameterIndex && x.Name == t.ParameterName);
        if (p is null) return new(0, null, 0, 0, false, [], null, null, AutomationEvidence.None, L.F("plan.parameterChanged", t.ParameterName));
        if (!p.Enabled) problem ??= L.F("plan.parameterDisabled", p.Name);
        return new(p.Value, p.Display, p.Min, p.Max, p.Quantized, p.Items, p.DisplayMin, p.DisplayMax, p.AutomationState == 0 ? AutomationEvidence.None : AutomationEvidence.Automated, problem);
    }

    /// <summary>Yeni değeri şemaya ve aralığa göre denetler. Sorun yoksa null döner.</summary>
    public static string? CheckValue(StepKind kind, TargetValue c, double? native, string? display)
    {
        if ((native is null) == (display is null)) return L.T("plan.oneValue");
        if (native is { } n)
        {
            if (!double.IsFinite(n) || n < c.Min || n > c.Max) return L.F("plan.outOfRange", PlanStep.Format(n), PlanStep.Format(c.Min), PlanStep.Format(c.Max));
            if (c.Quantized && n != Math.Round(n)) return L.T("plan.quantized");
            return Math.Abs(n - c.Value) <= Tolerance(c.Min, c.Max) ? L.T("plan.noChange") : null;
        }
        if (kind != StepKind.DeviceParameter) return L.T("plan.mixerRawOnly");
        if (c.Quantized) return c.Items.Contains(display!, StringComparer.OrdinalIgnoreCase) ? null : L.F("plan.unknownLabel", display);
        if (DisplayValue.Parse(display) is not { Unit.Length: > 0 } want) return L.F("plan.displayUnreadable", display);
        if (DisplayValue.Parse(c.DisplayMin) is not { } lo || DisplayValue.Parse(c.DisplayMax) is not { } hi || lo.Unit != want.Unit && hi.Unit != want.Unit)
            return L.F("plan.displayRangeUnknown", display);
        return want.Value < Math.Min(lo.Value, hi.Value) || want.Value > Math.Max(lo.Value, hi.Value) ? L.F("plan.outOfRange", display, c.DisplayMin, c.DisplayMax) : null;
    }

    public static double Tolerance(double min, double max) => 1e-5 * Math.Max(1, max - min);

    public static JsonNode ToJson(StepKind kind, double value) => kind == StepKind.TrackMute ? JsonValue.Create(value >= 0.5) : JsonValue.Create(value);
}
