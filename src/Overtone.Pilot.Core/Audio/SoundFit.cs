using NAudio.Wave;

namespace Overtone.Pilot.Core.Audio;

/// <summary>Projeye konacak dosya, başlayacağı vuruş ve loop'un tam ölçüye oturup oturmadığı.</summary>
public sealed record PlacedSound(string Path, double Beat, bool Looped);

/// <summary>
/// İndirilen sesi projedeki yerine hazırlar. Loop tek dosyada, her tekrarı kendi vuruşundan başlatarak uzatılır; böylece tekrarlar zamanla kaymaz.
/// İndirilen dosya olduğu gibi kalır, gerekiyorsa yanına yenisi yazılır. Arayüz iş parçacığında çağrılmaz.
/// </summary>
public static class SoundFit
{
    /// <summary>Loop ölçüden en çok bu kadar uzun olabilir; fazlası bir sonraki tekrarın altında kesilir.</summary>
    private const double Longer = 0.03;
    /// <summary>Kısa kalan loop'un bırakacağı duyulmayan boşluk, saniye.</summary>
    private const double Gap = 0.03;

    public static PlacedSound Prepare(string path, bool loop, double beat, bool atEnd, double? until, double tempo, double beatsPerBar)
    {
        var perBeat = 60 / tempo;
        float[] audio;
        WaveFormat format;
        using (var r = AudioFiles.Open(path))
        {
            var s = r.ToSampleProvider();
            format = s.WaveFormat;
            var all = new List<float>();
            var buffer = new float[format.SampleRate * format.Channels];
            for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0 && all.Count < 600L * buffer.Length;) all.AddRange(buffer.AsSpan(0, n));
            audio = [.. all];
        }
        var frames = audio.Length / format.Channels;
        var seconds = (double)frames / format.SampleRate;

        if (atEnd)
        {
            var start = beat - seconds / perBeat;
            if (start >= 0) return new(path, start, false);
            // Parçanın başına sığmayan kısım baştan kesilir; sesin sonu yerinde kalır.
            var keep = (int)(beat * perBeat * format.SampleRate);
            return keep < 1 ? new(path, 0, false) : new(Write(path, "kesik", format, audio[((frames - keep) * format.Channels)..]), 0, false);
        }
        if (!loop) return new(path, beat, false);

        var barSeconds = beatsPerBar * perBeat;
        var bars = Math.Round(seconds / barSeconds);
        var step = bars * barSeconds;
        if (bars < 1 || seconds > step * (1 + Longer) || seconds < step - Gap) return new(path, beat, false);
        var total = Math.Max(step, until is { } u && u > beat ? (u - beat) * perBeat : step);
        var length = (int)(Math.Min(total, 1200) * format.SampleRate);
        var output = new float[length * format.Channels];
        for (var i = 0; ; i++)
        {
            var at = (int)Math.Round(i * step * format.SampleRate);
            if (at >= length) break;
            var next = Math.Min(length, (int)Math.Round((i + 1) * step * format.SampleRate));
            Array.Copy(audio, 0, output, at * format.Channels, Math.Min(frames, next - at) * format.Channels);
        }
        // Tekrarın ortasında biten loop tık sesi bırakmasın.
        var fade = Math.Min(length, format.SampleRate / 200);
        if (Math.Abs(total / step - Math.Round(total / step)) > 1e-6)
            for (var f = 0; f < fade; f++) for (var c = 0; c < format.Channels; c++) output[(length - 1 - f) * format.Channels + c] *= (float)f / fade;
        return new(Write(path, $"{length / (double)format.SampleRate / barSeconds:0.##} bar", format, output), beat, true);
    }

    private static string Write(string source, string what, WaveFormat format, float[] audio)
    {
        var stem = Path.Combine(Path.GetDirectoryName(source)!, $"{Path.GetFileNameWithoutExtension(source)} {what}");
        // Projede kullanılan eski dosyanın üstüne yazılmaz.
        var path = stem + ".wav";
        for (var i = 2; File.Exists(path); i++) path = $"{stem} {i}.wav";
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels));
        w.WriteSamples(audio, 0, audio.Length);
        return path;
    }
}
