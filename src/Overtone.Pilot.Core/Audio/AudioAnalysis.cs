using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Audio;

/// <param name="MaxTruePeak">Taranan bölümlerin en yükseği. Tepe değeri için bu geçerlidir, LUFS için değildir.</param>
public sealed record FileScan(IReadOnlyList<AudioReport> Sections, double? MaxTruePeak, double? LowestLufs, double? HighestLufs, bool CoversWholeFile);

public interface IAudioAnalysis
{
    Task<AudioReport> AnalyzeAsync(string path, double startSeconds, double seconds, CancellationToken ct);
    Task<AudioComparison> CompareAsync(string a, string b, double startA, double startB, double seconds, CancellationToken ct);
    Task<FileScan> ScanAsync(string path, IProgress<double>? progress, CancellationToken ct);
}

/// <summary>Ölçümler MCP sunucusunda yerel olarak yapılır; Live'ın açık olması gerekmez.</summary>
/// <param name="wavOnly">Pilot'la gelen sunucu yalnız WAV okur; öbür biçimlerin ölçülecek bölümü önce WAV'a çevrilir.</param>
public sealed class McpAudioAnalysis(Func<LiveGateway?> gateway, Func<bool>? wavOnly = null) : IAudioAnalysis
{
    public const double DefaultSeconds = 30, MaxSeconds = 120, MaxStart = 3600;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(150);

    private LiveGateway Gateway => gateway() ?? throw new InvalidOperationException(L.T("measure.noServer"));

    public async Task<AudioReport> AnalyzeAsync(string path, double startSeconds, double seconds, CancellationToken ct)
    {
        Check(seconds);
        using var w = await WindowAsync(path, startSeconds, seconds, ct).ConfigureAwait(false);
        return w.Place(AudioReport.Parse(await Gateway.CallAsync("analyze_audio_file", new() { ["path"] = w.Path, ["start_seconds"] = w.Start, ["max_seconds"] = seconds }, Timeout, ct).ConfigureAwait(false)));
    }

    public async Task<AudioComparison> CompareAsync(string a, string b, double startA, double startB, double seconds, CancellationToken ct)
    {
        Check(seconds);
        using var x = await WindowAsync(a, startA, seconds, ct).ConfigureAwait(false);
        using var y = await WindowAsync(b, startB, seconds, ct).ConfigureAwait(false);
        var c = AudioComparison.Parse(await Gateway.CallAsync("compare_audio_files", new() { ["path_a"] = x.Path, ["path_b"] = y.Path, ["start_seconds_a"] = x.Start, ["start_seconds_b"] = y.Start, ["max_seconds"] = seconds }, Timeout, ct).ConfigureAwait(false));
        return c with { A = x.Place(c.A), B = y.Place(c.B) };
    }

    private Task<Window> WindowAsync(string path, double start, double seconds, CancellationToken ct) =>
        wavOnly?.Invoke() == true && !AudioFiles.IsPlainWave(path) ? Task.Run(() => new Window(path, AudioFiles.ExtractWave(path, start, seconds, ct), start), ct) : Task.FromResult(new Window(path, null, start));

    /// <summary>Ölçülecek bölüm: dosyanın kendisi ya da yalnız o bölümün geçici WAV kopyası.</summary>
    private sealed class Window(string source, string? copy, double start) : IDisposable
    {
        public string Path => copy ?? source;
        public double Start => copy is null ? start : 0;
        // Geçici kopyanın süresi ve başlangıcı değil, asıl dosyanınkiler bildirilir.
        public AudioReport Place(AudioReport r) => WithLength(copy is null ? r : r with { StartSeconds = start, FileSeconds = null }, source);
        public void Dispose() { if (copy is not null) try { File.Delete(copy); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Sunucu tam sayı PCM dışındaki dosyalarda (32-bit float WAV gibi) süreyi bildirmez; o zaman dosyadan okunur.</summary>
    private static AudioReport WithLength(AudioReport r, string path)
    {
        var length = r.FileSeconds ?? AudioFiles.Seconds(path);
        return r with { FileSeconds = length, Partial = r.Partial || r.StartSeconds > 0 || length is { } l && r.AnalyzedSeconds < l - Slack };
    }

    private const double Slack = 0.05;

    public async Task<FileScan> ScanAsync(string path, IProgress<double>? progress, CancellationToken ct)
    {
        var list = new List<AudioReport>();
        double position = 0;
        while (true)
        {
            var r = await AnalyzeAsync(path, position, MaxSeconds, ct).ConfigureAwait(false);
            list.Add(r);
            if (r.AnalyzedSeconds <= 0) break;
            position = r.StartSeconds + r.AnalyzedSeconds;
            // Süre bilinmiyorsa dosyanın tamamının tarandığı söylenmez.
            if (r.FileSeconds is not { } total || position >= total - Slack || position > MaxStart) break;
            progress?.Report(Math.Min(1, position / total));
        }
        var whole = list[^1].FileSeconds is { } end ? position >= end - Slack : list.Count == 1 && !list[0].Partial;
        return new(list, list.Max(r => r.TruePeak), list.Min(r => r.Lufs), list.Max(r => r.Lufs), whole);
    }

    private static void Check(double seconds)
    {
        if (seconds is not (> 0 and <= MaxSeconds)) throw new ArgumentOutOfRangeException(nameof(seconds), L.F("measure.limit", MaxSeconds));
    }
}
