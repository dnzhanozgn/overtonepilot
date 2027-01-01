using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Infrastructure;

namespace Overtone.Pilot.Core.Knowledge;

/// <summary>
/// Soruyu arama terimlerine çevirir. Kitapların çoğu İngilizce olduğu için Türkçe stüdyo sözcükleri İngilizce karşılıklarıyla,
/// İngilizce terimler de kitaplarda geçen diğer adlarıyla birlikte aranır.
/// </summary>
internal static partial class QueryTerms
{
    /// <summary>Her öge bir kavramdır; içindeki FTS5 ifadelerinden biri yeterlidir.</summary>
    public static IReadOnlyList<string> Of(string query)
    {
        var words = Word().Matches(TextFold.Fold(query)).Select(m => m.Value).Where(w => w.Length > 1 && !Stop.Contains(w) && !Idle(w)).Distinct().Take(14).ToList();
        return [.. words.Select(w => "(" + string.Join(" OR ", Forms(w).Distinct()) + ")").Distinct()];
    }

    // Konu bildirmeyen istek sözleri. "Projenin" kökü "projector" ile de eşleşir.
    private static bool Idle(string w) => w is "project" or "projects" || w.StartsWith("proje", StringComparison.Ordinal) && !w.StartsWith("projec", StringComparison.Ordinal) || w.StartsWith("degerlendir", StringComparison.Ordinal) || w.StartsWith("incele", StringComparison.Ordinal);

    private static IEnumerable<string> Forms(string w)
    {
        yield return $"\"{w}\"";
        if (w.Length > 3) yield return $"\"{(w.Length > 7 ? w[..^3] : w)}\"*";
        // Türkçede sondaki k yumuşar: kuyruk, kuyruğu.
        if (w.Length > 4 && w[^1] == 'k') yield return $"\"{w[..^1]}\"*";
        foreach (var (key, english) in Turkish)
            if (w.StartsWith(key, StringComparison.Ordinal)) { foreach (var e in english) yield return $"\"{e}\""; break; }
        foreach (var set in Same)
            if (set.Contains(w)) foreach (var e in set) if (e != w) yield return $"\"{e}\"";
    }

    private static readonly string[][] Same =
    [
        ["kick", "bass drum"], ["eq", "equalizer", "equalization", "equaliser", "equalisation"], ["compressor", "compression", "compressing"], ["sidechain", "side chain", "ducking"],
        ["loudness", "lufs"], ["reverb", "reverberation"], ["limiter", "limiting"], ["vocal", "vocals", "voice", "singer"], ["stereo", "panning", "width"], ["width", "widening", "stereo"],
        ["sibilance", "de essing", "de esser"], ["deesser", "de esser", "de essing", "sibilance"], ["harsh", "harshness"], ["mud", "muddy", "muddiness"], ["muddy", "mud", "muddiness"], ["punch", "punchy", "transient"],
        ["saturation", "distortion", "harmonics"], ["headroom", "true peak"], ["reference", "referencing"], ["lowend", "low end", "low frequency", "bass"], ["glue", "bus compression", "buss compression"], ["monitoring", "monitors", "loudspeakers"],
        ["delay", "echo"], ["mono", "mono compatibility"], ["arrangement", "arranging"], ["chorus", "refrain"], ["mastering", "premaster"], ["dither", "dithering"], ["hat", "hats", "cymbals"],
    ];

