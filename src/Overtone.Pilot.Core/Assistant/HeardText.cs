using System.Globalization;
using System.Text;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Core.Assistant;

/// <param name="Sources">Boşsa seçili bölüm, o da yoksa açık ses; hiçbiri yoksa parça Live'da çalınıp kaydedilir.</param>
/// <param name="FromBar">Verilirse bu ölçüler Live'da yeniden çalınıp dinlenir.</param>
public sealed record ListenRequest(IReadOnlyList<string> Sources, double? Start, double? Seconds, string Question, int? FromBar = null, int? ToBar = null);

/// <param name="Id">Modelin kullandığı kısa kimlik: S1, S2.</param>
public sealed record HeardSource(string Id, AudioSource Source, ListeningClip Clip);

/// <summary>Duyulanları Pilot'un okuyacağı metne çevirir. Zamanlar dosyanın kendi saniyesine, biliniyorsa ölçüye döner.</summary>
public static class HeardText
{
    /// <summary>Dinleme modeline giden bağlam. Dosya, set ve kanal adı içermez.</summary>
    public static string Context(string question, IReadOnlyList<HeardSource> sources, bool matched)
    {
        var b = new StringBuilder();
        if (sources[0].Source.Range is { } r) b.AppendLine(Inv($"Tempo: {r.Tempo:0.##} BPM."));
        if (sources is [{ Source.Role: AudioRole.Before }, { Source.Role: AudioRole.After }]) b.AppendLine("Clip 1 is the section before a change, clip 2 is the same section after it." + (matched ? " They were brought to equal loudness." : " Their loudness was not matched, so do not take louder for better."));
        else if (sources.Any(s => s.Source.Role == AudioRole.Reference)) b.AppendLine($"Clip {sources.ToList().FindIndex(s => s.Source.Role == AudioRole.Reference) + 1} is a finished reference track by someone else, the other one is the producer's work.");
        return b.Append("Question: ").Append(question.Trim().Length > 0 ? PayloadBuilder.Clean(question.Trim()) : "How does this sound? What works, and what stands in its way?").ToString();
    }

    public static string For(Hearing h, IReadOnlyList<HeardSource> sources, string question, double beatsPerBar)
    {
        var b = new StringBuilder();
        foreach (var s in sources)
            b.AppendLine($"{s.Id} {s.Source.Role}: {PayloadBuilder.Clean(s.Source.FileName)}, dinlenen {Span(s, 0, s.Clip.Seconds, beatsPerBar)}, tek kanala indirilmiş {s.Clip.SampleRate / 1000.0:0.#} kHz kopya");
        b.AppendLine($"dinleyen model: {h.Model}. Stereo genişlik, faz, kesin seviye ve en üst tizler bu kopyadan değerlendirilemez.");
        if (question.Trim().Length > 0) b.AppendLine("soru: " + PayloadBuilder.Clean(question.Trim()));
        b.AppendLine("genel: " + PayloadBuilder.Clean(h.Overall));
        if (h.Answer.Length > 0) b.AppendLine("yanıt: " + PayloadBuilder.Clean(h.Answer));
        if (h.Comparison.Length > 0) b.AppendLine("fark: " + PayloadBuilder.Clean(h.Comparison));
        foreach (var m in h.Moments) b.AppendLine($"an {sources[m.Clip].Id} {Span(sources[m.Clip], m.Start, m.End, beatsPerBar)} [{Sure(m.Confidence)}]: {PayloadBuilder.Clean(m.What)}");
        foreach (var m in h.Mix) b.AppendLine($"miks, {PayloadBuilder.Clean(m.Topic)} [{Sure(m.Confidence)}]: {PayloadBuilder.Clean(m.What)}");
        if (h.Unsure.Count > 0) b.AppendLine("değerlendiremedi: " + PayloadBuilder.Clean(string.Join("; ", h.Unsure)));
        return b.ToString().TrimEnd();
    }

    private static string Sure(string c) => c switch { "high" => "emin", "medium" => "orta", _ => "zayıf izlenim" };

    private static string Span(HeardSource s, double from, double to, double beatsPerBar)
    {
        static string At(double x) => TimeSpan.FromSeconds(x).ToString(@"m\:ss", CultureInfo.InvariantCulture);
        var (a, z) = (s.Clip.StartSeconds + from, s.Clip.StartSeconds + to);
        var text = $"{At(a)}–{At(z)}";
        if (s.Source.Range is not { } r) return text;
        double Bar(double x) => Math.Floor((r.StartBeat + x * r.Tempo / 60) / beatsPerBar + 1e-6) + 1;
        // Aralığın bittiği vuruş bir sonraki ölçünün başıysa o ölçü sayılmaz.
        return Inv($"{text} (ölçü {Bar(a):0}–{Math.Max(Bar(a), Bar(z - 0.05)):0})");
    }

    private static string Inv(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
}
