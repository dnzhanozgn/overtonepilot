using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Overtone.Pilot.Core.Localization;

public sealed record AppLanguage(string Code, string Name);

/// <summary>Metinler strings.{dil}.json dosyalarından gelir. Yeni dil eklemek için dosyayı çevirip yanına koymak yeterli; ayarlarda kendiliğinden görünür.</summary>
public static class L
{
    public const string Default = "en";
    private static readonly Dictionary<string, string> Base = Load(Default)!;
    private static Dictionary<string, string> _current = Base;

    public static string Language { get; private set; } = Default;
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static IReadOnlyDictionary<string, string> BaseStrings => Base;
    // Bütün dil dosyalarını okur; açılışta gerekmez, ilk istendiğinde kurulur.
    private static readonly Lazy<IReadOnlyList<AppLanguage>> Known = new(() => [.. Assembly.GetExecutingAssembly().GetManifestResourceNames()
        .Where(n => n.StartsWith("strings.", StringComparison.Ordinal)).Select(n => n["strings.".Length..^".json".Length])
        .Select(c => new AppLanguage(c, All(c)!["lang.name"])).OrderBy(x => x.Code != Default).ThenBy(x => x.Name, StringComparer.Ordinal)]);
    public static IReadOnlyList<AppLanguage> Languages => Known.Value;

    /// <summary>Dil değişince ekrandaki metinler yeniden okunur.</summary>
    public static event Action? Changed;
    public static LiveStrings Strings { get; } = new();

    public static void Use(string language)
    {
        var found = language == Default ? Base : Load(language);
        (_current, Language) = (found ?? Base, found is null ? Default : language);
        Culture = CultureInfo.CreateSpecificCulture(_current["lang.culture"]);
        Strings.Refresh();
        Changed?.Invoke();
    }

    public static string T(string key) => _current.TryGetValue(key, out var v) || Base.TryGetValue(key, out v) ? v : $"[{key}]";
    public static bool Has(string key) => Base.ContainsKey(key);
    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    public static IReadOnlyDictionary<string, string>? All(string language) => language == Default ? Base : Cache.GetOrAdd(language, Load);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Dictionary<string, string>?> Cache = new();

    private static Dictionary<string, string>? Load(string language)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"strings.{language}.json");
        return s is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(s);
    }
}

/// <summary>XAML bağlamaları için: dil değişince bütün metinler yenilenir.</summary>
public sealed class LiveStrings : INotifyPropertyChanged
{
    public string this[string key] => L.T(key);
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Refresh() => PropertyChanged?.Invoke(this, new("Item[]"));
}
