using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Audio;

/// <summary>Dinleme modeline giden kopya: yalnız istenen aralık, tek kanal, 16 bit WAV. Kaynak dosyaya dokunulmaz.</summary>
/// <param name="Silent">Aralıkta ses yok. Böyle bir kopya hiç gönderilmez.</param>
public sealed record ListeningClip(byte[] Wav, double StartSeconds, double Seconds, int SampleRate, bool Silent)
{
    /// <summary>İstek, metinle birlikte 20 MB'ı aşamaz; base64 sesi üçte bir büyütür.</summary>
    public const int MaxBytes = 13_000_000;
    /// <summary>En düşük örnekleme hızında sığan süre. İki kayıt birlikte dinletilirse bunu paylaşırlar.</summary>
    public const double MaxSeconds = 400;
    private static readonly int[] Rates = [48000, 44100, 32000, 24000, 16000];
    private const float Floor = 0.0003f; // yaklaşık -70 dBFS

    public static ListeningClip Make(string path, double start, double seconds, int share = 1, double gainDb = 0, CancellationToken ct = default)
    {
        using var reader = AudioFiles.OpenPatiently(path, ct);
        var total = reader.TotalTime.TotalSeconds;
        if (start < 0 || start >= total) throw new InvalidOperationException(L.T("listen.badRange"));
        seconds = Math.Min(Math.Min(seconds, total - start), MaxSeconds / share);
        if (seconds <= 0) throw new InvalidOperationException(L.T("listen.badRange"));

        ISampleProvider mono = new Mono(reader.ToSampleProvider());
        var source = mono.WaveFormat.SampleRate;
        var rate = Rates.FirstOrDefault(r => r <= source && r * 2 * seconds <= MaxBytes / share, Math.Min(source, Rates[^1]));
        mono = new OffsetSampleProvider(mono) { SkipOver = TimeSpan.FromSeconds(start), Take = TimeSpan.FromSeconds(seconds) };
        if (rate != source) mono = new WdlResamplingSampleProvider(mono, rate);

        var gain = (float)Math.Pow(10, gainDb / 20);
        using var memory = new MemoryStream();
        var written = 0L;
        var peak = 0f;
        using (var w = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(memory), new WaveFormat(rate, 16, 1)))
        {
            var buffer = new float[rate];
            for (int n; (n = mono.Read(buffer, 0, buffer.Length)) > 0; written += n)
            {
                ct.ThrowIfCancellationRequested();
                for (var i = 0; i < n; i++)
                {
                    peak = Math.Max(peak, Math.Abs(buffer[i]));
                    buffer[i] = Math.Clamp(buffer[i] * gain, -1f, 1f);
                }
                w.WriteSamples(buffer, 0, n);
            }
        }
        return new(memory.ToArray(), start, (double)written / rate, rate, peak < Floor);
    }

    private sealed class Mono(ISampleProvider source) : ISampleProvider
    {
        private float[] _all = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            var channels = source.WaveFormat.Channels;
            if (_all.Length < count * channels) _all = new float[count * channels];
            var frames = source.Read(_all, 0, count * channels) / channels;
            for (var i = 0; i < frames; i++)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++) sum += _all[i * channels + c];
                buffer[offset + i] = sum / channels;
            }
            return frames;
        }
    }
}
