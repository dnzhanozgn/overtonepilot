using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Audio;

public sealed record AbClip(string Path, double StartSeconds = 0);

/// <summary>
/// İki dosyayı aynı anda ilerletir ve aralarında kısa çapraz geçiş yapar; geçişte konum değişmez.
/// Eşleme kazancı yalnız bu dinleme yolundadır.
/// </summary>
public sealed class AbMixer : ISampleProvider, IDisposable
{
    private const double FadeSeconds = 0.015;
    private readonly Lane _a;
    private readonly Lane? _b;
    private readonly Lock _gate = new();
    private readonly float _step;
    private float _mix, _gainA = 1, _gainB = 1, _targetA = 1, _targetB = 1;
    private bool _playB;
    private float[] _bufferB = [];
    private long _frame;

    public AbMixer(AbClip a, AbClip? b)
    {
        _a = new Lane(a, 0);
        try { _b = b is null ? null : new Lane(b, _a.Rate); }
        catch { _a.Dispose(); throw; }
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_a.Rate, 2);
        Duration = TimeSpan.FromSeconds(Math.Min(_a.Seconds, _b?.Seconds ?? double.MaxValue));
        _step = (float)(1 / (FadeSeconds * _a.Rate));
    }

    public WaveFormat WaveFormat { get; }
    public TimeSpan Duration { get; }
    public bool HasB => _b is not null;
    public bool PlayingB { get { lock (_gate) return _playB; } set { lock (_gate) _playB = value && _b is not null; } }

    public TimeSpan Position
    {
        get { lock (_gate) return TimeSpan.FromSeconds((double)_frame / WaveFormat.SampleRate); }
        set
        {
            lock (_gate)
            {
                var t = Math.Clamp(value.TotalSeconds, 0, Duration.TotalSeconds);
                _a.Seek(t);
                _b?.Seek(t);
                _frame = (long)(t * WaveFormat.SampleRate);
            }
        }
    }

    public void SetMatch(LoudnessMatch match)
    {
        // Eşleme hiçbir zaman yükseltmez.
        lock (_gate)
        {
            _targetA = match.Available ? (float)Math.Pow(10, Math.Min(0, match.GainADb) / 20) : 1;
            _targetB = match.Available ? (float)Math.Pow(10, Math.Min(0, match.GainBDb) / 20) : 1;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            var left = (long)(Duration.TotalSeconds * WaveFormat.SampleRate) - _frame;
            var frames = (int)Math.Min(count / 2, Math.Max(0, left));
            if (frames == 0) return 0;
            var n = frames * 2;
            Fill(_a, buffer, offset, n);
            if (_b is not null)
            {
                if (_bufferB.Length < n) _bufferB = new float[n];
                Fill(_b, _bufferB, 0, n);
            }
            var target = _playB ? 1f : 0f;
            for (var i = 0; i < n; i += 2)
            {
                _mix = Approach(_mix, target);
                _gainA = Approach(_gainA, _targetA);
                _gainB = Approach(_gainB, _targetB);
                for (var c = 0; c < 2; c++)
                {
                    var a = buffer[offset + i + c] * _gainA;
                    buffer[offset + i + c] = _b is null ? a : a * (1 - _mix) + _bufferB[i + c] * _gainB * _mix;
                }
            }
            _frame += frames;
            return n;
        }
    }

    private float Approach(float value, float target) => value < target ? Math.Min(target, value + _step) : Math.Max(target, value - _step);

    private static void Fill(Lane lane, float[] buffer, int offset, int count)
    {
        var done = 0;
        while (done < count && lane.Samples.Read(buffer, offset + done, count - done) is var n and > 0) done += n;
        Array.Clear(buffer, offset + done, count - done);
    }

    public void Dispose()
    {
        _a.Dispose();
        _b?.Dispose();
    }

    private sealed class Lane : IDisposable
    {
        private readonly WaveStream _reader;
        private readonly double _start;

        public Lane(AbClip clip, int rate)
        {
            _reader = AudioFiles.Open(clip.Path);
            _start = Math.Clamp(clip.StartSeconds, 0, _reader.TotalTime.TotalSeconds);
            Rate = rate == 0 ? _reader.WaveFormat.SampleRate : rate;
            Seconds = _reader.TotalTime.TotalSeconds - _start;
            Seek(0);
        }

        public int Rate { get; }
        public double Seconds { get; }
        public ISampleProvider Samples { get; private set; } = null!;

        public void Seek(double seconds)
        {
            var bytes = (long)((_start + seconds) * _reader.WaveFormat.SampleRate) * _reader.WaveFormat.BlockAlign;
            _reader.Position = Math.Min(bytes, _reader.Length);
            // Yeniden örnekleyicinin geçmişi eski konuma ait, zincir baştan kurulur.
            var s = _reader.ToSampleProvider();
            if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
            else if (s.WaveFormat.Channels > 2) s = new MultiplexingSampleProvider([s], 2);
            Samples = s.WaveFormat.SampleRate == Rate ? s : new WdlResamplingSampleProvider(s, Rate);
        }

        public void Dispose() => _reader.Dispose();
    }
}

