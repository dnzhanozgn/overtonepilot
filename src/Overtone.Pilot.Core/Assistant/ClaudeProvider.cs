using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Messages;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>Claude API sağlayıcısı. Yalnız kullanıcının kaydettiği anahtarı kullanır; ortam değişkeni ve başka oturum okumaz.</summary>
public sealed class ClaudeProvider(ICredentialStore credentials, Func<PilotSettings> settings, HttpClient? http = null) : IModelProvider
{
    private const int MaxToolRounds = 6;
    private readonly List<MessageParam> _history = [];

    public bool HasKey => !string.IsNullOrEmpty(credentials.Read());
    public void ResetConversation() => _history.Clear();

    private AnthropicClient Client()
    {
        var key = credentials.Read();
        if (string.IsNullOrEmpty(key)) throw new ModelException(ModelFailure.NoKey, L.T("model.noKey"));
        // Açıkça verilen anahtar, SDK'nın ortamdaki anahtar ve oturumlara bakmasını kapatır (Authorization: Bearer ile gider).
        // BaseUrl açıkça verilir ki ortamdaki bir vekil adresi anahtarı başka yere yollamasın.
        return http is null
            ? new AnthropicClient { ApiKey = key, BaseUrl = "https://api.anthropic.com" }
            : new AnthropicClient { ApiKey = key, BaseUrl = "https://api.anthropic.com", HttpClient = http, MaxRetries = 0 };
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

    public async Task<ModelReply> SendAsync(CloudPayload payload, IModelReadTools tools, IProgress<ToolRead>? sent, CancellationToken ct)
    {
        var s = settings();
        var client = Client();
        var content = new List<ContentBlockParam>();
        if (payload.Screen is { } screen)
            content.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = Convert.ToBase64String(screen.Png), MediaType = MediaType.ImagePng } });
        content.AddRange(payload.Parts.Select(p => (ContentBlockParam)new TextBlockParam { Text = $"<{p.Tag}>\n{p.Text}\n</{p.Tag}>" }));
        // Tur yarıda kalırsa geçmişe hiçbir parçası eklenmez.
        var turn = new List<MessageParam> { new UserMessageParam { Content = content } };
        try
        {
            for (var round = 0; ; round++)
            {
                var response = await client.Messages.CreateStreaming(new MessageCreateParams
                {
                    Model = s.Model,
                    MaxTokens = 32000,
                    System = new List<TextBlockParam> { new() { Text = SystemPrompt.Persona }, new() { Text = SystemPrompt.Protocol } },
                    OutputConfig = new OutputConfig { Effort = ParseEffort(s.Effort), Format = new JsonOutputFormat { Schema = ReplySchema.Schema } },
                    CacheControl = new CacheControlEphemeral(),
                    Tools = Tools,
                    Messages = [.. _history, .. turn],
                }, ct).Aggregate().WaitAsync(ct).ConfigureAwait(false);

                var stop = response.StopReason?.Raw();
                if (stop == "refusal") throw new ModelException(ModelFailure.Refused, L.T("model.refused"));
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
                var results = new List<ContentBlockParam>();
                foreach (var call in response.Content.Select(b => b.Value).OfType<ToolUseBlock>())
                {
                    var (result, error) = await ReadAsync(call, tools, ct).ConfigureAwait(false);
                    sent?.Report(new(call.Name, JsonSerializer.Serialize(call.Input), result));
                    results.Add(new ToolResultBlockParam { ToolUseID = call.ID, Content = result, IsError = error });
                }
                turn.Add(new UserMessageParam { Content = results });
            }
        }
        catch (Exception e) when (Map(e) is { } mapped) { throw mapped; }
    }

    private static async Task<(string, bool)> ReadAsync(ToolUseBlock call, IModelReadTools tools, CancellationToken ct)
    {
        try
        {
            string? Text(string k) => call.Input.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? Int(string k) => call.Input.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
            return call.Name switch
            {
                "read_track_devices" when Text("track_id") is { } id => (await tools.ReadTrackDevicesAsync(id, Int("device_index"), Text("query"), ct).ConfigureAwait(false), false),
                "read_arrangement" when call.Input.TryGetValue("track_ids", out var ids) && ids.ValueKind == JsonValueKind.Array =>
                    (await tools.ReadArrangementAsync([.. ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)], ct).ConfigureAwait(false), false),
                _ => ("Geçersiz araç çağrısı.", true),
            };
        }
        catch (Exception e) when (e is Live.LiveToolException or Mcp.McpException or InvalidOperationException) { return ("Okunamadı: " + PayloadBuilder.Clean(e.Message), true); }
    }

    private static Effort ParseEffort(string e) => e switch { "low" => Effort.Low, "high" => Effort.High, "max" => Effort.Max, _ => Effort.Medium };

    private static readonly IReadOnlyList<ToolUnion> Tools =
    [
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
    ];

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
