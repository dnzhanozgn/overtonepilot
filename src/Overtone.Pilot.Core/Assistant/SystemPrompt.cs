using System.Reflection;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>prompts klasöründeki, sürüm takibindeki metinler derlemeye gömülür.</summary>
public static class SystemPrompt
{
    public static string Persona { get; } = Read("pilot-system.tr.md");
    public static string Protocol { get; } = Read("pilot-protocol.tr.md");

    /// <summary>Temel uzmanlık dosyalarının tamamı ve niş el kitaplarının listesi. Önbellekte durur; model bunları açmak için ayrı bir tur harcamaz.</summary>
    public static string Expertise { get; } = "Uzmanlık dosyaların:\n\n" + string.Join("\n\n", Knowledge.Skills.All.Select(s => $"[{s.Name}] {s.When}\n{s.Text}"))
        + "\n\nEl kitapların (metnini open_guides ile açarsın):\n" + string.Join("\n", Knowledge.Skills.Guides.Select(g => $"- {g.Name}: {g.When}"));

    internal static string Read(string name)
    {
        using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException(name));
        return r.ReadToEnd().ReplaceLineEndings("\n").Trim();
    }
}
