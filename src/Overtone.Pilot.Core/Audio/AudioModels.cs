using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Audio;

public enum AudioRole { File, Before, After, Reference }

/// <param name="Range">Kayıttan gelen doğrulanmış müzikal aralık. Dışarıdan açılan dosyada boştur.</param>
public sealed record AudioSource(string Path, AudioRole Role, string Label, MusicalRange? Range = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

public sealed record MusicalRange(double StartBeat, double EndBeat, double Tempo, string? SetPath)
{
    public bool Matches(MusicalRange o) => Math.Abs(StartBeat - o.StartBeat) < 1e-6 && Math.Abs(EndBeat - o.EndBeat) < 1e-6 && Math.Abs(Tempo - o.Tempo) < 1e-6 && SetPath == o.SetPath;
}

public sealed record BandLevel(string Name, int LowHz, int HighHz, double? Dbfs, double? EnergyPercent);

/// <summary>Boş alan "ölçülemedi" demektir, sıfır değildir.</summary>
public sealed record AudioReport(
    double StartSeconds, double AnalyzedSeconds, double? FileSeconds, bool Partial, int SampleRate, int Channels,
    double? Lufs, double? ShortTermMax, double? MomentaryMax, double? TruePeak, double? Rms, double? SamplePeak, double? Crest, double? FullScaleSamples,
    IReadOnlyList<BandLevel> Bands, double? Correlation, double? Width, double? Balance)
{
    /// <summary>Kısmi ölçümün LUFS değeri yalnız o aralığındır; parçanın entegre değeri olarak etiketlenmez.</summary>
    public string LufsLabel => L.T(Partial ? "measure.lufsRange" : "measure.lufsIntegrated");
    public string RangeText => L.F("measure.range", TimeSpan.FromSeconds(StartSeconds).ToString(@"m\:ss\.f"), TimeSpan.FromSeconds(StartSeconds + AnalyzedSeconds).ToString(@"m\:ss\.f"), AnalyzedSeconds);
    public bool IsSilent => TruePeak is null && Rms is null;

    public static AudioReport Parse(JsonObject d)
    {
        var channels = (d["channels"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var loud = d["loudness"] as JsonObject;
        var stereo = d["stereo"] as JsonObject;
        double? Max(string key) => channels.Select(c => LiveGateway.D(c[key])).Where(v => v is not null).DefaultIfEmpty(null).Max();
        return new(
            LiveGateway.D(d["start_seconds"]) ?? 0, LiveGateway.D(d["analyzed_seconds"]) ?? 0, LiveGateway.D(d["duration_seconds"]), LiveGateway.B(d["partial"]),
            LiveGateway.I(d["sample_rate"]) ?? 0, channels.Count,
            LiveGateway.D(loud?["integrated_lufs"]), LiveGateway.D(loud?["short_term_max_lufs"]), LiveGateway.D(loud?["momentary_max_lufs"]), LiveGateway.D(loud?["true_peak_dbtp"]),
            PowerMean(channels.Select(c => LiveGateway.D(c["rms_dbfs"]))), Max("sample_peak_dbfs"), Max("crest_factor_db"), channels.Count == 0 ? null : channels.Sum(c => LiveGateway.D(c["full_scale_samples"]) ?? 0),
            [.. (d["spectrum"]?["bands"] as JsonObject ?? []).Select(b => new BandLevel(b.Key, LiveGateway.I(b.Value?["hz"]?[0]) ?? 0, LiveGateway.I(b.Value?["hz"]?[1]) ?? 0, LiveGateway.D(b.Value?["dbfs"]), LiveGateway.D(b.Value?["energy_pct"])))],
            LiveGateway.D(stereo?["phase_correlation"]), LiveGateway.D(stereo?["stereo_width"]), LiveGateway.D(stereo?["lr_balance_db"]));
    }

    private static double? PowerMean(IEnumerable<double?> db)
    {
        var v = db.ToList();
        return v.Count == 0 || v.All(x => x is null) ? null : 10 * Math.Log10(v.Sum(x => x is { } y ? Math.Pow(10, y / 10) : 0) / v.Count);
    }
}

public sealed record BandDelta(string Name, double? Raw, double? Matched);

public sealed record AudioComparison(AudioReport A, AudioReport B, double? LufsDelta, double? TruePeakDelta, double? RmsDelta, double? WidthDelta, double? CorrelationDelta, IReadOnlyList<BandDelta> Bands, LoudnessMatch Match)
{
    public static AudioComparison Parse(JsonObject d)
    {
        var a = AudioReport.Parse((JsonObject)d["a"]!);
        var b = AudioReport.Parse((JsonObject)d["b"]!);
        var x = (JsonObject)d["delta"]!;
        var match = LoudnessMatch.From(a.Lufs, b.Lufs);
        return new(a, b, LiveGateway.D(x["lufs_delta_lu"]), LiveGateway.D(x["true_peak_delta_db"]), LiveGateway.D(x["rms_delta_db"]), LiveGateway.D(x["stereo_width_delta"]), LiveGateway.D(x["phase_correlation_delta"]),
            // LUFS yoksa sunucu RMS'e ya da sıfıra düşer; bu durumda "eşlenmiş" sütunu gösterilmez.
            [.. (x["band_deltas"] as JsonObject ?? []).Select(k => new BandDelta(k.Key, LiveGateway.D(k.Value?["raw_delta_db"]), match.Available ? LiveGateway.D(k.Value?["loudness_matched_delta_db"]) : null))], match);
    }
}

/// <summary>Yalnız yüksek olan kaynak kısılır. Kazanç dosyalara, master'a ve ham ölçümlere dokunmaz.</summary>
public sealed record LoudnessMatch(bool Available, double GainADb, double GainBDb, string Note)
{
    public static LoudnessMatch None(string note) => new(false, 0, 0, note);

    public static LoudnessMatch From(double? a, double? b)
    {
        if (a is not { } x || b is not { } y) return None(L.T("ab.matchUnavailable"));
        var diff = y - x;
        return diff > 0 ? new(true, 0, -diff, L.F("ab.matchB", diff)) : diff < 0 ? new(true, diff, 0, L.F("ab.matchA", -diff)) : new(true, 0, 0, L.T("ab.matchEqual"));
    }
}