internal static class AudioFiles
{
    /// <summary>Live kaydı bitirdiği dosyayı bir süre yazmaya açık tutabilir; okuma buna izin vererek açılır.</summary>
    private sealed class SharedWave : WaveFileReader
    {
        private readonly Stream _file;
        public SharedWave(string path) : this(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }
        private SharedWave(Stream file) : base(Checked(file)) => _file = file;

        // Başlık bozuksa taban sınıf kurulurken hata verir ve dosyayı açık bırakırdı.
        private static Stream Checked(Stream file)
        {
            try { using (new WaveFileReader(file)) { } file.Position = 0; return file; }
            catch { file.Dispose(); throw; }
        }

        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) _file.Dispose(); }
    }

    /// <summary>Az önce biten bir kaydı açar; Live dosyayı henüz bırakmadıysa kısa süre bekler. Arayüz iş parçacığında çağrılmaz.</summary>
    public static WaveStream OpenPatiently(string path, CancellationToken ct, double seconds = 5)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); ;)
        {
            try { return Open(path); }
            catch (Exception e) when (e is IOException and not (FileNotFoundException or DirectoryNotFoundException) && DateTime.UtcNow < until) { ct.WaitHandle.WaitOne(200); ct.ThrowIfCancellationRequested(); }
        }
    }

    public static WaveStream Open(string path)
    {
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            var w = new SharedWave(path);
            if (w.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat) return w;
            w.Dispose();
        }
        // Windows AIFF çözmez.
        if (Path.GetExtension(path).ToLowerInvariant() is ".aif" or ".aiff")
            try { return new AiffFileReader(path); }
            catch (Exception e) when (e is FormatException or ArgumentException or NotSupportedException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException(L.F("ab.cannotOpen", Path.GetFileName(path)), e); }
        try { return new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true }); }
        catch (System.Runtime.InteropServices.COMException e) { throw new InvalidDataException(L.F("ab.cannotOpen", Path.GetFileName(path)), e); }
    }

    /// <summary>Pilot'la gelen sunucunun doğrudan okuduğu WAV biçimleri.</summary>
    public static bool IsPlainWave(string path)
    {
        if (!Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)) return false;
        try { using var w = new SharedWave(path); return (w.WaveFormat.Encoding, w.WaveFormat.BitsPerSample) is (WaveFormatEncoding.Pcm or WaveFormatEncoding.Extensible, 16 or 24 or 32) or (WaveFormatEncoding.IeeeFloat, 32 or 64); }
        // Bozuk dosyanın ne olduğunu sunucu söyler.
        catch (Exception e) when (e is IOException or FormatException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Dosyanın bir bölümünü geçici bir 32 bit WAV'a çözer. Dosyayı çağıran siler.</summary>
    public static string ExtractWave(string path, double start, double seconds, CancellationToken ct)
    {
        using var r = Open(path);
        r.CurrentTime = TimeSpan.FromSeconds(Math.Min(start, r.TotalTime.TotalSeconds));
        var from = r.ToSampleProvider();
        var f = from.WaveFormat;
        var copy = Path.Combine(Path.GetTempPath(), $"overtone-{Guid.NewGuid():N}.wav");
        try
        {
            using var w = new WaveFileWriter(copy, WaveFormat.CreateIeeeFloatWaveFormat(f.SampleRate, f.Channels));
            var buffer = new float[f.SampleRate * f.Channels];
            for (var left = (long)(seconds * f.SampleRate) * f.Channels; left > 0;)
            {
                ct.ThrowIfCancellationRequested();
                var n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n == 0) break;
                w.WriteSamples(buffer, 0, n);
                left -= n;
            }
            return copy;
        }
        catch { File.Delete(copy); throw; }
    }

    /// <summary>Dosya süresi. Okunamıyorsa null.</summary>
    public static double? Seconds(string path)
    {
        try { using var r = Open(path); return r.TotalTime.TotalSeconds; }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or System.Runtime.InteropServices.COMException) { return null; }
    }
}
