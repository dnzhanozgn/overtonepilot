using System.Reflection;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>prompts klasöründeki, sürüm takibindeki metinler derlemeye gömülür.</summary>
public static class SystemPrompt
{
    public static string Persona { get; } = Read("pilot-system.tr.md");
    public static string Protocol { get; } = Read("pilot-protocol.tr.md");

    private static string Read(string name)
    {
        using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException(name));
        return r.ReadToEnd().ReplaceLineEndings("\n").Trim();
    }
}
