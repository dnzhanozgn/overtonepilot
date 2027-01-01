namespace Overtone.Pilot.Mascot;

/// <summary>
/// Çalan parçanın vuruş konumu. Oynatıcıdan gelen son geçerli konum sabitlenir, aradaki süre tekdüze saatle ilerletilir;
/// böylece her karede Live'a sorulmaz. Tempo değişince, geri sarılınca ve loop dönünce yeniden sabitlenir.
/// </summary>
public sealed class BeatClock(Func<double> seconds)
{
    private double _beat, _at, _bpm;
    private (double Start, double Length)? _loop;

    public bool Playing { get; private set; }
    public bool HasBeat => Playing && _bpm > 0;

    /// <param name="age">Okumanın kaç saniye önceki ana ait olduğu.</param>
    /// <param name="slack">Bu kadar vuruşluk fark okuma gecikmesinden sayılır; hareket sıçramasın diye konum yeniden sabitlenmez.</param>
    public void Set(bool playing, double? beat, double bpm, (double Start, double Length)? loop = null, double age = 0, double slack = 0.12)
    {
        if (loop is { Length: <= 0 }) loop = null;
        if (!playing || beat is not { } b || !(bpm > 0) || !double.IsFinite(b + bpm)) { (Playing, _bpm) = (playing, 0); return; }
        var here = b + age * bpm / 60;
        if (HasBeat && _bpm == bpm && _loop == loop && Math.Abs(Now() - Wrap(here, b, loop)) <= slack) return;
        (Playing, _beat, _bpm, _at, _loop) = (true, b, bpm, seconds() - age, loop);
    }

    public double Now() => HasBeat ? Wrap(_beat + (seconds() - _at) * _bpm / 60, _beat, _loop) : double.NaN;

    // Loop dışından başlayan çalma sonuna gelince loop'a girmez; yalnız içindeyken döner.
    private static double Wrap(double beat, double from, (double Start, double Length)? loop) =>
        loop is { } l && from < l.Start + l.Length && beat >= l.Start + l.Length ? l.Start + (beat - l.Start) % l.Length : beat;
}

public static class MonoMood
{
    /// <summary>Öncelik sırası MONO.md'deki gibidir.</summary>
    public static MonoPose Decide(bool waiting, bool justReplied, bool typing, bool playing, bool hasBeat) =>
        waiting ? MonoPose.Thinking : justReplied ? MonoPose.Reply : typing ? MonoPose.Listening : playing ? hasBeat ? MonoPose.Dance : MonoPose.Listening : MonoPose.Idle;
}

/// <summary>Fiziksel piksellerle yer hesabı.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public PixelRect MoveInto(PixelRect area)
    {
        var x = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
        var y = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
        return new(x, y, x + Width, y + Height);
    }

    /// <summary>Balon kedinin geniş kalan yanında, alt kenarları hizalı durur.</summary>
    public PixelRect Beside(int width, int height, PixelRect area, int gap)
    {
        var x = Left - area.Left >= area.Right - Right ? Left - gap - width : Right + gap;
        return new PixelRect(x, Bottom - height, x + width, Bottom).MoveInto(area);
    }
}
