using Overtone.Pilot.Core.Infrastructure;

namespace Overtone.Pilot.Core.Live;

public enum SectionMatch { NotMentioned, Resolved, Ambiguous }

public sealed record SectionResolution(SectionMatch Match, Section? Section, string? Mentioned, IReadOnlyList<Section> Candidates);

/// <summary>Bölüm adını yalnız setteki locator'larla eşler. Karşılığı yoksa tahmin etmez, seçim ister.</summary>
public static class SectionResolver
{
    private static readonly string[][] Families =
    [
        ["nakarat", "chorus", "hook", "drop"], ["verse", "kita", "dortluk"], ["bridge", "kopru"], ["intro"],
        ["outro"], ["breakdown", "break"], ["pre-chorus", "prechorus", "on nakarat"], ["buildup", "build"],
    ];
    private static readonly string[][] Ordinals = [["birinci", "1. "], ["ikinci", "2. "], ["ucuncu", "3. "], ["dorduncu", "4. "]];

    public static IReadOnlyList<Section> FromLocators(SessionInfo s)
    {
        var l = s.Locators.OrderBy(x => x.Time).ToList();
        return [.. l.Select((x, i) => new Section(x.Name, x.Time, i + 1 < l.Count ? l[i + 1].Time : s.SongLength, SectionSource.Locator)).Where(x => x.Length > 0)];
    }

    public static SectionResolution Resolve(string message, SessionInfo session)
    {
        var text = TextFold.Fold(message);
        // Özgül ad önce: "ön nakarat" isteği "nakarat" ile eşleşmesin.
        var family = Families.OrderByDescending(f => f.Max(k => text.Contains(k) ? k.Length : 0)).First();
        var word = family.FirstOrDefault(text.Contains);
        if (word is null) return new(SectionMatch.NotMentioned, null, null, []);
        var hits = FromLocators(session).Where(x => Belongs(TextFold.Fold(x.Label), family)).ToList();
        var ordinal = Array.FindIndex(Ordinals, o => o.Any(k => text.Contains(k)));
        if (ordinal >= 0 && ordinal < hits.Count) return new(SectionMatch.Resolved, hits[ordinal], word, hits);
        return hits.Count == 1 && ordinal < 0
            ? new(SectionMatch.Resolved, hits[0], word, hits)
            : new(SectionMatch.Ambiguous, null, word, hits);
    }

    private static bool Belongs(string label, string[] family) =>
        Families.OrderByDescending(f => f.Max(k => label.Contains(k) ? k.Length : 0)).First() == family && family.Any(label.Contains);
}
