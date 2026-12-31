using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Overtone.Pilot.Core.Localization;

/// <summary>Metinler strings.{kültür}.json dosyalarından gelir. Yeni dil eklemek için dosyayı çevirmek yeterli.</summary>
public static class L
{
    private const string Fallback = "tr";
    private static readonly Dictionary<string, string> Base = Load(Fallback)!;
    private static Dictionary<string, string> _current = Base;

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("tr-TR");
    public static IReadOnlyDictionary<string, string> BaseStrings => Base;

    public static void Use(string language)
    {
        _current = Load(language) ?? Base;
        Culture = CultureInfo.GetCultureInfo(language == Fallback ? "tr-TR" : language);
    }

    public static string T(string key) =>
        _current.TryGetValue(key, out var v) || Base.TryGetValue(key, out v) ? v : $"[{key}]";

    public static bool Has(string key) => _current.ContainsKey(key) || Base.ContainsKey(key);
    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    private static Dictionary<string, string>? Load(string language)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"strings.{language}.json");
        return s is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(s);
    }
}
