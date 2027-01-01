using System.Net;
using System.Net.Sockets;
using System.Text;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Suno;

/// <summary>Tarayıcının giriş sonrası döndüğü geçici adres. Yalnız bu bilgisayardan ulaşılır, giriş bitince kapanır.</summary>
internal sealed class LoginCallback : IDisposable
{
    private readonly List<TcpListener> _listeners = [];
    private readonly CancellationTokenSource _closed = new();

    public LoginCallback()
    {
        // Tarayıcı "localhost" için önce ::1'e gidebilir; aynı port iki adreste de bizim olmalı.
        for (var i = 0; ; i++)
        {
            var four = new TcpListener(IPAddress.Loopback, 0);
            four.Start();
            var port = ((IPEndPoint)four.LocalEndpoint).Port;
            var six = new TcpListener(IPAddress.IPv6Loopback, port);
            try { six.Start(); _listeners.Add(six); }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable) { six.Dispose(); }
            catch (SocketException) when (i < 5) { six.Dispose(); four.Dispose(); continue; }
            _listeners.Add(four);
            Address = $"http://localhost:{port}/callback";
            return;
        }
    }

    public string Address { get; }

    /// <summary>Giriş kodunu, kullanıcı vazgeçtiyse null döndürür. Durum değeri tutmayan istekler yok sayılır.</summary>
    public async Task<string?> WaitAsync(string state, string issuer, CancellationToken ct)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var l in _listeners) _ = AcceptAsync(l, state, issuer, done);
        return await done.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task AcceptAsync(TcpListener listener, string state, string issuer, TaskCompletionSource<string?> done)
    {
        try
        {
            // Tarayıcı boş bağlantılar da açar; her biri ayrı ele alınır ki asıl istek beklemesin.
            while (!_closed.IsCancellationRequested) _ = AnswerAsync(await listener.AcceptTcpClientAsync(_closed.Token).ConfigureAwait(false), state, issuer, done);
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task AnswerAsync(TcpClient client, string state, string issuer, TaskCompletionSource<string?> done)
    {
        using var _ = client;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var stream = client.GetStream();
            var head = new StringBuilder();
            var buffer = new byte[4096];
            while (head.Length < 16_384 && !head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var n = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                if (n == 0) return;
                head.Append(Encoding.ASCII.GetString(buffer, 0, n));
            }
            var first = head.ToString().Split("\r\n", 2)[0].Split(' ');
            var parts = first.Length == 3 && first[0] == "GET" ? first[1].Split('?', 2) : [];
            var q = parts.Length == 2 && parts[0] == "/callback" ? Query(parts[1]) : null;
            if (q is null || q.GetValueOrDefault("state") != state || q.TryGetValue("iss", out var iss) && iss != issuer)
            {
                await WriteAsync(stream, "404 Not Found", "", limit.Token).ConfigureAwait(false);
                return;
            }
            var code = q.GetValueOrDefault("code") is { Length: > 0 } c && !q.ContainsKey("error") ? c : null;
            await WriteAsync(stream, "200 OK", L.T(code is null ? "suno.pageFailed" : "suno.pageDone"), limit.Token).ConfigureAwait(false);
            done.TrySetResult(code);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    private static Dictionary<string, string> Query(string text)
    {
        var q = new Dictionary<string, string>();
        foreach (var p in text.Split('&'))
        {
            var kv = p.Split('=', 2);
            q[kv[0]] = kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }
        return q;
    }

    private static async Task WriteAsync(NetworkStream stream, string status, string text, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(text.Length == 0 ? "" : $$"""
            <!doctype html><html lang="{{L.Language}}"><meta charset="utf-8"><title>Overtone Pilot</title>
            <style>body{margin:0;height:100vh;display:grid;place-content:center;justify-items:center;gap:20px;background:#191919;color:#fafafd;font:300 26px "Segoe UI Variable Display","Segoe UI",sans-serif;text-align:center}i{display:block;width:120px;height:2px;border-radius:2px;background:linear-gradient(90deg,#ff8100,#f31a98,#8b0df9)}</style>
            <i></i><div>{{WebUtility.HtmlEncode(text)}}</div></html>
            """);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"), ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _closed.Cancel();
        foreach (var l in _listeners) l.Dispose();
        _closed.Dispose();
    }
}
