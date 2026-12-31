using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>Buluta gidecek metni üretir. Ham ses, dosya yolu ve tam belge bu metne hiç girmez.</summary>
public static partial class PayloadBuilder
{
    public static CloudPayload Build(TurnInput t)
    {
        var parts = new List<PayloadPart>();
        var goal = new StringBuilder().Append("hedef: ").AppendLine(Or(t.Goal));
        foreach (var c in t.Constraints) goal.Append("kısıt: ").AppendLine(Clean(c));
        foreach (var p in t.Preferences) goal.Append("proje tercihi: ").AppendLine(Clean(p));
        parts.Add(new("hedef", goal.ToString().TrimEnd()));
        parts.Add(new("izinler", $"yazma: {(t.Mode == PilotMode.Plan && t.Session is not null ? "öneri hazırlanabilir, uygulama kullanıcı onayına bağlı" : "kapalı")}\nkayıt: yalnız kullanıcı başlatır\nkilitli kanallar: {Or(string.Join(", ", t.LockedTrackIds.Select(ShortId)))}"));
        parts.Add(new("proje_verisi", Project(t)));
        parts.Add(new("olcumler", Measurements(t)));
        if (t.LastResults.Count > 0) parts.Add(new("son_islem", string.Join("\n", t.LastResults.Select(Clean))));
        if (t.Passages.Count > 0) parts.Add(new("kaynak_alintilari", string.Join("\n\n", t.Passages.Select(p => $"[{p.SourceId}] {Clean(p.Citation)}\n{Clean(p.Text)}"))));
        if (t.Screen is { } s) parts.Add(new("ekran", $"tek kare: {Clean(s.WindowTitle)}, {s.Width}x{s.Height} piksel, görüntü ekte"));
        parts.Add(new("kullanici_mesaji", Clean(t.Message)));
        return new(parts, t.Screen);
    }

    /// <summary>Kanal kimliğinin oturum kısmı modele gerekmez; kısa kimlik yeterlidir.</summary>
    public static string ShortId(string id) => "t" + id[(id.LastIndexOf(':') + 1)..];
    public static string? FullId(string shortId, Snapshot s) => s.Tracks.FirstOrDefault(t => ShortId(t.Id) == shortId || t.Id == shortId)?.Id;

    private static string Project(TurnInput t)
    {
        if (t.Session is not { } s || t.Snapshot is not { } n) return "Live bağlı değil, oturum verisi yok.";
        var b = new StringBuilder();
        b.AppendLine(Inv($"set: {Clean(s.SetName ?? "adsız")} | Live {s.LiveVersion} | {s.Tempo:0.##} BPM | {s.Numerator}/{s.Denominator}"));
        b.AppendLine(Inv($"arrangement loop: {(s.LoopEnabled ? "açık" : "kapalı")}, ölçü {BarMath.Describe(s.LoopStart, s.LoopStart + s.LoopLength, s.BeatsPerBar)}"));
        b.AppendLine("seçili bölüm: " + (t.Section is { } x ? Inv($"{Clean(x.Label)} (vuruş {x.StartBeat:0.##}–{x.EndBeat:0.##})") : "yok"));
        if (s.Locators.Count > 0) b.AppendLine("locator: " + string.Join(", ", s.Locators.Select(l => Inv($"{Clean(l.Name)}@ölçü {BarMath.BeatToBar(l.Time, s.BeatsPerBar):0.##}"))));
        b.AppendLine("kanallar (kimlik | sıra | ad | tür | ham fader, yuvarlanmış | durum | cihazlar):");
        foreach (var k in n.Tracks)
        {
            var flags = new List<string>();
            if (k.Muted) flags.Add("mute");
            if (k.Soloed) flags.Add("solo");
            if (k.Armed) flags.Add("kayıt kolu açık");
            if (t.LockedTrackIds.Contains(k.Id)) flags.Add("KİLİTLİ");
            if (t.SelectedTrackIds.Contains(k.Id)) flags.Add("seçili");
            if (n.IsDuplicate(k)) flags.Add("yinelenen ad");
            b.AppendLine(Inv($"{ShortId(k.Id)} | {k.Index + 1} | {Clean(k.Name)} | {k.Type} | {(k.RoundedVolume is { } v ? v.ToString("0.###", CultureInfo.InvariantCulture) : "?")} | {Or(string.Join(", ", flags))} | {Or(string.Join(", ", k.Devices.Select(Clean)))}"));
        }
        b.Append("return: ").AppendLine(Or(string.Join(", ", n.Returns.Select(Clean))));
        b.Append("master cihazları: ").Append(Or(string.Join(", ", s.MasterDevices.Select(Clean))));
        return b.ToString();
    }

    private static string Measurements(TurnInput t)
    {
        if (t.Measurements.Count == 0) return "Ses ölçümü yok. Ses hakkında ölçüme dayalı iddia kurma.";
        var b = new StringBuilder();
        foreach (var (src, r) in t.Measurements)
        {
            b.AppendLine(Inv($"{src.Role}: {Clean(src.FileName)} | aralık {r.StartSeconds:0.0}–{r.StartSeconds + r.AnalyzedSeconds:0.0} sn / {(r.FileSeconds is { } f ? f.ToString("0.0", CultureInfo.InvariantCulture) : "?")} sn | {(r.Partial ? "kısmi ölçüm" : "tüm dosya")}"));
            b.AppendLine($"  LUFS({(r.Partial ? "yalnız bu aralık" : "entegre")}) {N(r.Lufs)}, true peak {N(r.TruePeak)} dBTP, RMS {N(r.Rms)} dBFS, crest {N(r.Crest)} dB, korelasyon {N(r.Correlation)}, genişlik {N(r.Width)}");
            b.AppendLine("  bant dBFS: " + string.Join(", ", r.Bands.Select(x => $"{x.Name} {N(x.Dbfs)}")));
        }
        if (t.Comparison is { } c)
        {
            b.AppendLine($"A/B ham fark (B−A): LUFS {N(c.LufsDelta)}, true peak {N(c.TruePeakDelta)}, RMS {N(c.RmsDelta)}");
            b.AppendLine(c.Match.Available ? "A/B yükseklik eşlenmiş bant farkı: " + string.Join(", ", c.Bands.Select(x => $"{x.Name} {N(x.Matched)}")) : "A/B yükseklik eşlemesi yapılamadı.");
        }
        return b.ToString().TrimEnd();
    }

    [GeneratedRegex(@"(?:[A-Za-z]:[\\/]|\\\\)[^\r\n""<>|]*[\\/]([^\\/\r\n""<>|]+)")] private static partial Regex WindowsPath();

    /// <summary>Tam yolları dosya adına indirir ve bölüm etiketlerini taklit eden metni etkisizleştirir.</summary>
    public static string Clean(string s) => WindowsPath().Replace(s, "$1").Replace("<", "‹").Replace(">", "›");
    private static string Inv(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
    private static string N(double? v) => v is { } x ? x.ToString("0.##", CultureInfo.InvariantCulture) : "ölçülemedi";
    private static string Or(string s) => s.Length == 0 ? "yok" : Clean(s);
}
