using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Infrastructure;

namespace Overtone.Pilot.Core.Localization;

/// <summary>
/// Uygulamanın modele sormadan anladığı sözler: dur, geri al, projeye dokunma ve benzeri. Dil dosyasındaki cmd.* satırlarında, | ile ayrılmış durur.
/// Kullanıcı arayüzden başka bir dilde yazabildiği için arayüz dilinin yanında İngilizce ve Türkçe de her zaman denenir.
/// </summary>
public static class Phrases
{
    private static readonly ConcurrentDictionary<(string, string), Regex> Cache = new();

    /// <summary>İletinin içinde geçiyor mu? Sözcük başından eşleşir; ekler serbesttir.</summary>
    public static bool Has(string key, string message) => Any(key, false, TextFold.Fold(message));

    /// <summary>İletinin tamamı bu sözden mi ibaret?</summary>
    public static bool Is(string key, string message) => Any(key, true, TextFold.Fold(message).Trim(' ', '.', '!', '。', '！', '¡'));

    private static bool Any(string key, bool whole, string folded) =>
        new[] { L.Language, "en", "tr" }.Distinct().Any(l => Cache.GetOrAdd((l, key + whole), _ => Build(l, key, whole)).IsMatch(folded));

    private static Regex Build(string language, string key, bool whole)
    {
        var words = (L.All(language) is { } all && all.TryGetValue(key, out var v) ? v : "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(TextFold.Fold).ToList();
        if (words.Count == 0) return new("(?!)");
        // Çince, Japonca ve Korecede sözcükler boşlukla ayrılmaz.
        var alternatives = string.Join("|", words.Select(w => (whole || w[0] >= '\u3000' ? "" : @"(?<![\p{L}\p{N}])") + Regex.Escape(w)));
        return new(whole ? $"^(?:{alternatives})$" : alternatives, RegexOptions.CultureInvariant);
    }
}
