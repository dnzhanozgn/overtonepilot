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
public sealed class McpAudioAnalysis(Func<LiveGateway?> gateway) : IAudioAnalysis
{
    public const double DefaultSeconds = 30, MaxSeconds = 120, MaxStart = 3600;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(150);

    private LiveGateway Gateway => gateway() ?? throw new InvalidOperationException(L.T("measure.noServer"));

    public async Task<AudioReport> AnalyzeAsync(string path, double startSeconds, double seconds, CancellationToken ct)
    {
        Check(seconds);
        return WithLength(AudioReport.Parse(await Gateway.CallAsync("analyze_audio_file", new() { ["path"] = path, ["start_seconds"] = startSeconds, ["max_seconds"] = seconds }, Timeout, ct).ConfigureAwait(false)), path);
    }

    public async Task<AudioComparison> CompareAsync(string a, string b, double startA, double startB, double seconds, CancellationToken ct)
    {
        Check(seconds);
        var c = AudioComparison.Parse(await Gateway.CallAsync("compare_audio_files", new() { ["path_a"] = a, ["path_b"] = b, ["start_seconds_a"] = startA, ["start_seconds_b"] = startB, ["max_seconds"] = seconds }, Timeout, ct).ConfigureAwait(false));
        return c with { A = WithLength(c.A, a), B = WithLength(c.B, b) };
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
