using System.Text.RegularExpressions;

namespace Overtone.Pilot.Core.Infrastructure;

/// <summary>Küçük dosya günlüğü. Anahtar biçimindeki her metni yazmadan önce maskeler.</summary>
public sealed partial class PilotLog(string? path)
{
    private readonly Lock _gate = new();

    [GeneratedRegex(@"sk-ant-[A-Za-z0-9_\-]+")]
    private static partial Regex KeyPattern();

    public static string Redact(string text) => KeyPattern().Replace(text, "sk-ant-***");

    public void Write(string message)
    {
        if (path is null) return;
        try
        {
            lock (_gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {Redact(message)}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
