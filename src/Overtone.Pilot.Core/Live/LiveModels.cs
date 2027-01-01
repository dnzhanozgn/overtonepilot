using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Live;

/// <summary>Scope, Remote Script'in açık set için ürettiği kimliktir. Set yeniden yüklenince değişir.</summary>
public sealed record SetIdentity(string Scope, string? FilePath, string? Name);

public sealed record Locator(string Name, double Time);

public sealed record SessionInfo(
    double Tempo, int Numerator, int Denominator, bool IsPlaying, bool RecordMode, double SongTime, double SongLength,
    bool LoopEnabled, double LoopStart, double LoopLength, string LiveVersion, string? SetName, string? FilePath,
    string BridgeVersion, int BridgeProtocol, IReadOnlySet<string> Capabilities, IReadOnlyList<Locator> Locators,
    double? MasterVolume, IReadOnlyList<string> MasterDevices)
{
    public double BeatsPerBar => Numerator * 4.0 / Denominator;
}

public sealed record TrackSummary(int Index, string Id, string Name, string Type, bool Muted, bool Soloed, bool Armed, double? RoundedVolume, int SessionClips, IReadOnlyList<string> Devices);

public sealed record Snapshot(string Scope, IReadOnlyList<TrackSummary> Tracks, IReadOnlyList<string> Returns)
{
    public bool IsDuplicate(TrackSummary t) => Tracks.Count(x => string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase)) > 1;

    /// <summary>Aynı adlı kanallar sıra numarası ve ilk cihazıyla ayrışır.</summary>
    public string DisplayName(TrackSummary t) => IsDuplicate(t)
        ? L.F("track.duplicate", t.Name, t.Index + 1, t.Devices.Count > 0 ? t.Devices[0] : t.Type)
        : t.Name;
}

public sealed record DeviceRef(int Index, string Name, string ClassName, string Type);

public sealed record TrackDetail(int Index, string Name, double Volume, double Pan, bool Mute, bool? Arm, bool Frozen, IReadOnlyList<double> Sends, IReadOnlyList<DeviceRef> Devices);

public sealed record DeviceParameter(int Index, string Name, double Value, double Min, double Max, bool Quantized, bool Enabled, int AutomationState, string? Display, string? DisplayMin, string? DisplayMax, IReadOnlyList<string> Items);

public sealed record DeviceParameters(string Device, string ClassName, IReadOnlyList<DeviceParameter> Parameters);

public sealed record ArrangementClip(string Name, double Start, double End, bool IsMidi);

public enum SectionSource { Loop, Locator, Manual }

public sealed record Section(string Label, double StartBeat, double EndBeat, SectionSource Source)
{
    public double Length => EndBeat - StartBeat;
    public double Seconds(double tempo) => Length * 60 / tempo;

    public static Section FromLoop(SessionInfo s) => new(L.F("section.loop", BarMath.Describe(s.LoopStart, s.LoopStart + s.LoopLength, s.BeatsPerBar)), s.LoopStart, s.LoopStart + s.LoopLength, SectionSource.Loop);
}

/// <summary>Kullanıcı ölçüleri 1'den sayar; Live konumları sıfır tabanlı çeyrek notadır.</summary>
public static class BarMath
{
    public static double BarToBeat(int bar, double beatsPerBar) => (bar - 1) * beatsPerBar;
    public static double BeatToBar(double beat, double beatsPerBar) => beat / beatsPerBar + 1;

    public static Section FromBars(int first, int last, double beatsPerBar)
    {
        if (first < 1 || last < first) throw new ArgumentOutOfRangeException(nameof(last), L.T("section.invalidBars"));
        return new(L.F("section.bars", first, last), BarToBeat(first, beatsPerBar), BarToBeat(last + 1, beatsPerBar), SectionSource.Manual);
    }

    /// <summary>Tam ölçülere oturan aralık ilk ve son ölçüsüyle, oturmayan aralık başlangıç ve bitiş noktasıyla yazılır.</summary>
    public static string Describe(double start, double end, double beatsPerBar)
    {
        double a = BeatToBar(start, beatsPerBar), b = BeatToBar(end, beatsPerBar);
        var whole = Math.Abs(a - Math.Round(a)) < 1e-3 && Math.Abs(b - Math.Round(b)) < 1e-3 && b - a > 0.5;
        return $"{a:0.##}–{(whole ? b - 1 : b):0.##}";
    }
}
