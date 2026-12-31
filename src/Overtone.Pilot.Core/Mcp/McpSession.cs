using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Mcp;

/// <summary>Satır ayrımlı JSON-RPC 2.0 üzerinden MCP istemcisi. Süreçten bağımsızdır, herhangi bir akış çiftiyle çalışır.</summary>
public sealed class McpSession : IToolClient, IAsyncDisposable
{
    private const string Protocol = "2025-06-18";
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly StreamReader _reader;
    private readonly Stream _output;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly Task _loop;
    private Dictionary<string, ToolDefinition> _tools = [];
    private long _nextId;
    private volatile bool _closed;

    public McpSession(Stream input, Stream output)
    {
        _reader = new StreamReader(input, Utf8);
        _output = output;
        _loop = Task.Run(ReadLoopAsync);
    }

    public ServerIdentity? Server { get; private set; }
    public IReadOnlyDictionary<string, ToolDefinition> Tools => _tools;
    public bool IsClosed => _closed;
    public event Action? Closed;

    public async Task InitializeAsync(TimeSpan timeout, CancellationToken ct)
    {
        var init = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = Protocol,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "overtone-pilot", ["version"] = typeof(McpSession).Assembly.GetName().Version!.ToString(3) },
        }, timeout, ct).ConfigureAwait(false);
        var info = init["serverInfo"] as JsonObject;
        Server = new((string?)info?["name"] ?? "?", (string?)info?["version"] ?? "?", (string?)init["protocolVersion"] ?? "?");
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, ct).ConfigureAwait(false);
        await RefreshToolsAsync(timeout, ct).ConfigureAwait(false);
    }

    public async Task RefreshToolsAsync(TimeSpan timeout, CancellationToken ct)
    {
        var tools = new Dictionary<string, ToolDefinition>();
        string? cursor = null;
        do
        {
            var page = await RequestAsync("tools/list", cursor is null ? [] : new JsonObject { ["cursor"] = cursor }, timeout, ct).ConfigureAwait(false);
            foreach (var t in (page["tools"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var name = (string)t["name"]!;
                tools[name] = new(name, (string?)t["description"] ?? "", t["inputSchema"] as JsonObject ?? [], (bool?)t["annotations"]?["readOnlyHint"] ?? false);
            }
            cursor = (string?)page["nextCursor"];
        } while (!string.IsNullOrEmpty(cursor));
        _tools = tools;
    }

    public async Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (!_tools.TryGetValue(tool, out var definition)) throw new ToolUnavailableException(L.F("mcp.toolMissing", tool));
        SchemaCheck.Validate(definition, arguments);
        var r = await RequestAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments.DeepClone() }, timeout, ct).ConfigureAwait(false);
        return ParseResult(r);
    }

    internal static ToolResult ParseResult(JsonObject r)
    {
        var structured = r["structuredContent"] as JsonObject;
        var data = structured?["data"] as JsonObject;
        var error = structured?["error"] as JsonObject;
        var text = (string?)(r["content"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == "text")?["text"];
        if ((bool?)r["isError"] == true || error is not null)
            return new([], new((string?)error?["type"] ?? "ToolError", (string?)error?["message"] ?? text ?? "?",
                error?["operation_id"] is JsonValue v ? (string?)v : null, (bool?)error?["may_have_applied"], error?.DeepClone() as JsonObject));
        if (data is null && text is not null)
            try { data = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { }
        return new(data?.DeepClone() as JsonObject ?? new JsonObject { ["message"] = text }, null);
    }

    private async Task<JsonObject> RequestAsync(string method, JsonObject parameters, TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            if (_closed) throw new McpDisconnectedException(L.T("mcp.closed"));
            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { throw new McpTimeoutException(L.F("mcp.timeout", method, timeout.TotalSeconds)); }
        catch (OperationCanceledException) when (!_closed)
        {
            // initialize iptal bildirimi kabul etmez; diğerlerinde sunucuya temizleme fırsatı ver.
            if (method != "initialize")
                try
                {
                    await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled", ["params"] = new JsonObject { ["requestId"] = id } }, CancellationToken.None).ConfigureAwait(false);
                }
                catch (McpException) { }
            throw;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task SendAsync(JsonObject message, CancellationToken ct)
    {
        var bytes = Utf8.GetBytes(message.ToJsonString() + "\n");
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Yarım satır protokolü bozar; başlayan yazma iptal edilmez.
            await _output.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
            await _output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { throw new McpDisconnectedException(L.T("mcp.closed"), e); }
        finally { _writeGate.Release(); }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                JsonObject? m;
                try { m = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { continue; }
                if (m is null) continue;
                if (m["method"] is not null)
                {
                    if (m["id"] is { } rid) await ReplyAsync((string)m["method"]!, rid.DeepClone()).ConfigureAwait(false);
                    continue;
                }
                if (m["id"] is not JsonValue idValue || !idValue.TryGetValue<long>(out var id) || !_pending.TryRemove(id, out var tcs)) continue;
                if (m["error"] is JsonObject err) tcs.TrySetException(new McpException((string?)err["message"] ?? "JSON-RPC"));
                else tcs.TrySetResult(m["result"] as JsonObject ?? []);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or McpException) { }
        finally
        {
            _closed = true;
            foreach (var id in _pending.Keys)
                if (_pending.TryRemove(id, out var t)) t.TrySetException(new McpDisconnectedException(L.T("mcp.closed")));
            Closed?.Invoke();
        }
    }

    private Task ReplyAsync(string method, JsonNode id) => SendAsync(method == "ping"
        ? new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() }
        : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } }, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await _output.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAny(_loop, Task.Delay(500)).ConfigureAwait(false);
        _reader.Dispose();
    }
}
