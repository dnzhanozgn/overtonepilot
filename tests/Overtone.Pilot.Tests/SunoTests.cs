using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.Tests;

/// <summary>Suno girişi: sahte Suno, gerçek yerel dönüş adresi. Gerçek hesaba ve ağa çıkmaz.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class SunoTests : IDisposable
{
    public sealed class NoNet : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => throw new HttpRequestException("testte ağ yok"); }

    public sealed class Vault : ICredentialStore { public string? Secret; public string? Read() => Secret; public void Save(string s) => Secret = s; public void Delete() => Secret = null; }

    public sealed class FakeSuno : HttpMessageHandler
    {
        public const string Issuer = "https://studio-api-prod.suno.com/api/v2/external/oauth";
        public List<(string Path, string Body, string? Auth)> Seen = [];
        public string TokenEndpoint = Issuer + "/token/";
        public string? TokenError;
        public HttpStatusCode Mcp = HttpStatusCode.OK;
        public int Turn;
        public List<(string Tool, JsonObject Args)> Called = [];
        /// <summary>Bu kadar üretim çağrısı Suno'ya varır ama yanıtı dönmez.</summary>
        public int Lost;
        public Func<string, JsonObject, (bool Ok, string Text)> Reply = (tool, a) => tool switch
        {
            "audio-costs" => (true, """{"sounds_create":{"default_cost":5},"audio_midi":{"default_cost":9} }"""),
            "sounds-create" => (true, """{"clip_ids":["aaaa-1","bbbb-2"]}"""),
            "audio-wait" => (true, """{"id":"aaaa-1","status":"complete","clips":[{"id":"aaaa-1","status":"complete","song_url":"https://suno.com/song/aaaa-1"},{"id":"bbbb-2","status":"complete"}]}"""),
            "audio-download" => (true, $$"""{"url":"https://cdn.example.net/{{a["id"]}}.{{a["format"]}}?imza=gizli"}"""),
            _ => throw new InvalidOperationException(tool),
        };
        public string? Redirect;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            var path = r.RequestUri!.AbsolutePath;
            lock (Seen) Seen.Add((r.RequestUri.Host + path, body, r.Headers.Authorization?.ToString()));
            if (path == "/.well-known/oauth-protected-resource/mcp") return Json($$"""{"resource":"https://api.suno.com/mcp","authorization_servers":["{{Issuer}}"]}""");
            if (path == "/.well-known/oauth-authorization-server/api/v2/external/oauth") return Json($$"""{"issuer":"{{Issuer}}","authorization_endpoint":"{{Issuer}}/authorize/","token_endpoint":"{{TokenEndpoint}}","revocation_endpoint":"{{Issuer}}/revoke_token/","registration_endpoint":"{{Issuer}}/register/","code_challenge_methods_supported":["S256"]}""");
            if (path.EndsWith("/register/")) { Redirect = (string?)JsonNode.Parse(body)!["redirect_uris"]![0]; return Json("""{"client_id":"istemci","client_secret":"kullanilmaz","token_endpoint_auth_method":"none"}""", HttpStatusCode.Created); }
            if (path.EndsWith("/token/")) return TokenError is null ? Json($$"""{"access_token":"erisim-{{++Turn}}","refresh_token":"yenileme-{{Turn}}","expires_in":3600,"token_type":"Bearer"}""") : Json($$"""{"error":"{{TokenError}}"}""", HttpStatusCode.BadRequest);
            if (path.EndsWith("/revoke_token/")) return Json("{}");
            if (path != "/mcp") return new(HttpStatusCode.NotFound);
            if (Mcp != HttpStatusCode.OK) return new(Mcp);
            var m = JsonNode.Parse(body)!;
            var id = m["id"]?.ToJsonString();
            switch ((string?)m["method"])
            {
                case "initialize":
                    var hello = Json($$"""{"jsonrpc":"2.0","id":{{id}},"result":{"protocolVersion":"2025-06-18","serverInfo":{"name":"suno","version":"1"} } }""");
                    hello.Headers.Add("Mcp-Session-Id", "oturum");
                    return hello;
                case "tools/list":
                    // İlk sayfa olay akışı olarak ve araya giren bir bildirimle, ikincisi düz JSON olarak gelir.
                    Assert.Equal("oturum", r.Headers.GetValues("Mcp-Session-Id").Single());
                    return m["params"]?["cursor"] is null
                        ? new(HttpStatusCode.OK) { Content = new StringContent($"event: message\ndata: {{\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}}\n\nevent: message\ndata: {{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"nextCursor\":\"2\",\"tools\":[{{\"name\":\"create_sound\",\"description\":\"x\",\"inputSchema\":{{\"type\":\"object\"}}}}]}}}}\n\n", Encoding.UTF8, "text/event-stream") }
                        : Json($$"""{"jsonrpc":"2.0","id":{{id}},"result":{"tools":[{"name":"get_credits","annotations":{"readOnlyHint":true} }]} }""");
                case "tools/call":
                    var name = (string)m["params"]!["name"]!;
                    lock (Called) Called.Add((name, (JsonObject)m["params"]!["arguments"]!.DeepClone()));
                    if (Lost > 0 && name == "sounds-create") { Lost--; throw new HttpRequestException("yanıt kayboldu"); }
                    var (ok, text) = Reply(name, (JsonObject)m["params"]!["arguments"]!);
                    return Json(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = m["id"]!.DeepClone(), ["result"] = new JsonObject { ["isError"] = !ok, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) } }.ToJsonString());
                default: return new(HttpStatusCode.Accepted);
            }
        }
        private static HttpResponseMessage Json(string s, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
        public string Last(string end) => Seen.Last(x => x.Path.EndsWith(end)).Body;
    }

    private readonly TempDir _d = new();
    private readonly FakeSuno _net = new();
    private readonly Vault _vault = new();
    public void Dispose() => _d.Dispose();
    private SunoAccount Make(TimeSpan? patience = null) => new(_vault, new HttpClient(_net), new PilotLog(_d.File("log")), patience, _d.File("tools.json"));

    public static Dictionary<string, string> Query(string s) => s.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    /// <summary>Tarayıcının yaptığı: Suno'daki girişten sonra verilen adrese döner.</summary>
    public static async Task<string> Return(Uri authorize, string answer = "code=kod")
    {
        var q = Query(authorize.Query);
        using var c = new HttpClient();
        return await c.GetStringAsync($"{q["redirect_uri"]}?{answer}&state={q["state"]}&iss={Uri.EscapeDataString(FakeSuno.Issuer)}");
    }

    [Fact]
    public async Task Giris_tarayicida_yapilir_araclar_okunur_kredi_harcayan_cagri_gitmez()
    {
        var suno = Make();
        Uri? opened = null;
        Task<string>? page = null;
        Assert.False(suno.IsConnected);
        var tools = await suno.ConnectAsync(u => { opened = u; page = Task.Run(async () =>
        {
            // Durum değeri tutmayan ya da başka yere giden istekler girişi bitirmez.
            var q = Query(u.Query);
            using var c = new HttpClient();
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(q["redirect_uri"] + "?code=sahte&state=baska")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{q["redirect_uri"]}?code=sahte&state={q["state"]}&iss=https%3A%2F%2Fbaska.example")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(q["redirect_uri"].Replace("/callback", "/favicon.ico"))).StatusCode);
            return await Return(u);
        }); }, default);

        Assert.Equal(["create_sound", "get_credits"], tools.Select(t => t.Name));
        Assert.Contains("Giriş tamam", await page!);
        var asked = Query(opened!.Query);
        Assert.StartsWith(FakeSuno.Issuer + "/authorize/", opened.AbsoluteUri);
        Assert.Equal(("S256", "https://api.suno.com/mcp", _net.Redirect), (asked["code_challenge_method"], asked["resource"], asked["redirect_uri"]));
        Assert.StartsWith("http://localhost:", _net.Redirect);
        Assert.DoesNotContain("library:write", asked["scope"]);
        var sent = Query(_net.Last("/token/"));
        Assert.Equal("kod", sent["code"]);
        Assert.False(sent.ContainsKey("client_secret"));
        Assert.Equal(asked["code_challenge"], System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(sent["code_verifier"]))));

        Assert.True(suno.IsConnected);
        Assert.Contains("yenileme-1", _vault.Secret);
        Assert.DoesNotContain("erisim", _vault.Secret);
        Assert.DoesNotContain(_net.Seen, x => x.Body.Contains("tools/call"));
        Assert.All(_net.Seen.Where(x => x.Auth is not null), x => Assert.Equal("api.suno.com/mcp", x.Path));
        var log = File.ReadAllText(_d.File("log"));
        foreach (var secret in new[] { "erisim", "yenileme", "kod", asked["state"], sent["code_verifier"] }) Assert.DoesNotContain(secret, log);
        Assert.Contains("create_sound", File.ReadAllText(_d.File("tools.json")));
    }

    [Fact]
    public async Task Vazgecilen_ve_geciken_giris_bagli_gorunmez_adres_kapanir()
    {
        Task? page = null;
        var no = await Assert.ThrowsAsync<SunoException>(() => Make().ConnectAsync(u => page = Return(u, "error=access_denied"), default));
        Assert.Contains("tamamlanmadı", no.Message);
        await page!;
        Uri? opened = null;
        var late = await Assert.ThrowsAsync<SunoException>(() => Make(TimeSpan.FromMilliseconds(200)).ConnectAsync(u => opened = u, default));
        Assert.Contains("Beş dakika", late.Message);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Make().ConnectAsync(_ => stop.CancelAfter(50), stop.Token));
        await Assert.ThrowsAsync<HttpRequestException>(() => Return(opened!));
        Assert.Null(_vault.Secret);
        Assert.DoesNotContain(_net.Seen, x => x.Path.EndsWith("/token/"));
    }

    [Theory]
    [InlineData("https://suno.com.evil.example/token/")]
    [InlineData("https://evilsuno.com/token/")]
    [InlineData("http://studio-api-prod.suno.com/token/")]
    [InlineData("https://a@suno.com/token/")]
    public async Task Suno_disindaki_adrese_giris_bilgisi_gitmez(string endpoint)
    {
        _net.TokenEndpoint = endpoint;
        await Assert.ThrowsAsync<SunoException>(() => Make().ConnectAsync(_ => Assert.Fail("tarayıcı açılmamalı"), default));
        Assert.All(_net.Seen, x => Assert.Equal("", x.Body));
    }

    [Fact]
    public async Task Kayitli_giris_yenilenir_gecersizse_silinir()
    {
        await Make().ConnectAsync(u => _ = Return(u), default);
        // Uygulama yeniden açıldı: erişim anahtarı yok, yenileme anahtarı bir kez kullanılıp değişir.
        Assert.Equal(2, (await Make().ToolsAsync(default)).Count);
        Assert.Equal("yenileme-1", Query(_net.Last("/token/"))["refresh_token"]);
        Assert.Contains("yenileme-2", _vault.Secret);

        // Ağ hatası girişi silmez, reddedilen yenileme siler.
        await Assert.ThrowsAsync<SunoException>(() => new SunoAccount(_vault, new HttpClient(new NoNet())).ToolsAsync(default));
        Assert.NotNull(_vault.Secret);
        _net.TokenError = "invalid_grant";
        var gone = await Assert.ThrowsAsync<SunoException>(() => Make().ToolsAsync(default));
        Assert.Contains("süresi doldu", gone.Message);
        Assert.Null(_vault.Secret);
    }

    [Fact]
    public async Task Erisim_verilmezse_soylenir_baglanti_kesilince_suno_da_unutur()
    {
        _net.Mcp = HttpStatusCode.Unauthorized;
        var suno = Make();
        var denied = await Assert.ThrowsAsync<SunoException>(() => suno.ConnectAsync(u => _ = Return(u), default));
        Assert.Contains("suno.com/mcp", denied.Message);
        // Bir kez yenileyip dener, sonsuza kadar dönmez.
        Assert.Equal(2, _net.Seen.Count(x => x.Path == "api.suno.com/mcp"));
        await suno.DisconnectAsync(default);
        Assert.Null(_vault.Secret);
        Assert.Equal("yenileme-2", Query(_net.Last("/revoke_token/"))["token"]);
    }

    /// <summary>Windows Kimlik Bilgileri Yöneticisi'nde ayrı, geçici bir kayıtla uçtan uca saklama.</summary>
    [Fact]
    public void Uzun_yenileme_anahtari_gercek_kasaya_sigar()
    {
        var store = new WindowsCredentialStore("BeyondIQ Labs/Overtone Pilot/Test " + Guid.NewGuid().ToString("N"));
        try { store.Save(new string('x', 1200)); Assert.Equal(1200, store.Read()!.Length); }
        finally { store.Delete(); }
        Assert.Null(store.Read());
    }
}
