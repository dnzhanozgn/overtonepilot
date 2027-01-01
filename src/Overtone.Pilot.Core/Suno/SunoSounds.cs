using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Suno;

/// <summary>Üretilecek sesin tarifi ve projedeki yeri. Suno'ya yalnız tarif, ad, tempo ve ton gider.</summary>
/// <param name="AtEnd">true ise ses Beat'te biter (riser gibi), değilse orada başlar.</param>
/// <param name="Until">Loop'un tekrarlanacağı son vuruş.</param>
public sealed record SoundDraft(string Description, string Title, bool Loop, string? Key, bool FollowTempo, double Beat, bool AtEnd, double? Until)
{
    public static readonly string[] Keys = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B", "Cm", "C#m", "Dm", "D#m", "Em", "Fm", "F#m", "Gm", "G#m", "Am", "A#m", "Bm"];
}

/// <summary>İndirilmiş dosya; indirme hakkı gerekiyorsa Path boştur.</summary>
public sealed record SoundFile(string? Path, double Seconds, bool NeedsCredit);

/// <summary>
/// Suno'dan kısa ses üretir ve dosyasını indirir. Kredi harcayan iki çağrı vardır: CreateAsync ve confirm verilen FetchAsync.
/// İkisi de yalnız kullanıcının bastığı düğmeden çağrılır.
/// </summary>
public sealed partial class SunoSounds(SunoAccount account, string folder, HttpClient? http = null, PilotLog? log = null)
{
    // Hesap anahtarı bu istemciye hiç verilmez; dosya adresi imzalı gelir.
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(3) };
    private readonly HttpClient _http = http ?? Shared;
    private const long MaxBytes = 200_000_000;
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(6);

    /// <summary>Bir üretimin kredi karşılığı. Suno iki ses üretir ve her birini ayrı ücretlendirir. Okunamazsa null.</summary>
    public async Task<int?> PriceAsync(CancellationToken ct)
    {
        try { return 2 * Price(await account.CallAsync("audio-costs", [], ct).ConfigureAwait(false)); }
        catch (SunoException) { return null; }

        static int? Price(JsonNode? n)
        {
            if (n is JsonArray list) return list.Select(Price).FirstOrDefault(p => p is not null);
            if (n is not JsonObject o) return null;
            if (o.Any(x => x.Value is JsonValue v && v.TryGetValue<string>(out var s) && s.Contains("sound", StringComparison.OrdinalIgnoreCase)) && Cost(o) is { } named) return named;
            foreach (var (k, v) in o) if (k.Contains("sound", StringComparison.OrdinalIgnoreCase) && (Number(v) ?? (v is JsonObject i ? Cost(i) : null)) is { } p) return p;
            return o.Select(x => Price(x.Value)).FirstOrDefault(p => p is not null);
        }
        static int? Cost(JsonObject o) => Number(o["default_cost"]);
        static int? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && d >= 0 ? (int)Math.Ceiling(d) : null;
    }

    /// <summary>Üretimi başlatır, KREDİ HARCAR. Yanıtı kaybolan çağrı aynı anahtarla bir kez yinelenir; Suno ikinci kez ücret almaz.</summary>
    public async Task<IReadOnlyList<string>> CreateAsync(SoundDraft d, double? tempo, CancellationToken ct)
    {
        var a = new JsonObject { ["idempotency_key"] = Guid.NewGuid().ToString("N"), ["description"] = Cut(d.Description, 500), ["title"] = Cut(d.Title, 256), ["loop"] = d.Loop };
        if (d.FollowTempo && tempo is { } t) a["tempo"] = (int)Math.Clamp(Math.Round(t), 1, 300);
        if (d.Key is { } key && SoundDraft.Keys.Contains(key)) a["key"] = key;
        JsonObject made;
        try { made = await account.CallAsync("sounds-create", a, ct).ConfigureAwait(false); }
        catch (SunoException e) when (e.Data["unsure"] is true) { made = await account.CallAsync("sounds-create", a, ct).ConfigureAwait(false); }
        var ids = (made["clip_ids"] as JsonArray ?? []).Select(SunoAccount.Text).OfType<string>().ToList();
        if (ids.Count == 0 && SunoAccount.Text(made["id"]) is { } one) ids.Add(one);
        return ids.Count > 0 ? ids : throw new SunoException(L.F("suno.failed", "clip_ids"));
    }

    /// <summary>Seslerin tamamlanmasını bekler. Üretilemeyenler listeden düşer; hiçbiri çıkmadıysa hata verir.</summary>
    public async Task<IReadOnlyList<(string Id, Uri? Page)>> WaitAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var until = DateTime.UtcNow + Patience;
        while (true)
        {
            var r = await account.CallAsync("audio-wait", new() { ["ids"] = new JsonArray([.. ids.Select(i => (JsonNode)i)]), ["until"] = "complete" }, ct).ConfigureAwait(false);
            var clips = (r["clips"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [r];
            var states = ids.Select(id => (Id: id, Clip: clips.FirstOrDefault(c => SunoAccount.Text(c["id"]) == id))).ToList();
            if (states.All(s => Done(s.Clip) is not null))
            {
                var good = states.Where(s => Done(s.Clip) == true).Select(s => (s.Id, Page(SunoAccount.Text(s.Clip!["song_url"])))).ToList();
                return good.Count > 0 ? good : throw new SunoException(L.T("suno.noSound"));
            }
            if (DateTime.UtcNow > until) throw new SunoException(L.T("suno.slow"));
            await Task.Delay(Pause, ct).ConfigureAwait(false);
        }

        static bool? Done(JsonObject? c) => c is null ? null : SunoAccount.Text(c["status"]) switch { "complete" => true, "error" or "failed" => false, null when c["error"] is not null => false, _ => null };
        static Uri? Page(string? s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme == "https" && (u.Host == "suno.com" || u.Host.EndsWith(".suno.com", StringComparison.Ordinal)) ? u : null;
    }

    /// <summary>Sesi indirir. confirm verilmezse indirme hakkı harcanmaz; gerekiyorsa bunu söyler.</summary>
    public async Task<SoundFile> FetchAsync(string id, string title, bool confirm, CancellationToken ct)
    {
        foreach (var format in new[] { "wav", "mp3" })
        {
            JsonObject r;
            try { r = await LinkAsync(id, format, confirm, ct).ConfigureAwait(false); }
            // WAV her planda yok; ses o zaman MP3 olarak gelir.
            catch (SunoException e) when (format == "wav" && e.Data["code"] is "plan_required" or "feature_not_on_plan" or "format_unsupported" or "invalid_format") { continue; }
            if (NeedsCredit(r)) return new(null, 0, true);
            var path = await SaveAsync(SunoAccount.Text(r["url"]), title, id, format, ct).ConfigureAwait(false);
            if (AudioFiles.Seconds(path) is { } seconds and > 0.02) return new(path, seconds, false);
            log?.Write("suno: unreadable " + format);
        }
        throw new SunoException(L.T("suno.noSound"));
    }

    private async Task<JsonObject> LinkAsync(string id, string format, bool confirm, CancellationToken ct)
    {
        var a = new JsonObject { ["id"] = id, ["format"] = format };
        if (confirm) a["confirm"] = true;
        for (var until = DateTime.UtcNow + Patience; ;)
        {
            var r = await account.CallAsync("audio-download", a, ct).ConfigureAwait(false);
            if (SunoAccount.Text(r["url"]) is not null || NeedsCredit(r)) return r;
            if (SunoAccount.Text(r["status"]) != "processing") throw new SunoException(L.F("suno.failed", "url"));
            if (DateTime.UtcNow > until) throw new SunoException(L.T("suno.slow"));
            await Task.Delay(Pause, ct).ConfigureAwait(false);
        }
    }

    private static bool NeedsCredit(JsonObject r) => r.Any(x => x.Key == "requires_credit" && x.Value is JsonValue b && b.TryGetValue<bool>(out var yes) && yes || SunoAccount.Text(x.Value) == "requires_credit");

    private async Task<string> SaveAsync(string? url, string title, string id, string format, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var name = Unsafe().Replace(title, " ").Replace("  ", " ").Trim(' ', '.');
        var tag = new string([.. id.Where(char.IsAsciiLetterOrDigit).Take(8)]);
        var path = Path.Combine(folder, $"{(name.Length == 0 ? "Suno" : Cut(name, 60).TrimEnd(' ', '.'))} {tag}.{format}");
        if (File.Exists(path)) return path;
        var part = path + ".part";
        try
        {
            using var response = await OpenAsync(url, ct).ConfigureAwait(false);
            await using (var to = File.Create(part))
            await using (var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                for (long all = 0; await from.ReadAsync(buffer, ct).ConfigureAwait(false) is > 0 and var n;)
                {
                    if ((all += n) > MaxBytes) throw new SunoException(L.F("suno.failed", "size"));
                    await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            File.Move(part, path);
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log?.Write("suno: file " + e.GetType().Name);
            throw new SunoException(L.F("suno.failed", e.GetType().Name), e);
        }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private async Task<HttpResponseMessage> OpenAsync(string? url, CancellationToken ct)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            // Dosya bir içerik dağıtım adresinden gelebilir; yalnız şifreli ve adıyla verilen bir sunucu kabul edilir.
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.HostNameType != UriHostNameType.Dns || !u.Host.Contains('.') || u.UserInfo.Length > 0) throw new SunoException(L.F("suno.failed", "address"));
            var r = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (r.IsSuccessStatusCode) return r;
            using (r)
            {
                if (r.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther) || r.Headers.Location is not { } next) throw new SunoException(L.F("suno.failed", "file " + (int)r.StatusCode));
                url = new Uri(u, next).AbsoluteUri;
            }
        }
        throw new SunoException(L.F("suno.failed", "redirect"));
    }

    private static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
    [GeneratedRegex(@"[\\/:*?""<>|\p{C}\s]+")] private static partial Regex Unsafe();
}