    // Uzun kök önce gelir: "bastir" sıkıştırma değil, "basinc" bas değil.
    private static readonly (string, string[])[] Turkish =
    [
        ("sikistir", ["compression", "compressor"]), ("kompres", ["compression", "compressor"]), ("ekolayz", ["equalization", "equalizer", "eq"]), ("vokal", ["vocal", "vocals"]), ("davul", ["drums", "drum"]), ("trampet", ["snare"]),
        ("zil", ["cymbals"]), ("gitar", ["guitar"]), ("piyano", ["piano"]), ("bas", ["bass"]), ("tiz", ["treble", "high frequency"]), ("yanki", ["reverb", "echo"]), ("gecikme", ["delay"]), ("derinlik", ["depth"]), ("genislik", ["width", "stereo"]), ("genislet", ["widening", "stereo"]),
        ("alan", ["space", "ambience"]), ("mekan", ["room", "space"]), ("oda", ["room", "acoustics"]), ("akustik", ["acoustic", "acoustics"]), ("maskele", ["masking"]), ("denge", ["balance"]), ("seviye", ["level", "levels"]), ("yukseklik", ["loudness"]), ("yuksek", ["loud", "loudness"]), ("gurluk", ["loudness"]),
        ("dinamik", ["dynamics", "dynamic range"]), ("tepe", ["peak"]), ("nakarat", ["chorus"]), ("duzenle", ["arrangement"]), ("aranj", ["arrangement"]), ("gecis", ["transition", "transitions"]), ("bulanik", ["muddy", "mud"]), ("camur", ["muddy", "mud"]), ("sert", ["harsh", "harshness"]), ("keskin", ["harsh", "sibilance"]),
        ("sibilans", ["sibilance", "de essing"]), ("doyum", ["saturation"]), ("doyur", ["saturation"]), ("bozul", ["distortion"]), ("faz", ["phase"]), ("referans", ["reference"]), ("kulaklik", ["headphones"]), ("hoparlor", ["loudspeakers", "monitors"]), ("mikrofon", ["microphone"]), ("kayit", ["recording"]),
        ("frekans", ["frequency", "frequencies"]), ("rezonans", ["resonance"]), ("perde", ["pitch"]), ("armoni", ["harmony", "harmonics"]), ("akor", ["chord", "chords"]), ("ritim", ["rhythm", "groove"]), ("ayir", ["separation"]), ("yayin", ["streaming", "distribution"]), ("sinirla", ["limiting", "limiter"]), ("katman", ["layer", "layers"]),
        ("paralel", ["parallel"]), ("panla", ["panning"]), ("savas", ["war"]), ("vurus", ["punch", "transient", "beat"]), ("filtre", ["filter"]), ("tarak", ["comb"]), ("zincir", ["chain"]), ("sira", ["order"]), ("grup", ["group", "subgroup", "bus"]), ("katsay", ["coefficients"]),
        ("miks", ["mix", "mixing"]), ("mix", ["mix", "mixing"]), ("master", ["mastering", "master"]), ("compressor", ["compressor", "compression"]), ("reverb", ["reverb", "reverberation"]), ("kick", ["kick", "bass drum"]), ("kulak", ["ear", "hearing"]), ("etki", ["effect"]), ("ses", ["sound", "audio"]), ("parca", ["song", "track"]), ("sarki", ["song"]), ("sure", ["time"]), ("hedef", ["target"]), ("karsilastir", ["compare", "comparison"]), ("isle", ["processing"]), ("uyum", ["compatibility"]),
        ("bogu", ["masking", "muddy", "clash"]), ("cakis", ["masking", "clash", "conflict"]), ("ugul", ["boomy", "resonance"]), ("cinla", ["ringing", "resonance"]), ("pompa", ["pumping"]), ("kirp", ["clipping"]), ("sicak", ["warm", "warmth"]), ("parlak", ["bright", "brightness"]), ("zayif", ["weak", "thin"]), ("dolgun", ["full", "fullness"]),
        ("duyar", ["sensitivity", "hearing"]), ("dinle", ["listening", "monitoring"]), ("telefon", ["phone", "small speakers"]), ("geciren", ["pass", "pass filter"]), ("alcak", ["low"]), ("genis", ["wide", "width"]),
    ];

    private static readonly HashSet<string> Stop =
    [
        "icin", "ile", "bir", "daha", "gibi", "nasil", "olan", "biraz", "once", "sonra", "kadar", "bu", "su", "ve", "ya", "da", "de", "mi", "mu", "ne", "cok", "var", "yok", "olsun", "bana", "ben", "sen", "neden", "niye", "sey", "bunu", "hangi",
        "the", "and", "for", "with", "how", "what", "why", "when", "should", "do", "does", "is", "are", "was", "be", "to", "of", "in", "on", "it", "its", "my", "me", "you", "your", "can", "an", "or", "at", "as", "by", "from", "this", "that", "these", "too", "so", "much", "more", "not", "get", "make", "into", "between", "use", "using", "best", "way",
    ];

    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();
}
