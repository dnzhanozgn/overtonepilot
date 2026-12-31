using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Overtone.Pilot.Core.Audio;

/// <summary>Yalnız varsayılan çıkışa çalar. Giriş aygıtı veya sistem sesi açmaz; aygıt ilk Oynat'ta açılır.</summary>
public sealed class AbPlayer : IDisposable
{
    private WasapiOut? _out;
    public AbMixer? Mixer { get; private set; }
    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public event Action<Exception?>? Stopped;

    public void Load(AbClip a, AbClip? b, LoudnessMatch match)
    {
        var next = new AbMixer(a, b);
        next.SetMatch(match);
        Unload();
        Mixer = next;
    }

    public void Play()
    {
        if (Mixer is null) return;
        if (Mixer.Position >= Mixer.Duration - TimeSpan.FromMilliseconds(20)) Mixer.Position = TimeSpan.Zero;
        if (_out is null)
        {
            var o = new WasapiOut(AudioClientShareMode.Shared, 80);
            o.PlaybackStopped += (_, e) => Stopped?.Invoke(e.Exception);
            o.Init(Mixer.ToWaveProvider());
            _out = o;
        }
        _out.Play();
    }

    public void Pause() => _out?.Pause();

    public void Unload()
    {
        _out?.Dispose();
        _out = null;
        Mixer?.Dispose();
        Mixer = null;
    }

    public void Dispose() => Unload();
}
