using System.Text.RegularExpressions;

namespace Overtone.Pilot.Core.Live;

public sealed record RemoteScriptInfo(string Path, bool Found, string? Version, int? Protocol);

/// <summary>Kurulu entegrasyonu yalnız okuyarak denetler.</summary>
public static partial class LiveInstallation
{
    public const string ExpectedVersion = "2.0.1";
    public const int ExpectedProtocol = 2;

    public static string DefaultServerPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ableton-mcp", "venv", "Scripts", "mcp-server-ableton-live.exe");

    public static string? FindServer(string? configured) => new[] { DefaultServerPath, configured }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

    /// <param name="documents">Boşsa Windows'un bildirdiği Belgeler klasörü kullanılır; OneDrive yönlendirmesi buna dahildir.</param>
    public static RemoteScriptInfo InspectRemoteScript(string? documents = null)
    {
        var dir = System.IO.Path.Combine(documents ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Ableton", "User Library", "Remote Scripts", "AbletonMCP");
        var file = System.IO.Path.Combine(dir, "__init__.py");
        if (!File.Exists(file)) return new(dir, false, null, null);
        try
        {
            var text = File.ReadAllText(file);
            return new(dir, true, Version().Match(text) is { Success: true } v ? v.Groups[1].Value : null, Protocol().Match(text) is { Success: true } p ? int.Parse(p.Groups[1].Value) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(dir, true, null, null); }
    }

    [GeneratedRegex("^BRIDGE_VERSION\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^BRIDGE_PROTOCOL\s*=\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Protocol();
}
