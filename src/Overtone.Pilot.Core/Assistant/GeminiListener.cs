using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

public sealed record HeardMoment(int Clip, double Start, double End, string What, string Confidence);
public sealed record HeardPoint(string Topic, string What, string Confidence);

/// <summary>Dinleme modelinin duydukları. Ölçüm değildir; bir dinleyicinin yorumudur.</summary>
public sealed record Hearing(string Model, string Overall, string Answer, IReadOnlyList<HeardMoment> Moments, IReadOnlyList<HeardPoint> Mix, string Comparison, IReadOnlyList<string> Unsure);

public interface IListener
{
    bool HasKey { get; }
    /// <param name="context">Yalnız müzikal bağlam: tempo, ölçü ve soru. Dosya adı, yol ve kanal adı buraya girmez.</param>
    Task<Hearing> ListenAsync(IReadOnlyList<ListeningClip> clips, string context, string language, CancellationToken ct);
}

public interface ITranscriber
{
    /// <returns>Söylenenler; konuşma yoksa boş.</returns>
    Task<string> TranscribeAsync(byte[] wav, CancellationToken ct);
}

/// <summary>Ses kopyasını Gemini API'ye dinletir. Google'da saklama kapalı istenir; anahtar yalnız başlıkta gider.</summary>
public sealed class GeminiListener(ICredentialStore credentials, Func<PilotSettings> settings, HttpClient? http = null, PilotLog? log = null, Func<double, TimeSpan>? pause = null) : IListener, ITranscriber
{
    /// <summary>Seçili model yoğunken sırayla denenen, ses dinleyebilen kararlı modeller.</summary>
    private static readonly string[] Spare = ["gemini-3.8-flash", "gemini-3.5-flash-lite"];
    private static readonly double[] Waits = [1, 3];
    private const string Endpoint = "https://generativelanguage.googleapis.com/v1beta/interactions";
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromMinutes(5) };
    public static string Instruction { get; } = SystemPrompt.Read("listener.md");

    private const string Schema = """
        {"type":"object","required":["overall","answer","moments","mix","comparison","unsure"],"properties":{
          "overall":{"type":"string","description":"The whole impression, two to four sentences"},
          "answer":{"type":"string","description":"Direct answer to the question"},
          "moments":{"type":"array","description":"At most eight places worth pointing at","items":{"type":"object","required":["clip","start_seconds","end_seconds","what","confidence"],"properties":{
            "clip":{"type":"integer","description":"1 or 2"},"start_seconds":{"type":"number"},"end_seconds":{"type":"number"},"what":{"type":"string"},"confidence":{"type":"string","enum":["low","medium","high"]}}}},
          "mix":{"type":"array","description":"At most six points about balance, tone, dynamics and space","items":{"type":"object","required":["topic","what","confidence"],"properties":{
            "topic":{"type":"string"},"what":{"type":"string"},"confidence":{"type":"string","enum":["low","medium","high"]}}}},
          "comparison":{"type":"string","description":"What changed from clip 1 to clip 2. Empty with one clip"},
          "unsure":{"type":"array","items":{"type":"string"},"description":"What could not be judged"}}}
        """;

    public bool HasKey => !string.IsNullOrEmpty(credentials.Read());

    public async Task<Hearing> ListenAsync(IReadOnlyList<ListeningClip> clips, string context, string language, CancellationToken ct)
    {
        var key = credentials.Read();
        if (string.IsNullOrEmpty(key)) throw new ModelException(ModelFailure.NoKey, L.T("listen.noKey"));
        var chosen = settings().GeminiModel;
        var input = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = $"{context}\nWrite in: {language}" } };
        for (var i = 0; i < clips.Count; i++)
        {
            input.Add(new JsonObject { ["type"] = "text", ["text"] = FormattableString.Invariant($"Clip {i + 1}, {clips[i].Seconds:0.0} seconds:") });
            input.Add(new JsonObject { ["type"] = "audio", ["data"] = Convert.ToBase64String(clips[i].Wav), ["mime_type"] = "audio/wav" });
        }
        var body = new JsonObject
        {
            ["model"] = chosen,
            // Varsayılan açık olsaydı istek ve ses Google'da günlerce saklanırdı.
            ["store"] = false,
            ["system_instruction"] = Instruction,
            ["input"] = input,
            // Model kendi hâlinde en uzun düşünmeyi seçer ve kullanıcı bekler; o düzey yalnız "özenli" hızda istenir.
            ["generation_config"] = new JsonObject { ["thinking_level"] = settings().Effort is "high" or "max" ? "high" : "low" },
            ["response_format"] = new JsonObject { ["type"] = "text", ["mime_type"] = "application/json", ["schema"] = JsonNode.Parse(Schema) },
        };
        ModelException? first = null;
        foreach (var model in Spare.Where(m => m != chosen).Prepend(chosen))
        {
            body["model"] = model;
            var json = body.ToJsonString();
            // Yoğunluk çoğu kez birkaç saniyede geçer. Yedek modeller birer kez denenir ki kullanıcı uzun beklemesin.
            for (var i = 0; ; i++)
            {
                var clock = Stopwatch.StartNew();
                var (hearing, error, busy, again) = await AskAsync(json, model, key, clips, ct).ConfigureAwait(false);
                if (hearing is not null) { log?.Write(FormattableString.Invariant($"listen: {model}, {clips.Sum(c => c.Seconds):0.0} sn ses, yanıt {clock.ElapsedMilliseconds} ms")); return hearing; }
                log?.Write($"listen: {model} {error!.Failure} {error.Message}");
                if (!busy && (first is null || error!.Failure != ModelFailure.UnknownModel)) throw error!;
                first ??= error;
                if (!again || model != chosen || i >= Waits.Length) break;
                await Task.Delay(pause?.Invoke(Waits[i]) ?? TimeSpan.FromSeconds(Waits[i] + Random.Shared.NextDouble()), ct).ConfigureAwait(false);
            }
        }
        throw first!.Failure == ModelFailure.RateLimited ? first : new ModelException(ModelFailure.Server, L.T("listen.busy"), first);
    }

    /// <summary>Konuşmayı yazıya çeviren modeller; ilki yanıt veremezse ikincisi denenir.</summary>
    private static readonly string[] Writers = ["gemini-transcribe-1", "gemini-3.5-transcribe"];
    /// <summary>Günlük dilde geçmeyen terimler. Kanal ve proje adları buraya girmez.</summary>
    private static readonly string[] Words = ["Overtone Pilot", "Ableton", "kick", "snare", "hi-hat", "808", "sidechain", "EQ Eight", "Glue Compressor", "Saturator", "Limiter", "Utility", "Auto Filter", "Drum Rack", "Wavetable", "Simpler", "LUFS", "true peak", "headroom", "drop", "breakdown", "build-up", "riser", "reverb", "delay", "send", "return", "warp", "groove", "MIDI", "BPM", "Suno"];

    /// <summary>Dil söylenmez: arayüz İngilizceyken Türkçe konuşulabilir, model dili kendisi bulur.</summary>
    public async Task<string> TranscribeAsync(byte[] wav, CancellationToken ct)
    {
        var key = credentials.Read();
        if (string.IsNullOrEmpty(key)) throw new ModelException(ModelFailure.NoKey, L.T("voice.noKey"));
        var body = new JsonObject
        {
            ["store"] = false,
            ["input"] = new JsonArray { new JsonObject { ["type"] = "audio", ["data"] = Convert.ToBase64String(wav), ["mime_type"] = "audio/wav" } },
            ["generation_config"] = new JsonObject { ["transcription_config"] = new JsonObject { ["custom_vocabulary"] = new JsonArray([.. Words.Select(w => (JsonNode)w)]) } },
        };
        ModelException? first = null;
        foreach (var model in Writers)
        {
            body["model"] = model;
            var clock = Stopwatch.StartNew();
            var (text, error, busy, _) = await PostAsync(body.ToJsonString(), key, Transcript, ct).ConfigureAwait(false);
            // Söylenen söz günlüğe yazılmaz.
            log?.Write($"voice: {model} {(error is null ? $"{clock.ElapsedMilliseconds} ms" : error.Failure)}");
            if (error is null) return text!;
            first ??= error;
            if (!busy && error.Failure != ModelFailure.UnknownModel) throw error;
        }
        throw first!.Failure == ModelFailure.RateLimited ? first : new ModelException(ModelFailure.Server, L.T("listen.busy"), first);
    }

    private static string Transcript(string text)
    {
        try { return Said(JsonNode.Parse(text) as JsonObject).Trim(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new ModelException(ModelFailure.BadOutput, L.T("listen.badOutput"), e); }
    }

    /// <returns>Busy: başka bir model yanıt verebilir. Again: aynı modeli biraz sonra yeniden denemek anlamlı.</returns>
    private Task<(Hearing? Hearing, ModelException? Error, bool Busy, bool Again)> AskAsync(string json, string model, string key, IReadOnlyList<ListeningClip> clips, CancellationToken ct) => PostAsync(json, key, t => Parse(t, model, clips), ct);

    private async Task<(T? Value, ModelException? Error, bool Busy, bool Again)> PostAsync<T>(string json, string key, Func<string, T> read, CancellationToken ct) where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (!request.Headers.TryAddWithoutValidation("x-goog-api-key", key)) throw new ModelException(ModelFailure.BadKey, L.T("listen.badKey"));
        request.Headers.Add("Api-Revision", "2026-05-20");
        try
        {
            using var response = await (http ?? Shared).SendAsync(request, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return (read(text), null, false, false);
            var busy = (int)response.StatusCode is 408 or 429 or >= 500;
            // Günlük kota beklemekle açılmaz; öteki modelin kotası ayrıdır.
            return (null, Failed(response.StatusCode, text), busy, busy && !text.Contains("quota_exceeded", StringComparison.Ordinal));
        }
        catch (HttpRequestException e) { throw new ModelException(ModelFailure.Offline, L.T("listen.offline"), e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new ModelException(ModelFailure.Offline, L.T("listen.offline"), e); }
    }

    private static readonly HashSet<string> Blocked = ["safety", "recitation", "language", "prohibited_content", "spii", "blocklist", "content_blocked"];

    /// <summary>Yanıttaki yazı. Geri çevrilen ya da yarım kalan istek hatadır.</summary>
    private static string Said(JsonObject? o)
    {
        var code = LiveGateway.S(o?["errors"]?[0]?["code"]);
        if (code is not null && Blocked.Contains(code)) throw new ModelException(ModelFailure.Refused, L.T("listen.refused"));
        if (LiveGateway.S(o?["status"]) is { } status && status != "completed") throw new ModelException(ModelFailure.BadOutput, L.F("listen.unfinished", code ?? status));
        return string.Concat((o?["steps"] as JsonArray ?? []).Where(s => LiveGateway.S(s?["type"]) == "model_output").SelectMany(s => s!["content"] as JsonArray ?? []).Where(c => LiveGateway.S(c?["type"]) == "text").Select(c => LiveGateway.S(c!["text"])));
    }

    internal static Hearing Parse(string text, string model, IReadOnlyList<ListeningClip> clips)
    {
        try
        {
            var said = Said(JsonNode.Parse(text) as JsonObject);
            var r = JsonNode.Parse(said) as JsonObject ?? throw new JsonException();
            string T(JsonNode? n) => (LiveGateway.S(n) ?? "").Trim();
            var moments = new List<HeardMoment>();
            foreach (var m in (r["moments"] as JsonArray ?? []).OfType<JsonObject>())
            {
                // Kaydın dışını gösteren an uydurmadır.
                if (LiveGateway.D(m["clip"]) is not { } n || n < 1 || n > clips.Count || LiveGateway.D(m["start_seconds"]) is not { } a || a < 0 || a >= clips[(int)n - 1].Seconds || T(m["what"]).Length == 0) continue;
                moments.Add(new((int)n - 1, a, Math.Clamp(LiveGateway.D(m["end_seconds"]) ?? a, a, clips[(int)n - 1].Seconds), T(m["what"]), T(m["confidence"])));
            }
            var hearing = new Hearing(model, T(r["overall"]), T(r["answer"]), [.. moments.Take(8)],
                [.. (r["mix"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new HeardPoint(T(m["topic"]), T(m["what"]), T(m["confidence"]))).Where(m => m.What.Length > 0).Take(6)],
                clips.Count > 1 ? T(r["comparison"]) : "", [.. (r["unsure"] as JsonArray ?? []).Select(T).Where(x => x.Length > 0).Take(6)]);
            return hearing.Overall.Length + hearing.Answer.Length > 0 ? hearing : throw new JsonException();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new ModelException(ModelFailure.BadOutput, L.T("listen.badOutput"), e); }
    }

    private static ModelException Failed(HttpStatusCode code, string body)
    {
        var message = "";
        // Belgedeki biçim tek nesne; sunucu anahtar hatasını tek öğeli bir liste içinde döndürüyor.
        try { var n = JsonNode.Parse(body); message = LiveGateway.S(((n as JsonArray)?.FirstOrDefault() ?? n as JsonObject)?["error"]?["message"]) ?? ""; } catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return (int)code switch
        {
            401 or 403 => new(ModelFailure.BadKey, L.T("listen.badKey")),
            400 when message.Contains("API key", StringComparison.OrdinalIgnoreCase) => new(ModelFailure.BadKey, L.T("listen.badKey")),
            402 => new(ModelFailure.NoCredit, L.T("listen.noCredit")),
            404 => new(ModelFailure.UnknownModel, L.T("listen.unknownModel")),
            429 => new(ModelFailure.RateLimited, L.T("listen.rateLimited")),
            _ => new(ModelFailure.Server, L.F("listen.server", PilotLog.Redact(message.Length is > 0 and < 300 ? message : ((int)code).ToString()))),
        };
    }
}
