using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Overtone.Pilot.Core.Mcp;

/// <summary>Okuyan araçların başarılı yanıtını saklar. Bir şey yazılırsa saklananların hepsi atılır.</summary>
public sealed class FrozenReads(IToolClient inner) : IToolClient
{
    private readonly ConcurrentDictionary<string, JsonObject> _seen = new();

    public ServerIdentity? Server => inner.Server;
    public IReadOnlyDictionary<string, ToolDefinition> Tools => inner.Tools;

    public async Task<ToolResult> CallAsync(string tool, JsonObject arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (!inner.Tools.TryGetValue(tool, out var d) || !d.ReadOnly) { _seen.Clear(); return await inner.CallAsync(tool, arguments, timeout, ct).ConfigureAwait(false); }
        var key = tool + arguments.ToJsonString();
        if (_seen.TryGetValue(key, out var known)) return new((JsonObject)known.DeepClone(), null);
        var r = await inner.CallAsync(tool, arguments, timeout, ct).ConfigureAwait(false);
        if (!r.IsError) _seen[key] = (JsonObject)r.Data.DeepClone();
        return r;
    }
}
