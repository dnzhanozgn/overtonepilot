using System.Reflection;

namespace Overtone.Pilot.Core.Knowledge;

/// <summary>Bir iş türünün nasıl yapılacağını anlatan uzmanlık dosyası. skills ve handbook klasörlerindedir, derlemeye gömülür.</summary>
public sealed record Skill(string Name, string When, string Text);

public static class Skills
{
    /// <summary>Her konuşmada hazır duran temel dosyalar.</summary>
    public static IReadOnlyList<Skill> All { get; } = Load("skill.");

    /// <summary>Niş konular. Talimatta yalnız adları ve konuları durur, metni model isteyince açılır; böylece her yanıt bunların yükünü taşımaz.</summary>
    public static IReadOnlyList<Skill> Guides { get; } = Load("guide.");

    private const int MostOpen = 4;

    public static string Open(IReadOnlyList<string> names)
    {
        var found = names.Select(n => n.Trim()).Distinct().Take(MostOpen).Select(n => (Name: n, Guide: Guides.FirstOrDefault(g => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))).ToList();
        return string.Join("\n\n", found.Select(x => x.Guide is { } g ? $"[{g.Name}]\n{g.Text}" : $"[{x.Name}] adında el kitabı yok."))
            + (found.Count == 0 ? "El kitabı adı ver: " + string.Join(", ", Guides.Select(g => g.Name)) : "");
    }

    private static IReadOnlyList<Skill> Load(string prefix) =>
        [.. Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(n => Read(n, prefix.Length))];

    private static Skill Read(string resource, int prefix)
    {
        using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)!);
        var parts = r.ReadToEnd().ReplaceLineEndings("\n").Split("---\n", 3);
        var when = parts[1].Split('\n').First(x => x.StartsWith("when:", StringComparison.Ordinal))[5..].Trim();
        return new(resource[prefix..^3], when, parts[2].Trim());
    }
}
