using System.Diagnostics;
using System.Text;
using Overtone.Pilot.Core.Infrastructure;

namespace Overtone.Pilot.Core.Mcp;

/// <summary>Pilot'un kendi sunucu süreci. Argümansız başlar; kapanışta yalnız bu süreç ve onun alt süreci sonlandırılır.</summary>
public sealed class McpServerProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly PilotLog _log;

    private McpServerProcess(Process process, PilotLog log)
    {
        _process = process;
        _log = log;
        Session = new McpSession(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
    }

    public McpSession Session { get; }
    public int ProcessId => _process.Id;

    public static McpServerProcess Start(string executable, PilotLog log)
    {
        var p = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
            },
        };
        // Pilot'la gelen sunucu taşınabilir bir Python'dur; kendi klasörüne dosya yazmaz.
        if (Live.LiveInstallation.IsBundled(executable)) foreach (var a in new[] { "-B", "-X", "utf8", "-c", "from ableton_live_mcp.server import main; main()" }) p.StartInfo.ArgumentList.Add(a);
        p.StartInfo.Environment["ABLETON_LOG_LEVEL"] = "WARNING";
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log.Write("mcp: " + e.Data); };
        p.Start();
        p.BeginErrorReadLine();
        log.Write($"mcp start pid={p.Id}");
        return new(p, log);
    }

    /// <summary>El sıkışma bitmeden vazgeçildi: sunucu Live'a henüz hiçbir şey göndermedi, toparlayacağı bir iş yok; kapanması beklenmez.</summary>
    public async Task AbandonAsync()
    {
        _log.Write($"mcp abandon pid={_process.Id}");
        try { _process.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        await DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        // stdin kapanınca sunucu süren kaydı temizler ve kendisi çıkar.
        await Session.DisposeAsync().ConfigureAwait(false);
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await _process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _log.Write($"mcp kill pid={_process.Id}");
            try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
        _process.Dispose();
    }
}
