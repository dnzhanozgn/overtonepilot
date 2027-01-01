using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Tests;

/// <summary>Kurulumun metinleri uygulamanın her dilinde eksiksiz olmalı. Kurulumun kendisini installer\\test.ps1 dener.</summary>
[Trait("Kategori", "Adaptor")]
public sealed partial class InstallerTests
{
    public static TheoryData<string> Codes => new(L.Languages.Select(l => l.Code));
    [GeneratedRegex(@"\{\d+\}")] private static partial Regex Holes();

    private static Dictionary<string, Dictionary<string, string>> Read()
    {
        var all = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string>? now = null;
        foreach (var l in File.ReadAllLines(Path.Combine(FakeLive.SourceDir(), "..", "..", "installer", "strings.txt")))
            if (l.StartsWith('[')) all[l.Trim('[', ']')] = now = [];
            else if (l.Split('=', 2) is [var k, var v]) now!.Add(k, v);
        return all;
    }

    [Theory, MemberData(nameof(Codes))]
    public void Kurulum_metinleri_her_dilde_tam(string code)
    {
        var all = Read();
        Assert.Equal(L.Languages.Count, all.Count);
        var (en, mine) = (all["en"], all[code]);
        Assert.Equal(en.Keys, mine.Keys);
        Assert.All(mine, x => Assert.False(string.IsNullOrWhiteSpace(x.Value), x.Key));
        Assert.All(mine, x => Assert.Equal(Holes().Count(en[x.Key]), Holes().Count(x.Value)));
        // Aynı adın iki kez yazıldığı dil dosyası da burada yakalanır: JsonNode onu okumaz.
        // Kurulum bitince anılan menü, uygulamadaki adıyla aynı olmalı.
        var strings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(FakeLive.SourceDir(), "..", "..", "src", "Overtone.Pilot.Core", "Localization", $"strings.{code}.json")))!;
        Assert.Contains((string)strings["links.title"]!, mine["doneBody"], StringComparison.OrdinalIgnoreCase);
    }
}
