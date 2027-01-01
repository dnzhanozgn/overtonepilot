using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Messages;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>Claude API sağlayıcısı. Yalnız kullanıcının kaydettiği anahtarı kullanır; ortam değişkeni ve başka oturum okumaz.</summary>
public sealed class ClaudeProvider(ICredentialStore credentials, Func<PilotSettings> settings, HttpClient? http = null, PilotLog? log = null) : IModelProvider
{
    private const int MaxToolRounds = 40;
    private static readonly Uri Api = new("https://api.anthropic.com");
    // Tek bağlantı havuzu: her iletide yeniden TLS kurulmaz. Süreyi SDK'nın kendi sınırı belirler.
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5), PooledConnectionLifetime = TimeSpan.FromMinutes(30) }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly List<MessageParam> _history = [];
    private (string Key, AnthropicClient Client)? _client;
    private long _warmed = long.MinValue;

    public bool HasKey => !string.IsNullOrEmpty(credentials.Read());
    public void ResetConversation() => _history.Clear();

    private AnthropicClient Client()
    {
        var key = credentials.Read();
        if (string.IsNullOrEmpty(key)) throw new ModelException(ModelFailure.NoKey, L.T("model.noKey"));
        // Açıkça verilen anahtar, SDK'nın ortamdaki anahtar ve oturumlara bakmasını kapatır (Authorization: Bearer ile gider).
        // BaseUrl açıkça verilir ki ortamdaki bir vekil adresi anahtarı başka yere yollamasın.
        if (_client is { } c && c.Key == key) return c.Client;
        var made = http is null
            ? new AnthropicClient { ApiKey = key, BaseUrl = Api.OriginalString, HttpClient = Shared }
            : new AnthropicClient { ApiKey = key, BaseUrl = Api.OriginalString, HttpClient = http, MaxRetries = 0 };
        _client = (key, made);
        return made;
    }

    /// <summary>Kullanıcı yazarken bağlantıyı açar ki gönderince beklenmesin. Anahtar, metin veya ücretli istek gitmez.</summary>
    public async Task WarmAsync(CancellationToken ct)
    {
        var now = Environment.TickCount64;
        if (http is not null || !HasKey || _warmed != long.MinValue && now - _warmed < 120_000) return;
        _warmed = now;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            using var r = await Shared.SendAsync(new(HttpMethod.Head, Api), limit.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { _warmed = long.MinValue; }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        try
        {
            var page = await Client().Models.List(cancellationToken: ct).ConfigureAwait(false);
            return [.. page.Items.Select(m => m.ID)];
        }
        catch (Exception e) when (Map(e) is { } mapped) { throw mapped; }
    }

    public async Task<ModelReply> SendAsync(CloudPayload payload, IModelReadTools tools, IProgress<ToolRead>? sent, IProgress<Speech>? speech, CancellationToken ct)
    {
        var s = settings();
        var client = Client();
        var content = new List<ContentBlockParam>();
        if (payload.Screen is { } screen)
            content.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = Convert.ToBase64String(screen.Png), MediaType = MediaType.ImagePng } });
        // Bölümler tek blokta gider: önbellek geriye en çok yirmi blok baktığı için çok parçalı ileti konuşmanın önbelleğini kaçırtırdı.
        content.Add(new TextBlockParam { Text = payload.Preview });
        // Tur yarıda kalırsa geçmişe hiçbir parçası eklenmez.
        var turn = new List<MessageParam> { new UserMessageParam { Content = content } };
        try
        {
            var retried = false;
            for (var round = 0; ; round++)
            {
                var clock = Stopwatch.StartNew();
                long? first = null;
                // Araç, modelin onu yazması biter bitmez çalışır; yanıtın kalanı ve öteki okumalar beklenmez.
                var started = new List<Task<(string Text, bool Error)>?>();
                void OnTool(string name, string json)
                {
                    first ??= clock.ElapsedMilliseconds;
                    started.Add(Input(json) is not { } input || name == Listen ? null : name == Tell ? Told(input, speech) : Begin(name, input, tools, ct));
                }
                var stream = client.Messages.CreateStreaming(new MessageCreateParams
                {
                    Model = s.Model,
                    MaxTokens = 64000,
                    System = new List<TextBlockParam> { new() { Text = SystemPrompt.Persona }, new() { Text = SystemPrompt.Protocol }, new() { Text = SystemPrompt.Expertise, CacheControl = new CacheControlEphemeral() } },
                    OutputConfig = new OutputConfig { Effort = ParseEffort(s.Effort), Format = new JsonOutputFormat { Schema = ReplySchema.Schema } },
                    CacheControl = new CacheControlEphemeral(),
                    Tools = Tools,
                    Messages = [.. _history, .. turn],
                }, ct);
                var response = await Watch(stream, speech, OnTool, () => first ??= clock.ElapsedMilliseconds, ct).Aggregate().WaitAsync(ct).ConfigureAwait(false);

                var stop = response.StopReason?.Raw();
                var written = clock.ElapsedMilliseconds;
                void Note(int reads) => log?.Write($"model: tur {round + 1}, {s.Effort}, ilk söz {first ?? written} ms, yanıt {written} ms, okuma {reads} adet {clock.ElapsedMilliseconds - written} ms; giriş {response.Usage.InputTokens}, önbellekten {response.Usage.CacheReadInputTokens ?? 0}, önbelleğe {response.Usage.CacheCreationInputTokens ?? 0}, çıkış {response.Usage.OutputTokens}; {stop}");
                if (stop != "tool_use") Note(0);
                if (stop == "refusal") throw new ModelException(ModelFailure.Refused, L.T("model.refused"));
                // Şemaya uymayan çıktı atılır; aynı istek ikinci kez denenince çoğunlukla düzelir.
                if (stop == "schema_enforcement_failed" && !retried) { retried = true; continue; }
                if (stop is not ("end_turn" or "tool_use")) throw new ModelException(ModelFailure.BadOutput, L.F("model.stopped", stop));
                turn.Add(new AssistantMessageParam { Content = response.Content.Select(b => new ContentBlockParam(b.Json)).ToList() });
                if (stop == "end_turn")
                {
                    var text = response.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text ?? throw new ModelException(ModelFailure.BadOutput, L.T("model.badOutput"));
                    var reply = ReplySchema.Parse(text);
                    _history.AddRange(turn);
                    return reply;
                }
                if (round >= MaxToolRounds) throw new ModelException(ModelFailure.BadOutput, L.T("model.tooManyReads"));
                // Şemanın dışında, okumaların arasında yazılmış düz söz de kullanıcınındır.
                foreach (var said in response.Content.Select(b => b.Value).OfType<TextBlock>().Select(b => b.Text.Trim()).Where(x => x.Length > 0 && x[0] is not ('{' or '['))) speech?.Report(new(SpeechKind.Note, said));
                var results = new List<ContentBlockParam>();
                foreach (var (call, n) in response.Content.Select(b => b.Value).OfType<ToolUseBlock>().Select((c, n) => (c, n)))
                {
                    // Dinleme Live'da çalıp geçici bir kanala kaydeder; yanıt kesinleşmeden ve başlamış okumalar bitmeden başlamaz, aynı anda iki kez çalışmaz.
                    if (call.Name == Listen) await Task.WhenAll(started.OfType<Task<(string, bool)>>()).ConfigureAwait(false);
                    var (result, error) = await (started.ElementAtOrDefault(n) ?? (call.Name == Tell ? Told(call.Input, speech) : ReadAsync(call.Name, call.Input, tools, ct))).ConfigureAwait(false);
                    if (call.Name != Tell) sent?.Report(new(call.Name, JsonSerializer.Serialize(call.Input), result));
                    results.Add(new ToolResultBlockParam { ToolUseID = call.ID, Content = result, IsError = error });
                }
                Note(results.Count);
                turn.Add(new UserMessageParam { Content = results });
            }
        }
        catch (Exception e) when (Map(e) is { } mapped) { throw mapped; }
    }

    private static Dictionary<string, JsonElement>? Input(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json.Length == 0 ? "{}" : json); }
        catch (JsonException) { return null; }
    }

    private static Task<(string, bool)> Told(IReadOnlyDictionary<string, JsonElement> input, IProgress<Speech>? speech)
    {
        if (input.TryGetValue("text", out var x) && x.ValueKind == JsonValueKind.String && x.GetString()!.Trim() is { Length: > 0 } say) speech?.Report(new(SpeechKind.Note, say));
        return Task.FromResult(("Kullanıcı gördü.", false));
    }

    private static Task<(string, bool)> Begin(string name, IReadOnlyDictionary<string, JsonElement> input, IModelReadTools tools, CancellationToken ct)
    {
        var t = Task.Run(() => ReadAsync(name, input, tools, ct), ct);
        // Yanıt atılırsa bu okumayı kimse beklemez; hatası sahipsiz kalmasın.
        _ = t.ContinueWith(x => x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return t;
    }

    /// <summary>Akışı olduğu gibi geçirir; bu sırada yanıtın yazılan kısmını ve yazılması biten araç çağrılarını bildirir.</summary>
    private static async IAsyncEnumerable<RawMessageStreamEvent> Watch(IAsyncEnumerable<RawMessageStreamEvent> stream, IProgress<Speech>? speech, Action<string, string> tool, Action began, [EnumeratorCancellation] CancellationToken ct)
    {
        var json = new StringBuilder();
        var shown = "";
        var (steps, parsed) = (-1, 0);
        (string Name, StringBuilder Json)? call = null;
        await foreach (var e in stream.WithCancellation(ct).ConfigureAwait(false))
        {
            if (e.TryPickContentBlockStart(out var start)) { if (start.ContentBlock.TryPickToolUse(out var use)) call = (use.Name, new()); }
            else if (e.TryPickContentBlockDelta(out var d))
            {
                if (d.Delta.TryPickInputJson(out var part)) call?.Json.Append(part.PartialJson);
                else if (d.Delta.TryPickText(out var piece))
                {
                    began();
                    json.Append(piece.Text);
                    // Uzun planda her parçada baştan okumak arayüzü yavaşlatır; metin yüzde iki büyüdükçe bakmak yeter.
                    if (json.Length - parsed > json.Length / 50) Show();
                }
            }
            else if (e.TryPickContentBlockStop(out _))
            {
                if (call is { } done) { call = null; tool(done.Name, done.Json.ToString()); }
                else if (json.Length > parsed) Show();
            }
            yield return e;
        }

        void Show()
        {
            parsed = json.Length;
            if (speech is null) return;
            var all = json.ToString();
            if (ReplySchema.PartialReply(all) is { Length: > 0 } so && so != shown) speech.Report(new(SpeechKind.Reply, shown = so));
            else if (ReplySchema.PartialSteps(all) is { } n && n != steps) speech.Report(new(SpeechKind.Plan, "", steps = n));
        }
    }

    private static async Task<(string, bool)> ReadAsync(string name, IReadOnlyDictionary<string, JsonElement> input, IModelReadTools tools, CancellationToken ct)
    {
        try
        {
            string? Text(string k) => input.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? Int(string k) => input.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
            double? Number(string k) => input.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            return name switch
            {
                "read_track_devices" when Text("track_id") is { } id => (await tools.ReadTrackDevicesAsync(id, Int("device_index"), Text("query"), ct).ConfigureAwait(false), false),
                "read_arrangement" when input.TryGetValue("track_ids", out var ids) && ids.ValueKind == JsonValueKind.Array =>
                    (await tools.ReadArrangementAsync([.. ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)], ct).ConfigureAwait(false), false),
                "live_tools" => (await tools.CatalogAsync(input.TryGetValue("names", out var names) && names.ValueKind == JsonValueKind.Array ? [.. names.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [], ct).ConfigureAwait(false), false),
                "live_read" when Text("tool") is { } tool => (await tools.LiveReadAsync(tool, Text("arguments") ?? "", ct).ConfigureAwait(false), false),
                "search_library" => (tools.SearchLibrary(input.TryGetValue("queries", out var qs) && qs.ValueKind == JsonValueKind.Array ? [.. qs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [], Text("around")), false),
                "listen_audio" => (await tools.ListenAsync(new(input.TryGetValue("sources", out var from) && from.ValueKind == JsonValueKind.Array ? [.. from.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [],
                    Number("start_seconds"), Number("seconds"), Text("question") ?? "", (int?)Number("from_bar"), (int?)Number("to_bar")), ct).ConfigureAwait(false), false),
                "open_guides" => (Knowledge.Skills.Open(input.TryGetValue("names", out var gs) && gs.ValueKind == JsonValueKind.Array ? [.. gs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : []), false),
                "live_devices" => (await tools.DevicesAsync(ct).ConfigureAwait(false), false),
                _ => ("Geçersiz araç çağrısı.", true),
            };
        }
        catch (Exception e) when (e is Live.LiveToolException or Mcp.McpException or ModelException or IOException or InvalidDataException or InvalidOperationException or JsonException or NullReferenceException or InvalidCastException or Microsoft.Data.Sqlite.SqliteException) { return ("Okunamadı: " + PayloadBuilder.Clean(e.Message), true); }
    }

    private static Effort ParseEffort(string e) => e switch { "low" => Effort.Low, "high" => Effort.High, "max" => Effort.Max, _ => Effort.Medium };

    private const string Tell = "tell_user", Listen = "listen_audio";

    private static readonly IReadOnlyList<ToolUnion> Tools =
    [
        Extra(Tell, "Sen çalışırken kullanıcıya görünen kısa bir söz söyler. Kullanıcı bu sırada ekrana bakıyor ve seni bekliyor. İlk okumanla aynı yanıtta bir kez, sonra müzikal bir şey bulduğunda ya da yönüne karar verdiğinde, yine başka bir okumayla birlikte çağır. Son yanıtın yerine geçmez.",
            ("text", new { type = "string", description = "Doğal konuşma diliyle bir iki cümle" }, true)),
        new Tool
        {
            Name = "read_track_devices",
            Description = "Bir kanalın tam hassasiyetli mikser değerlerini ve cihazlarını okur. device_index verilirse o cihazın parametre dizinlerini, adlarını, doğal aralıklarını ve görünen değerlerini döndürür. Yazmaz.",
            InputSchema = new()
            {
                Properties = new Dictionary<string, JsonElement>
                {
                    ["track_id"] = JsonSerializer.SerializeToElement(new { type = "string", description = "proje_verisi içindeki kanal kimliği, örneğin t3" }),
                    ["device_index"] = JsonSerializer.SerializeToElement(new { type = "integer", description = "Sıfır tabanlı cihaz dizini" }),
                    ["query"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Parametre adında aranacak metin, örneğin gain" }),
                },
                Required = ["track_id"],
            },
        },
        new Tool
        {
            Name = "read_arrangement",
            Description = "Seçilen kanalların Arrangement kliplerini ölçü konumlarıyla okur. Yazmaz.",
            InputSchema = new()
            {
                Properties = new Dictionary<string, JsonElement> { ["track_ids"] = JsonSerializer.SerializeToElement(new { type = "array", items = new { type = "string" }, description = "Kanal kimlikleri" }) },
                Required = ["track_ids"],
            },
        },
        Extra("live_tools", "AbletonMCP araçlarının listesi. names boşsa bütün araçları tek satırla, doluysa o araçların tam açıklama ve şemasını verir. Bir planda kullanmadan önce aracın şemasını buradan oku.",
            ("names", new { type = "array", items = new { type = "string" }, description = "Ayrıntısı istenen araç adları, en fazla 12" }, false)),
        Extra("live_read", "Salt okunur bir AbletonMCP aracını çalıştırır: klipler, notalar, rack içi, eklentiler, tarayıcı araması, otomasyon ve benzeri. Tarayıcı adresleri item:N, dosyalar file:N olarak döner; bunları aynen kullan.",
            ("tool", new { type = "string", description = "live_tools listesindeki okuyan araç" }, true), ("arguments", new { type = "string", description = "Araç argümanları, JSON nesnesi metni" }, true)),
        Extra("live_devices", "Yüklenebilir yerleşik enstrüman ve efektlerin adları. Bunlar insert_device ile adıyla, o kapalıysa load_browser_item içinde uri: \"device:Ad\" ile eklenir."),
        Extra("listen_audio", "Projeyi veya açık bir ses dosyasını senin yerine dinleyen modele dinletir ve duyduklarını döndürür. from_bar ve to_bar verirsen o ölçüleri, kullanıcı bölüm seçtiyse o bölümü Live'da çalıp kaydeder ve hemen dinler; kayıt gerçek zamanda sürer. Açık sesler <dinleme> bölümündedir. İki kaynak verirsen aralarındaki farkı da anlatır.",
            ("sources", new { type = "array", items = new { type = "string" }, description = "Açık bir sesi yeniden dinlemek için bir ya da iki kaynak: S1, S2 veya A, B, Ref. Boşsa seçili bölüm, sonra açık ses, o da yoksa parçanın tamamı" }, false),
            ("from_bar", new { type = "integer", description = "Live'da çalınıp dinlenecek ilk ölçü" }, false),
            ("to_bar", new { type = "integer", description = "Çalınıp dinlenecek son ölçü, dahil" }, false),
            ("start_seconds", new { type = "number", description = "Dosyanın içinde başlangıç saniyesi. Verilmezse baştan" }, false),
            ("seconds", new { type = "number", description = "Kaç saniye dinleneceği. Verilmezse sığan bütün ses" }, false),
            ("question", new { type = "string", description = "Dinleyicinin yanıtlayacağı tek, somut soru. Kanal adı yerine sesi tarif et: 'Alttaki bas ile davulun vuruşu birbirini örtüyor mu?'" }, true)),
        Extra("open_guides", "Kendi el kitaplarından en çok dördünü açar: türler, 808, groove, warp, sidechain yönlendirmesi, Live cihazları, faz, onarım, ses tasarımı ve benzeri niş konular. Adları uzmanlık listende. Anında döner; ilk okumalarınla aynı yanıtta iste.",
            ("names", new { type = "array", items = new { type = "string" }, description = "El kitabı adları, örneğin: 808-and-sub, hip-hop-and-trap" }, true)),
        Extra("search_library", "Kullanıcının kitaplığında arar: miks, mastering, akustik, mikrofon, ses işleme ve müzik kuramı kitapları, tezler, EBU belgeleri. Pasajları [K numarası], kitap, bölüm ve sayfayla döndürür. Kitapların çoğu İngilizcedir; soruyu İngilizce teknik terimlerle, aynı şeyi iki üç farklı söyleyişle ver.",
            ("queries", new { type = "array", items = new { type = "string" }, description = "Bir ile dört arası kısa sorgu, örneğin: kick bass masking, sidechain compression low end" }, false),
            ("around", new { type = "string", description = "Bulunan bir pasajın öncesini ve sonrasını okumak için numarası, örneğin K123" }, false)),
    ];

    private static Tool Extra(string name, string description, params (string Name, object Schema, bool Required)[] fields) => new()
    {
        Name = name,
        Description = description,
        InputSchema = new() { Properties = fields.ToDictionary(f => f.Name, f => JsonSerializer.SerializeToElement(f.Schema)), Required = [.. fields.Where(f => f.Required).Select(f => f.Name)] },
    };

    private static ModelException? Map(Exception e) => e switch
    {
        ModelException m => m,
        AnthropicUnauthorizedException => new(ModelFailure.BadKey, L.T("model.badKey"), e),
        AnthropicForbiddenException => new(ModelFailure.BadKey, L.T("model.forbidden"), e),
        AnthropicNotFoundException => new(ModelFailure.UnknownModel, L.T("model.unknownModel"), e),
        AnthropicRateLimitException => new(ModelFailure.RateLimited, L.T("model.rateLimited"), e),
        AnthropicBadRequestException b when b.Message.Contains("credit balance", StringComparison.OrdinalIgnoreCase) => new(ModelFailure.NoCredit, L.T("model.noCredit"), e),
        AnthropicIOException or HttpRequestException => new(ModelFailure.Offline, L.T("model.offline"), e),
        TaskCanceledException { InnerException: TimeoutException } => new(ModelFailure.Offline, L.T("model.offline"), e),
        AnthropicServiceException or AnthropicException => new(ModelFailure.Server, L.F("model.server", PilotLog.Redact(e.Message)), e),
        _ => null,
    };
}
