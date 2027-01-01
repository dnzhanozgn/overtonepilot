using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Core.Suno;

/// <summary>Kullanıcıya gösterilebilir Suno hatası.</summary>
public sealed class SunoException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Suno'nun resmî MCP sunucusuna kullanıcının kendi hesabıyla bağlanır. Parola yalnız tarayıcıda, Suno'nun sayfasına yazılır.
/// Yenileme anahtarı Windows Kimlik Bilgileri Yöneticisi'nde, kısa ömürlü erişim anahtarı yalnız bellekte durur.
/// Yalnız Callable içindeki araçlar çağrılabilir; hesabı, kütüphaneyi ve yayınları değiştiren hiçbir araç bu listede yoktur.
/// </summary>
public sealed class SunoAccount(ICredentialStore store, HttpClient? http = null, PilotLog? log = null, TimeSpan? patience = null, string? toolsFile = null)
{
    private static readonly string[] Callable = ["sounds-create", "audio-wait", "audio-download", "audio-costs"];
    private const string Resource = "https://api.suno.com/mcp";
    private const string Metadata = "https://api.suno.com/.well-known/oauth-protected-resource/mcp";
    /// <summary>Kütüphaneyi değiştirme izni istenmez.</summary>
    internal const string Scope = "api:v0 credits:spend download library:read offline_access profile:read";
    // Yönlendirme izlenmez; anahtar başka bir adrese taşınamaz.
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(120) };
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(40), Slow = TimeSpan.FromSeconds(110);
    private readonly HttpClient _http = http ?? Shared;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Token, DateTimeOffset Until)? _access;

    private sealed record Server(string Issuer, Uri Authorize, Uri Token, Uri Register, Uri? Revoke);
    private sealed record Login(string Client, string? Secret, string Refresh);

    public bool IsConnected => Load() is not null;

    /// <summary>Tarayıcıda girişi başlatır, dönüşü bekler, sonra Suno'nun sunduğu araçları okur.</summary>
    public async Task<IReadOnlyList<ToolDefinition>> ConnectAsync(Action<Uri> open, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var server = await DiscoverAsync(ct).ConfigureAwait(false);
            using var back = new LoginCallback();
            var client = await JsonAsync(new(HttpMethod.Post, server.Register)
            {
                Content = JsonContent.Create(new JsonObject
                {
                    ["client_name"] = "Overtone Pilot",
                    ["redirect_uris"] = new JsonArray(back.Address),
                    ["grant_types"] = new JsonArray("authorization_code", "refresh_token"),
                    ["response_types"] = new JsonArray("code"),
                    ["token_endpoint_auth_method"] = "none",
                    ["scope"] = Scope,
                }),
            }, ct).ConfigureAwait(false);
            var id = Text(client, "client_id") ?? throw Failed("client_id");
            var secret = Text(client, "token_endpoint_auth_method") is null or "none" ? null : Text(client, "client_secret");
            var (state, verifier) = (Random(), Random());
            open(new(server.Authorize + "?" + Form(("response_type", "code"), ("client_id", id), ("redirect_uri", back.Address), ("scope", Scope), ("state", state),
                ("code_challenge", Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))), ("code_challenge_method", "S256"), ("resource", Resource))));
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(patience ?? TimeSpan.FromMinutes(5));
            string code;
            try { code = await back.WaitAsync(state, server.Issuer, wait.Token).ConfigureAwait(false) ?? throw new SunoException(L.T("suno.declined")); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SunoException(L.T("suno.timeout")); }
            await TokenAsync(server, new(id, secret, ""), ct, ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", back.Address), ("code_verifier", verifier), ("resource", Resource)).ConfigureAwait(false);
            log?.Write("suno: connected");
            return await ListAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Kayıtlı girişle araçları yeniden okur. Kredi harcamaz.</summary>
    public async Task<IReadOnlyList<ToolDefinition>> ToolsAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ListAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Girişi bu bilgisayardan siler ve Suno'dan da geçersiz kılmasını ister.</summary>
    public async Task DisconnectAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var login = Load();
            Forget();
            if (login is null) return;
            try
            {
                if ((await DiscoverAsync(ct).ConfigureAwait(false)).Revoke is not { } revoke) return;
                using var r = await _http.SendAsync(new(HttpMethod.Post, revoke) { Content = new StringContent(Form([.. Client(login), ("token", login.Refresh), ("token_type_hint", "refresh_token")]), Encoding.UTF8, "application/x-www-form-urlencoded") }, ct).ConfigureAwait(false);
                log?.Write($"suno: revoke {(int)r.StatusCode}");
            }
            // Yerelde silindi; Suno'ya ulaşılamaması kullanıcıyı bağlı bırakmaz.
            catch (Exception e) when (e is SunoException or HttpRequestException or OperationCanceledException) { log?.Write("suno: revoke " + e.GetType().Name); }
        }
        finally { _gate.Release(); }
    }

    private async Task<Server> DiscoverAsync(CancellationToken ct)
    {
        var resource = await JsonAsync(new(HttpMethod.Get, Metadata), ct).ConfigureAwait(false);
        if (Text(resource, "resource") != Resource) throw Failed("resource");
        var issuer = (string?)(resource["authorization_servers"] as JsonArray)?.FirstOrDefault() ?? throw Failed("issuer");
        var at = Trusted(issuer);
        var m = await JsonAsync(new(HttpMethod.Get, new Uri(at, "/.well-known/oauth-authorization-server" + at.AbsolutePath.TrimEnd('/'))), ct).ConfigureAwait(false);
        if (Text(m, "issuer") != issuer || m["code_challenge_methods_supported"] is not JsonArray pkce || !pkce.Any(x => (string?)x == "S256")) throw Failed("metadata");
        return new(issuer, Trusted(Text(m, "authorization_endpoint")), Trusted(Text(m, "token_endpoint")), Trusted(Text(m, "registration_endpoint")), Text(m, "revocation_endpoint") is { } r ? Trusted(r) : null);
    }

    /// <summary>Giriş bilgileri yalnız Suno'nun kendi alan adına, şifreli bağlantıyla gider.</summary>
    internal static Uri Trusted(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0 && u.Query.Length == 0
        && (u.Host == "suno.com" || u.Host.EndsWith(".suno.com", StringComparison.Ordinal)) ? u : throw Failed("address");

    private async Task TokenAsync(Server server, Login login, CancellationToken ct, params (string, string)[] fields)
    {
        JsonObject t;
        try { t = await JsonAsync(new(HttpMethod.Post, server.Token) { Content = new StringContent(Form([.. Client(login), .. fields]), Encoding.UTF8, "application/x-www-form-urlencoded") }, ct).ConfigureAwait(false); }
        catch (SunoException e) when (e.Data["oauth"] is "invalid_grant" or "invalid_client")
        {
            Forget();
            throw new SunoException(L.T("suno.expired"));
        }
        var token = Text(t, "access_token") ?? throw Failed("access_token");
        _access = (token, DateTimeOffset.UtcNow.AddSeconds(((double?)(t["expires_in"] as JsonValue) ?? 600) - 60));
        // Yenileme anahtarı her kullanımda değişebilir; eskisi geçersiz kalacağı için hemen kaydedilir.
        var refresh = Text(t, "refresh_token") ?? login.Refresh;
        if (refresh.Length == 0) throw Failed("refresh_token");
        try { store.Save(JsonSerializer.Serialize(login with { Refresh = refresh })); }
        catch (Win32Exception e) { throw Failed("credential " + e.NativeErrorCode); }
    }

    private async Task<string> AccessAsync(CancellationToken ct)
    {
        if (_access is { } a && a.Until > DateTimeOffset.UtcNow) return a.Token;
        var login = Load() ?? throw new SunoException(L.T("suno.expired"));
        await TokenAsync(await DiscoverAsync(ct).ConfigureAwait(false), login, ct, ("grant_type", "refresh_token"), ("refresh_token", login.Refresh), ("resource", Resource)).ConfigureAwait(false);
        return _access!.Value.Token;
    }

    private async Task<IReadOnlyList<ToolDefinition>> ListAsync(CancellationToken ct)
    {
        var rpc = new Rpc(this, AccessAsync);
        await rpc.HelloAsync(ct).ConfigureAwait(false);
        var tools = new List<ToolDefinition>();
        var all = new JsonArray();
        string? cursor = null;
        for (var i = 0; i < 20; i++)
        {
            var page = (await rpc.SendAsync("tools/list", cursor is null ? [] : new() { ["cursor"] = cursor }, Quick, ct).ConfigureAwait(false))!;
            foreach (var t in (page["tools"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Text(t, "name") is not { } name) continue;
                tools.Add(new(name, Text(t, "description") ?? "", t["inputSchema"] as JsonObject ?? [], (bool?)t["annotations"]?["readOnlyHint"] ?? false));
                all.Add(t.DeepClone());
            }
            if ((cursor = Text(page, "nextCursor")) is null) break;
        }
        log?.Write($"suno: {tools.Count} tools: {string.Join(", ", tools.Select(t => t.Name))}");
        if (toolsFile is not null)
            try { await File.WriteAllTextAsync(toolsFile, all.ToJsonString(new() { WriteIndented = true }), ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Write("suno: " + e.GetType().Name); }
        return tools;
    }

    /// <summary>Tek bir Suno aracını çağırır. Yanıtı hiç gelmeyen çağrının hatasında Data["unsure"] doğrudur.</summary>
    public async Task<JsonObject> CallAsync(string tool, JsonObject arguments, CancellationToken ct)
    {
        if (!Callable.Contains(tool)) throw new InvalidOperationException(tool);
        // Bekleyen uzun bir çağrı bağlantı penceresini kilitlemesin: sıra yalnız anahtar alınırken tutulur.
        var rpc = new Rpc(this, async c => { await _gate.WaitAsync(c).ConfigureAwait(false); try { return await AccessAsync(c).ConfigureAwait(false); } finally { _gate.Release(); } });
        await rpc.HelloAsync(ct).ConfigureAwait(false);
        var result = (await rpc.SendAsync("tools/call", new() { ["name"] = tool, ["arguments"] = arguments.DeepClone() }, Slow, ct).ConfigureAwait(false))!;
        var body = result["structuredContent"] as JsonObject ?? (result["content"] as JsonArray ?? []).Select(c => Parse(Text(c?["text"]))).FirstOrDefault(o => o is not null) ?? [];
        // Yanıtların biçimi belgelenmemiş; günlüğe yalnız alan adları yazılır, değerler yazılmaz.
        log?.Write($"suno: {tool} {{{string.Join(", ", body.Select(x => x.Key).Take(30))}}}");
        var bad = result["isError"] is JsonValue e && e.TryGetValue<bool>(out var yes) && yes;
        if (!bad && body["error"] is not (JsonValue or JsonObject) || Text(body["status"]) is not null && !bad) return body;
        var inner = body["error"] as JsonObject ?? body;
        var code = Code(inner["reason"]) ?? Code(body["reason"]) ?? Code(inner["code"]) ?? Code(body["code"]) ?? Code(body["error"]);
        log?.Write($"suno: {tool} refused {code}");
        var refused = new SunoException(code switch
        {
            "plan_required" or "feature_not_on_plan" or "trial_restricted" => L.T("suno.plan"),
            "insufficient_credits" or "quota_exhausted" => L.T("suno.credits"),
            "rate_limited" or "quota_exceeded" or "daily_limit_exceeded" or "concurrency_limit_exceeded" => L.T("suno.limit"),
            _ => L.F("suno.failed", code ?? tool),
        });
        refused.Data["code"] = code;
        throw refused;

        static JsonObject? Parse(string? s) { try { return s is null ? null : JsonNode.Parse(s) as JsonObject; } catch (JsonException) { return null; } }
        static string? Code(JsonNode? n) => Text(n) is { Length: <= 40 } s && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? s : null;
    }

    /// <summary>Tek işlik MCP oturumu.</summary>
    private sealed class Rpc(SunoAccount owner, Func<CancellationToken, Task<string>> access)
    {
        private string? _session, _protocol;
        private int _id;

        public async Task HelloAsync(CancellationToken ct)
        {
            var hello = await SendAsync("initialize", new()
            {
                ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "overtone-pilot", ["version"] = typeof(SunoAccount).Assembly.GetName().Version!.ToString(3) },
            }, Quick, ct).ConfigureAwait(false);
            _protocol = Text(hello!, "protocolVersion");
            await SendAsync("notifications/initialized", null, Quick, ct).ConfigureAwait(false);
        }

        public async Task<JsonObject?> SendAsync(string method, JsonObject? parameters, TimeSpan limit, CancellationToken ct)
        {
            int? id = method.StartsWith("notifications/", StringComparison.Ordinal) ? null : ++_id;
            var body = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (id is not null) body["id"] = id;
            if (parameters is not null) body["params"] = parameters;
            for (var again = false; ; again = true)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Resource) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new("Bearer", await access(ct).ConfigureAwait(false));
                request.Headers.Accept.Add(new("application/json"));
                request.Headers.Accept.Add(new("text/event-stream"));
                if (_session is not null) request.Headers.Add("Mcp-Session-Id", _session);
                if (_protocol is not null) request.Headers.Add("MCP-Protocol-Version", _protocol);
                using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
                time.CancelAfter(limit);
                try
                {
                    using var response = await owner.SendAsync(request, time.Token, ct).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.Unauthorized && !again) { owner._access = null; continue; }
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { owner.Note($"{method} {(int)response.StatusCode}"); throw new SunoException(L.T("suno.denied")); }
                    if (!response.IsSuccessStatusCode) { owner.Note($"{method} {(int)response.StatusCode}"); throw Failed($"{method} {(int)response.StatusCode}", (int)response.StatusCode >= 500); }
                    if (response.Headers.TryGetValues("Mcp-Session-Id", out var s)) _session = s.First();
                    return id is null ? null : await ReadAsync(response, id.Value, time.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failed("timeout", true); }
            }
        }
    }

    private void Note(string text) => log?.Write("suno: " + text);

    /// <summary>Yanıt düz JSON ya da olay akışı olabilir; akışta yalnız bu isteğin yanıtı alınır.</summary>
    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response, int id, CancellationToken ct)
    {
        try
        {
            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                return Answer(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) ?? throw Failed("rpc", true);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
            var data = new StringBuilder();
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal)) data.Append(line.AsSpan(5)).Append('\n');
                else if (line.Length == 0 && data.Length > 0)
                {
                    if (Answer(data.ToString()) is { } found) return found;
                    data.Clear();
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or HttpRequestException) { throw Failed(e.GetType().Name, true); }
        throw Failed("rpc", true);

        JsonObject? Answer(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || JsonNode.Parse(text) is not JsonObject m || m["method"] is not null || m["id"]?.ToJsonString() != id.ToString(System.Globalization.CultureInfo.InvariantCulture)) return null;
            return m["error"] is JsonObject e ? throw Failed("rpc " + e["code"]?.ToJsonString()) : m["result"] as JsonObject ?? [];
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken limit, CancellationToken ct)
    {
        try { return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false); }
        catch (HttpRequestException e) { log?.Write("suno: " + e.HttpRequestError); throw Failed(e.HttpRequestError.ToString(), true); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failed("timeout", true); }
    }

    private async Task<JsonObject> JsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(Quick);
        using var response = await SendAsync(request, time.Token, ct).ConfigureAwait(false);
        JsonObject? body = null;
        try { body = JsonNode.Parse(await response.Content.ReadAsStringAsync(time.Token).ConfigureAwait(false)) as JsonObject; }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { }
        if (response.IsSuccessStatusCode && body is not null) return body;
        // Yanıtın kendisi anahtar taşıyabilir; günlüğe yalnız adres yolu, durum ve standart hata kodu yazılır.
        var error = body is null ? null : Text(body, "error");
        if (error is not null && (error.Length > 40 || error.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))) error = "?";
        log?.Write($"suno: {request.RequestUri!.AbsolutePath} {(int)response.StatusCode} {error}");
        var failed = Failed($"{(int)response.StatusCode}{(error is null ? "" : " " + error)}");
        failed.Data["oauth"] = error;
        throw failed;
    }

    private Login? Load()
    {
        try { return store.Read() is { Length: > 0 } s && JsonSerializer.Deserialize<Login>(s) is { Client.Length: > 0, Refresh.Length: > 0 } l ? l : null; }
        catch (JsonException) { return null; }
    }

    private void Forget()
    {
        _access = null;
        try { store.Delete(); }
        catch (Win32Exception e) { throw Failed("credential " + e.NativeErrorCode); }
    }

    private static SunoException Failed(string why, bool unsure = false) { var e = new SunoException(L.F("suno.failed", why)); if (unsure) e.Data["unsure"] = true; return e; }
    private static string? Text(JsonObject o, string key) => Text(o[key]);
    internal static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static string Random() => Url(RandomNumberGenerator.GetBytes(32));
    private static string Url(byte[] b) => System.Buffers.Text.Base64Url.EncodeToString(b);
    private static IEnumerable<(string, string)> Client(Login l) => l.Secret is null ? [("client_id", l.Client)] : [("client_id", l.Client), ("client_secret", l.Secret)];
    private static string Form(params (string Key, string Value)[] fields) => string.Join('&', fields.Select(f => $"{f.Key}={Uri.EscapeDataString(f.Value)}"));
}
