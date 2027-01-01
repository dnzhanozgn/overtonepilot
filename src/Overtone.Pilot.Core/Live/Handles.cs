using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Overtone.Pilot.Core.Live;

/// <summary>Tarayıcı adresleri ve dosya yolları modele takma adla gider; gerçek karşılıkları yalnız burada durur.</summary>
public sealed partial class HandleBook
{
    private readonly List<(string Value, string Label)> _items = [];
    private readonly Lock _gate = new();

    [GeneratedRegex(@"^(?:item|file):(\d+)(?:\s*\(.*\))?$")] private static partial Regex Handle();
    [GeneratedRegex(@"^(?:[A-Za-z]:[\\/]|\\\\)")] private static partial Regex AbsolutePath();
    public static bool IsPath(string s) => AbsolutePath().IsMatch(s);

    // Live'ın tarayıcı adresi kökünü söyler: query:AudioFx#EQ%20Eight.
    private static readonly Dictionary<string, string> Roots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Synths"] = "instruments", ["Sounds"] = "sounds", ["Drums"] = "drums", ["AudioFx"] = "audio_effects", ["MidiFx"] = "midi_effects", ["Plugins"] = "plugins", ["M4L"] = "max_for_live",
        ["UserLibrary"] = "user_library", ["LivePacks"] = "packs", ["Samples"] = "samples", ["Clips"] = "clips", ["CurrentProject"] = "current_project",
    };
    /// <summary>Adresin bulunduğu tarayıcı klasörü. Tanınmıyorsa null.</summary>
    public static string? RootOf(string uri) => uri.StartsWith("query:", StringComparison.OrdinalIgnoreCase) ? Roots.GetValueOrDefault(uri[6..].Split('#', ':')[0]) : null;
    /// <summary>Adres bir alt klasördeyse tarayıcıdaki yolu: "query:AudioFx#Dynamics:Limiter" → "audio_effects/Dynamics".</summary>
    public static string? FolderOf(string uri) => RootOf(uri) is { } root && uri.Split('#', 2) is [_, var inside] && inside.Split(':') is { Length: > 1 } parts
        ? string.Join('/', parts[..^1].Select(Uri.UnescapeDataString).Prepend(root)) : null;
    /// <summary>Öğe bir ses dosyası mı? Live onu cihaz olarak değil, MIDI kanalında Simpler ile açar.</summary>
    public static bool IsSample(string name) => Path.GetExtension(name).ToLowerInvariant() is ".wav" or ".aif" or ".aiff" or ".flac" or ".mp3" or ".ogg" or ".m4a";

    public void Clear() { lock (_gate) _items.Clear(); }

    public string Give(string prefix, string value, string label)
    {
        lock (_gate)
        {
            var i = _items.FindIndex(x => x.Value == value);
            if (i < 0) { _items.Add((value, label)); i = _items.Count - 1; }
            return $"{prefix}:{i + 1}";
        }
    }

    public (string Value, string Label)? Resolve(string handle)
    {
        if (Handle().Match(handle.Trim()) is not { Success: true } m) return null;
        lock (_gate) return int.TryParse(m.Groups[1].Value, out var i) && i > 0 && i <= _items.Count ? _items[i - 1] : null;
    }

    public JsonNode? Mask(JsonNode? n, string? key = null, string? name = null)
    {
        switch (n)
        {
            case JsonObject o:
                var label = LiveGateway.S(o["name"]);
                return new JsonObject(o.Select(x => KeyValuePair.Create(x.Key, Mask(x.Value, x.Key, label))));
            case JsonArray a:
                return new JsonArray([.. a.Select(x => Mask(x, key))]);
            default:
                if (LiveGateway.S(n) is not { } s) return n?.DeepClone();
                if (key is "uri" or "item_uri" or "rack_uri") return Give("item", s, name ?? "");
                if (IsPath(s)) { var file = s[(s.LastIndexOfAny(['\\', '/']) + 1)..]; return $"{Give("file", s, file)} ({file})"; }
                return s;
        }
    }
}

/// <summary>
/// Yerleşik cihazların tarayıcı adresleri. Live 11'de efektler alt klasörlerdedir ve sunucunun araması oraya inmez,
/// bu yüzden klasörler burada gezilir.
/// </summary>
public sealed class DeviceCatalog(LiveGateway live)
{
    private Dictionary<string, (string Name, string Uri, string Root)>? _items;

    public async Task<IReadOnlyDictionary<string, (string Name, string Uri, string Root)>> GetAsync(CancellationToken ct)
    {
        if (_items is not null) return _items;
        var found = new Dictionary<string, (string, string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { "audio_effects", "midi_effects", "instruments" })
            foreach (var x in await ListAsync(root, ct).ConfigureAwait(false))
            {
                if (Take(x, root)) continue;
                foreach (var y in await ListAsync(LiveGateway.S(x["path"])!, ct).ConfigureAwait(false)) Take(y, root);
            }
        return found.Count > 0 ? _items = found : found;

        bool Take(JsonObject x, string root)
        {
            if (!LiveGateway.B(x["is_loadable"]) || LiveGateway.S(x["name"]) is not { } n || LiveGateway.S(x["uri"]) is not { } u) return false;
            if (!n.EndsWith(".adv", StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".adg", StringComparison.OrdinalIgnoreCase)) found.TryAdd(n, (n, u, root));
            return true;
        }
    }

    private async Task<IEnumerable<JsonObject>> ListAsync(string path, CancellationToken ct) =>
        (await live.ReadRawAsync("browse_library", new() { ["path"] = path }, ct).ConfigureAwait(false))["items"] is JsonArray a ? a.OfType<JsonObject>() : [];
}
