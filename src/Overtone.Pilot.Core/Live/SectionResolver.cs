using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Infrastructure;

namespace Overtone.Pilot.Core.Live;

public enum SectionMatch { NotMentioned, Resolved, Ambiguous }

public sealed record SectionResolution(SectionMatch Match, Section? Section, string? Mentioned, IReadOnlyList<Section> Candidates);

/// <summary>Bölüm adını yalnız setteki locator'larla eşler. Karşılığı yoksa tahmin etmez, seçim ister.</summary>
public static class SectionResolver
{
    private static readonly string[][] Families = new string[][]
    {
        ["nakarat", "chorus", "refrain", "refrao", "estribillo", "ritornello", "припев", "サビ", "후렴", "副歌", "hook", "drop"], ["verse", "kita", "dortluk", "strophe", "couplet", "estrofa", "strofa", "куплет", "aメロ", "벌스", "主歌"],
        ["bridge", "kopru", "puente", "ブリッジ", "브릿지", "桥段"], ["intro", "интро", "イントロ", "인트로", "前奏"], ["outro", "аутро", "アウトロ", "아웃트로", "尾奏"], ["breakdown", "break"],
        ["pre-chorus", "prechorus", "pre chorus", "on nakarat", "vorrefrain", "pre-refrain", "pre-refrao", "предприпев", "bメロ", "프리코러스", "预副歌"], ["buildup", "build-up", "build"],
    }.Select(f => f.Select(TextFold.Fold).ToArray()).ToArray();
    // Gündelik İngilizcede başka anlamı olan adlar ("build a chain", "drop the volume") ancak bir bölüm gibi kullanılınca sayılır.
    private static readonly HashSet<string> Everyday = ["hook", "drop", "bridge", "break", "build"];
    private static readonly string[][] Ordinals = [["birinci", "ilk", "first", "1st", "1"], ["ikinci", "second", "2nd", "2"], ["ucuncu", "third", "3rd", "3"], ["dorduncu", "fourth", "4th", "4"]];

    // Ad bir sözcüğün başından başlamalı, ardından yalnız çekim eki gelmelidir: "kıtada" bölümdür, "kitaplardan", "reverse" ve "introduce" değildir.
    private const string Suffix = @"(?:['’]\p{L}+|e?s|en|(?:l[ae]r)?(?:[iu]m[iu]z|[iu]n[iu]z|[iu]m|[iu]n|s?[iu])?(?:n?[dt][ae]n?|n?[iu]n|[yn]?[iuae]|y?l[ae])?(?:ki)?(?:[dt][iu]r)?|[а-я]{1,3})?(?!\p{L})";
    // Bölüm adıyla aynı yazılan başka şeyler: chorus efekti, dörtlük nota, Portekizcedeki "outro" (başka).
    private static readonly Regex Other = new(@"(?<!\p{L})(?:(?:add|adding|put|insert|use|using|a|an|some|light|subtle|stereo|bir|biraz|hafif)\s+chorus(?!\p{L})(?!\s+(?:section|part|bolum))|chorus[\s-]*(?:ensemble|effect|efekt\p{L}*|pedal\p{L}*|plugin\p{L}*|device|ekle\p{L}*|koy\p{L}*)|dortluk\s+not\p{L}*|(?:um|o|do|no|ao|de|e|ou|para)\s+outro)(?!\p{L})", RegexOptions.CultureInvariant);

    private static bool Word(string text, string word) => word.Any(c => c >= '\u3000')
        ? text.Contains(word, StringComparison.Ordinal)
        : Regex.IsMatch(text, @"(?<!\p{L})" + Regex.Escape(word) + Suffix, RegexOptions.CultureInvariant);

    private static bool Says(string text, string word) => Everyday.Contains(word)
        ? Regex.IsMatch(text, $@"\b(the|this|that|each|every|first|second|third|last|main|final|ikinci|birinci|ilk|son|bu|\d(st|nd|rd|th)?\.?)\s+{word}\b|\b{word}['’]\w|\b{word}\s+(section|part|bolum\w*)")
        : Word(text, word);

    /// <summary>"ikinci verse", "2. verse", "second verse" ve "verse 2"; sıra sözcüğü bölüm adının yanında durmalıdır.</summary>
    private static int Ordinal(string text, string word) => Array.FindIndex(Ordinals, o => o.Any(k => Regex.IsMatch(text, $@"(?<!\w){k}\.?\s+{Regex.Escape(word)}|{Regex.Escape(word)}\s+{k}(?!\w)")));

    public static IReadOnlyList<Section> FromLocators(SessionInfo s)
    {
        var l = s.Locators.OrderBy(x => x.Time).ToList();
        return [.. l.Select((x, i) => new Section(x.Name, x.Time, i + 1 < l.Count ? l[i + 1].Time : s.SongLength, SectionSource.Locator)).Where(x => x.Length > 0)];
    }

    public static SectionResolution Resolve(string message, SessionInfo session)
    {
        var text = Other.Replace(TextFold.Fold(message), " ");
        // Özgül ad önce: "ön nakarat" isteği "nakarat" ile eşleşmesin.
        var family = Families.OrderByDescending(f => f.Max(k => Says(text, k) ? k.Length : 0)).First();
        var word = family.Where(k => Says(text, k)).MaxBy(k => k.Length);
        if (word is null) return new(SectionMatch.NotMentioned, null, null, []);
        var hits = FromLocators(session).Where(x => Belongs(TextFold.Fold(x.Label), family)).ToList();
        var ordinal = Ordinal(text, word);
        if (ordinal >= 0 && ordinal < hits.Count) return new(SectionMatch.Resolved, hits[ordinal], word, hits);
        return hits.Count == 1 && ordinal < 0
            ? new(SectionMatch.Resolved, hits[0], word, hits)
            : new(SectionMatch.Ambiguous, null, word, hits);
    }

    private static bool Belongs(string label, string[] family) =>
        Families.OrderByDescending(f => f.Max(k => Word(label, k) ? k.Length : 0)).First() == family && family.Any(k => Word(label, k));
}
