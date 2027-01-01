using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace Overtone.Pilot.Core.Live;

public sealed record RemoteScriptInfo(string Path, bool Found, string? Version, int? Protocol);

/// <summary>Live'ın bağlanması için kullanıcının sıradaki tek işi.</summary>
public enum LiveStep { OpenOnce, Open, Restart, Pick }

/// <summary>Kurulu entegrasyonu yalnız okuyarak denetler.</summary>
public static partial class LiveInstallation
{
    public const string ExpectedVersion = "2.0.1";
    public const int ExpectedProtocol = 2;

    public static string DefaultServerPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ableton-mcp", "venv", "Scripts", "mcp-server-ableton-live.exe");

    /// <summary>Pilot'la gelen sunucu. Kullanıcının kendi AbletonMCP kurulumu varsa önce o kullanılır.</summary>
    public static string BundledServer => System.IO.Path.Combine(AppContext.BaseDirectory, "live", "python.exe");
    public static bool IsBundled(string? server) => string.Equals(server, BundledServer, StringComparison.OrdinalIgnoreCase);

    public static string? FindServer(string? configured) => new[] { DefaultServerPath, configured, BundledServer }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

    /// <summary>Live'ın User Library klasörleri. Kullanıcı yerini değiştirdiyse Live'ın kendi ayar dosyasından okunur; dosyaya dokunulmaz.</summary>
    public static IReadOnlyList<string> UserLibraries(string? documents = null, string? appData = null)
    {
        var found = new List<string>();
        if (documents is null || appData is not null)
            try
            {
                var root = new DirectoryInfo(System.IO.Path.Combine(appData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ableton"));
                if (root.Exists)
                    foreach (var d in root.EnumerateDirectories("Live *"))
                        if (System.IO.Path.Combine(d.FullName, "Preferences", "Library.cfg") is var f && File.Exists(f) && Library().Match(File.ReadAllText(f)) is { Success: true } m)
                            found.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(WebUtility.HtmlDecode(m.Groups["path"].Value), WebUtility.HtmlDecode(m.Groups["name"].Value))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        found.Add(System.IO.Path.Combine(documents ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Ableton", "User Library"));
        return [.. found.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists)];
    }

    /// <param name="ready">Live'ın User Library klasörü var mı? Live ilk açılışında kurar.</param>
    /// <param name="written">Parçaların son yazıldığı an. Live ondan önce açıldıysa listesinde henüz görünmez.</param>
    public static LiveStep NextStep(bool ready, DateTime? written, DateTime? liveStarted) =>
        !ready ? LiveStep.OpenOnce : liveStarted is not { } t ? LiveStep.Open : written > t ? LiveStep.Restart : LiveStep.Pick;

    /// <summary>Açık Live'ın başlama anı (UTC). Live kapalıysa null.</summary>
    public static DateTime? LiveStarted()
    {
        DateTime? first = null;
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (p.ProcessName.StartsWith("Ableton Live", StringComparison.OrdinalIgnoreCase) && p.StartTime.ToUniversalTime() is var t && (first is null || t < first)) first = t; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return first;
    }

    /// <param name="documents">Boşsa Windows'un bildirdiği Belgeler klasörü kullanılır; OneDrive yönlendirmesi buna dahildir.</param>
    public static RemoteScriptInfo InspectRemoteScript(string? documents = null)
    {
        var dir = System.IO.Path.Combine(documents ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Ableton", "User Library", "Remote Scripts", "AbletonMCP");
        var file = System.IO.Path.Combine(dir, "__init__.py");
        // AbletonMCP kendi klasöründe değilse Pilot'un yanında getirdiğine bakılır.
        if (!File.Exists(file) && BridgeFiles.Folders(documents).Select(f => System.IO.Path.Combine(f, BridgeFiles.Mcp)).FirstOrDefault(File.Exists) is { } own) (dir, file) = (System.IO.Path.GetDirectoryName(own)!, own);
        if (!File.Exists(file)) return new(dir, false, null, null);
        try
        {
            var text = File.ReadAllText(file);
            return new(dir, true, Version().Match(text) is { Success: true } v ? v.Groups[1].Value : null, Protocol().Match(text) is { Success: true } p ? int.Parse(p.Groups[1].Value) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(dir, true, null, null); }
    }

    [GeneratedRegex("<UserLibrary>.*?<ProjectName Value=\"(?<name>[^\"]+)\".*?<ProjectPath Value=\"(?<path>[^\"]+)\".*?</UserLibrary>", RegexOptions.Singleline)] private static partial Regex Library();
    [GeneratedRegex("^BRIDGE_VERSION\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^BRIDGE_PROTOCOL\s*=\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Protocol();
}
