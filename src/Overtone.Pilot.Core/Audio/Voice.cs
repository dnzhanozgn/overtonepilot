using NAudio.Wave;

namespace Overtone.Pilot.Core.Audio;

/// <summary>Mikrofon. Yalnız kullanıcı düğmeye basınca açılır, dönen nesne kapatılınca hemen bırakılır.</summary>
public interface IMicrophone
{
    /// <param name="heard">16 bit, tek kanal, <see cref="VoiceCapture.Rate"/> hızında örnekler. Arka plan iş parçacığından gelir.</param>
    /// <param name="lost">Mikrofon kendiliğinden kapandı; örneğin kablosu çıktı.</param>
    IDisposable Open(Action<ReadOnlyMemory<byte>> heard, Action lost);
}

public sealed class MicrophoneException(Exception inner) : Exception(inner.Message, inner);

/// <summary>Windows'ta seçili mikrofon.</summary>
public sealed class WindowsMicrophone : IMicrophone
{
    public IDisposable Open(Action<ReadOnlyMemory<byte>> heard, Action lost)
    {
        var w = new WaveInEvent { WaveFormat = new(VoiceCapture.Rate, 16, 1), BufferMilliseconds = 50 };
        var closed = 0;
        w.DataAvailable += (_, e) => { if (Volatile.Read(ref closed) == 0) heard(e.Buffer.AsMemory(0, e.BytesRecorded)); };
        w.RecordingStopped += (_, _) => { var mine = Volatile.Read(ref closed) != 0; w.Dispose(); if (!mine) lost(); };
        try { w.StartRecording(); }
        catch (Exception e) when (e is NAudio.MmException or InvalidOperationException) { w.Dispose(); throw new MicrophoneException(e); }
        return new Closer(() => { if (Interlocked.Exchange(ref closed, 1) == 0) w.StopRecording(); });
    }

    private sealed class Closer(Action close) : IDisposable { public void Dispose() => close(); }
}

/// <summary>
/// Konuşmanın başladığını ve bittiğini ses düzeyinden anlar. Eşik, duyulan en sessiz ana göre kurulur; böylece odanın uğultusu konuşma sayılmaz.
/// Arkada sürekli müzik çalıyorsa bitişi anlayamaz; o zaman kullanıcı düğmeye yeniden basar.
/// </summary>
public sealed class SpeechGate
{
    public const double FrameSeconds = 0.05, Pause = 1.6, Patience = 8, Limit = 60;
    private const double Above = 9, Quietest = -65, Floor = -52;
    private const int Least = 3;
    private readonly List<double> _levels = [];
    private double _smooth = double.NaN, _min = 0;
    private bool _running;

    public bool Spoke { get; private set; }
    public double Seconds => _levels.Count * FrameSeconds;

    /// <returns>Kaydın bitmesi gerekiyorsa nedeni.</returns>
    public VoiceEnd? Add(double db)
    {
        // Sürücü açılırken gönderilen sıfırlar odanın sessizliği değildir; eşik onlara göre kurulursa uğultu konuşma sanılır.
        _running |= db > -90;
        db = Math.Clamp(db, Quietest, 0);
        if (_running)
        {
            _smooth = double.IsNaN(_smooth) ? db : _smooth + (db - _smooth) * 0.5;
            _min = Math.Min(_min, _smooth);
        }
        _levels.Add(db);
        // En sessiz an sonradan da bulunabilir: kullanıcı düğmeye basar basmaz konuştuysa eşik geriye dönük düzelir.
        var line = Math.Max(_min + Above, Floor);
        int loud = 0, last = -1;
        for (var i = 0; i < _levels.Count; i++) if (_levels[i] > line) { loud++; last = i; }
        Spoke = loud >= Least;
        if (Spoke && (_levels.Count - 1 - last) * FrameSeconds >= Pause) return VoiceEnd.Finished;
        if (Seconds >= Limit) return Spoke ? VoiceEnd.Limit : VoiceEnd.Nothing;
        return !Spoke && Seconds >= Patience ? VoiceEnd.Nothing : null;
    }
}

/// <summary>Finished: konuşma bitti. Nothing: konuşan olmadı. Muted: mikrofon tam sessiz. Limit: süre doldu. Lost: mikrofon kapandı.</summary>
public enum VoiceEnd { Finished, Nothing, Muted, Limit, Lost }

public sealed record VoiceTake(byte[] Wav, double Seconds, VoiceEnd End);

/// <summary>Tek bir konuşmayı belleğe alır. Diske hiçbir şey yazılmaz.</summary>
public static class VoiceCapture
{
    public const int Rate = 16000;
    private const int Frame = (int)(Rate * SpeechGate.FrameSeconds);

    /// <param name="level">0 ile 1 arası düzey; arka plan iş parçacığından gelir.</param>
    /// <param name="finish">Kullanıcı bitirdi, söyledikleri kullanılacak.</param>
    /// <param name="cancel">Kullanıcı vazgeçti, kayıt atılır.</param>
    public static async Task<VoiceTake> ListenAsync(IMicrophone mic, Action opened, Action<double> level, CancellationToken finish, CancellationToken cancel)
    {
        var gate = new SpeechGate();
        var all = new List<short>(Rate * 10);
        var done = new TaskCompletionSource<VoiceEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = new object();
        var (used, loudest) = (0, 0);

        void Heard(ReadOnlyMemory<byte> data)
        {
            double? shown = null;
            lock (key)
            {
                if (done.Task.IsCompleted) return;
                foreach (var x in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(data.Span)) { all.Add(x); loudest = Math.Max(loudest, Math.Abs((int)x)); }
                for (; all.Count - used >= Frame; used += Frame)
                {
                    var sum = 0.0;
                    for (var i = used; i < used + Frame; i++) sum += (double)all[i] * all[i];
                    var db = 10 * Math.Log10(Math.Max(sum / Frame, 1e-3) / (32768.0 * 32768.0));
                    shown = Math.Clamp((db + 55) / 40, 0, 1);
                    if (gate.Add(db) is { } end) { done.TrySetResult(end); break; }
                }
            }
            if (shown is { } s) level(s);
        }

        // Sürücünün açılması, özellikle Bluetooth'ta, arayüzü bekletebilir.
        var open = await Task.Run(() => mic.Open(Heard, () => done.TrySetResult(VoiceEnd.Lost)), CancellationToken.None).ConfigureAwait(false);
        VoiceEnd how;
        try
        {
            cancel.ThrowIfCancellationRequested();
            opened();
            using var a = finish.Register(() => done.TrySetResult(VoiceEnd.Finished));
            using var b = cancel.Register(() => done.TrySetCanceled(cancel));
            how = await done.Task.ConfigureAwait(false);
        }
        finally { open.Dispose(); }
        short[] samples;
        lock (key) samples = [.. all];
        // İzin verilmeyen ya da kapatılmış mikrofon hata vermez, yalnız sıfır gönderir.
        if (loudest <= 2 && how != VoiceEnd.Lost) how = VoiceEnd.Muted;
        using var memory = new MemoryStream();
        using (var w = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(memory), new WaveFormat(Rate, 16, 1))) w.WriteSamples(samples, 0, samples.Length);
        return new(memory.ToArray(), (double)samples.Length / Rate, how);
    }
}
