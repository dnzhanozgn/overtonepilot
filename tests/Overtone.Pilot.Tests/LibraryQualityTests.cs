using System.Diagnostics;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

/// <summary>
/// Gerçek kitaplık üzerinde aramanın doğru yeri bulup bulmadığını ölçer. OVERTONE_BOOKS, books.json bulunan klasörü göstermelidir; yoksa atlanır.
/// Bir soru, ilk beş pasajdan biri istenen bütün kavramları bir arada anlatıyorsa bulunmuş sayılır.
/// </summary>
[Trait("Kategori", "Kitaplik")]
public sealed class LibraryQualityTests(ITestOutputHelper output)
{
    private static readonly (string Query, string Turkish, string[] Needs)[] Questions =
    [
        ("kick and bass masking sidechain", "kick ile bas birbirini boğuyor", ["kick|bass drum", @"\bbass\b", "mask|side-?chain|separat|clash|conflict|duck"]),
        ("vocal compression ratio attack release", "vokali nasıl sıkıştırmalıyım", ["vocal|voice", "compress", "attack|release|ratio|gain reduction"]),
        ("parallel compression drums", "davullara paralel kompresyon", ["parallel", "compress", "drum"]),
        ("reverb pre-delay depth in the mix", "derinlik için yankı nasıl ayarlanır", ["reverb", "depth|distan|front|back|pre-?delay"]),
        ("how much headroom before mastering", "mastering öncesi ne kadar headroom bırakmalı", ["headroom|peak", "master"]),
        ("streaming loudness target LUFS true peak", "yayın için loudness hedefi", ["LUFS|LKFS|loudness", "stream|spotify|apple|distribut"]),
        ("true peak limiter intersample peaks", "true peak limiter ayarı", ["true.?peak|inter-?sample", "limit|clip|overload|overs"]),
        ("dither when reducing bit depth", "bit derinliği düşerken dither", ["dither", "bit"]),
        ("mono compatibility phase cancellation", "mono uyumluluğu ve faz", ["mono", "phase|cancel"]),
        ("haas effect stereo width delay", "haas etkisiyle stereo genişlik", ["haas|precedence", "delay|stereo|direction|locali[sz]"]),
        ("equal loudness contours monitoring level", "dinleme seviyesi ve kulağın duyarlılığı", ["equal.loudness|fletcher", "level|SPL|loud"]),
        ("room modes low frequency monitoring", "odadaki bas sorunları", ["room", "mode|standing|bass|low.freq"]),
        ("sibilance de-esser vocal", "sibilans nasıl azaltılır", ["de-?ess|sibilan"]),
        ("bus compression glue mix", "miks bus kompresörü yapıştırma", ["compress", "bus|glue|mix as a whole|whole mix"]),
        ("snare drum microphone placement", "trampet mikrofon yerleşimi", ["snare", "mic"]),
        ("acoustic guitar microphone position", "akustik gitar mikrofonu nereye", ["guitar", "mic"]),
        ("reference track mixing level matched", "referans parça ile karşılaştırma", ["reference", "track|mix|level"]),
        ("panning instruments in the stereo field", "enstrümanları panlama", ["pan", "stereo|left|centre|center"]),
        ("loudness war dynamic range", "loudness savaşı ve dinamik", ["loudness war|loudness race|hypercompress|over-?compress", "dynamic"]),
        ("1176 all buttons mode distortion", "1176 all buttons", ["1176", "all.buttons?|four|british"]),
        ("attack time transient punch", "attack süresi ve vuruş", ["attack", "transient|punch"]),
        ("gain staging levels between plugins", "gain staging nasıl yapılır", ["gain", "stag|level|plug-?in|headroom"]),
        ("loudness range LRA", "loudness range nedir", ["loudness range|LRA"]),
        ("subtractive equalization muddy low mids", "miks bulanık çamurlu", ["mud|low.?mid|boom", "EQ|equali|Hz|frequen"]),
        ("high pass filter instruments mix", "yüksek geçiren filtre", ["high.?pass|low.?cut", "filter|EQ"]),
        ("comb filtering delay phase", "tarak filtre", ["comb", "delay|phase|notch|filter"]),
        ("song sections verse chorus energy form", "nakarat neden büyümüyor", ["chorus", "verse|energy|section|build"]),
        ("transition into chorus buildup", "nakarata geçiş", ["chorus|drop", "transition|build|pre-?chorus|riser|fill"]),
        ("double tracking vocals", "vokal katmanlama double", ["doubl", "vocal|voice|track"]),
        ("mastering chain order equalizer compressor limiter", "mastering zinciri sırası", ["master", "compress|limit", "EQ|equali"]),
        ("mid side processing", "mid side işleme", ["mid.?(and|/|-)?.?side|M/?S\\b"]),
        ("critical bands masking frequency", "maskeleme ve kritik bantlar", ["mask", "critical band|frequen"]),
        ("noise gate threshold drums", "noise gate davul", ["gate", "threshold|drum"]),
        ("saturation harmonic distortion warmth", "saturation ile sıcaklık", ["saturat|distort", "harmonic|warm"]),
        ("aliasing nonlinear processing oversampling", "aliasing nedir", ["alias", "sampl|nyquist|frequen"]),
        ("subgroups in mixing", "grup kanalları ile miks", ["sub-?group|bus", "mix"]),
        ("biquad peaking EQ coefficients", "peaking eq katsayıları", ["peaking", "coefficient|gain|filter"]),
        ("vocoder", "vocoder nasıl çalışır", ["vocoder"]),
        ("swing and groove rhythm", "groove ve swing", ["swing|groove", "rhythm|beat|eighth"]),
        ("AAC encoding clipping mastering", "aac kodlamada clipping", ["AAC|lossy|codec", "clip|peak|encod"]),
    ];

