using System.Text.Json.Nodes;

namespace Overtone.Pilot.Core.Mcp;

public sealed record ToolDefinition(string Name, string Description, JsonObject InputSchema, bool ReadOnly);

public sealed record ServerIdentity(string Name, string Version, string Protocol);

public sealed record ToolError(string Type, string Message, string? OperationId = null, bool? MayHaveApplied = null, JsonObject? Details = null);

public sealed record ToolResult(JsonObject Data, ToolError? Error)
{
    public bool IsError => Error is not null;
}

/// <summary>DAW bağlantısının test edilebilir sınırı. Üretimde MCP stdio, testte sahte Live kullanılır.</summary>
public interface IToolClient
{
    ServerIdentity? Server { get; }
    IReadOnlyDictionary<string, ToolDefinition> Tools { get; }
    Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct);
}

public class McpException(string message, Exception? inner = null) : Exception(message, inner);
/// <summary>Bağlantı koptu. Süren bir yazmanın sonucu bilinmiyor.</summary>
public sealed class McpDisconnectedException(string message, Exception? inner = null) : McpException(message, inner);
/// <summary>Yanıt süresinde gelmedi. İşlem yine de uygulanmış olabilir.</summary>
public sealed class McpTimeoutException(string message) : McpException(message);
public sealed class ToolUnavailableException(string message) : McpException(message);
public sealed class ToolArgumentException(string message) : McpException(message);