    [Fact]
    public async Task Kitaplik_dogru_yeri_bulur()
    {
        if (Environment.GetEnvironmentVariable("OVERTONE_BOOKS") is not { Length: > 0 } folder) return;
        using var d = new TempDir();
        using var l = new Library(d.File("yeni.db"));
        var clock = Stopwatch.StartNew();
        await l.SyncBooksAsync(folder, null, default);
        output.WriteLine($"{l.Documents().Count} belge, {l.Documents().Sum(x => x.Passages)} pasaj, {clock.Elapsed.TotalSeconds:0} sn");
        foreach (var x in l.Documents()) output.WriteLine($"  {x.Passages,5} {x.Title}");
        clock.Restart();
        var (en, enMiss) = Score(q => l.Search(q, 5).Select(p => $"{p.Heading} {p.Text}"), q => q.Query);
        var (tr, trMiss) = Score(q => l.Search(q, 5).Select(p => $"{p.Heading} {p.Text}"), q => q.Turkish);
        output.WriteLine($"YENI  İngilizce {en}/{Questions.Length}, Türkçe {tr}/{Questions.Length}, arama başına {clock.ElapsedMilliseconds / (2.0 * Questions.Length):0} ms");
        output.WriteLine("  bulunamayan EN: " + string.Join(" | ", enMiss));
        output.WriteLine("  bulunamayan TR: " + string.Join(" | ", trMiss));
        Assert.True(en >= Questions.Length * 0.85, $"{en}");
        Assert.True(tr >= Questions.Length * 0.6, $"{tr}");
    }


    private static (int, List<string>) Score(Func<string, IEnumerable<string>> search, Func<(string Query, string Turkish, string[] Needs), string> pick)
    {
        var miss = Questions.Where(q => !search(pick(q)).Any(t => q.Needs.All(n => Regex.IsMatch(t, n, RegexOptions.IgnoreCase)))).Select(pick).ToList();
        var hits = Questions.Sum(q => search(pick(q)).Count(t => q.Needs.All(n => Regex.IsMatch(t, n, RegexOptions.IgnoreCase))));
        miss.Insert(0, $"[ilk beşte isabetli pasaj {hits}/{Questions.Length * 5}]");
        return (Questions.Length + 1 - miss.Count, miss);
    }
}
