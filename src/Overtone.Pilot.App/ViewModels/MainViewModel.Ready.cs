using System.Diagnostics;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.App.ViewModels;

/// <summary>Kullanıcı daha yazarken yapılabilecek okumalar. Gönderince yalnız setin güncel hâli yeniden sorulur.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Bu süreden eski okuma kullanılmaz; kullanıcı arada Live'da bir şey değiştirmiş olabilir.</summary>
    internal static readonly TimeSpan Fresh = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Again = TimeSpan.FromSeconds(8);

    private sealed record Contents(IReadOnlyDictionary<string, IReadOnlyList<ArrangementClip>> Clips, string Reference, string Music, bool Complete);
    private sealed record Reading(LiveGateway Gateway, string Tracks, long At, Task<Contents> Contents);
    private Reading? _reading;
    private long? _prepared;
    private TaskCompletionSource? _polled;

    partial void OnDraftChanged(string value) 
    {
        if (value.Length == 0 || IsBusy) return;
        _ = _s.Model.WarmAsync(_life.Token);
        Prepare();
    }

    /// <summary>Pencereye dönülünce ve yazmaya başlanınca çağrılır: klipleri ve araç listesini önden okur.</summary>
    public void Prepare()
    {
        if (IsBusy || _recording is not null || _capturing || Audio.IsMeasuring || _life.IsCancellationRequested) return;
        if (_prepared is { } p && Stopwatch.GetElapsedTime(p) < Again && _reading is not null) return;
        if (_s.Connection is not { Gateway: { } g, Snapshot: { } n, Session: { } s } || !HasModel) return;
        _prepared = Stopwatch.GetTimestamp();
        _reading = new(g, Mark(n), _prepared.Value, ReadContentsAsync(g, n, s.BeatsPerBar, _life.Token));
    }

    private static string Mark(Snapshot n) => n.Scope + "|" + string.Join('|', n.Tracks.Select(t => $"{t.Id}:{t.SessionClips}"));

    private async Task<(IReadOnlyDictionary<string, IReadOnlyList<ArrangementClip>> Clips, string Reference, string Music)> ContentsAsync(CancellationToken ct)
    {
        // Live yeni açıldıysa sıradaki yoklama beklenmez; Pilot projeyi görmeden konuşmaz. Kapalıysa hiç beklenmez.
        if (_s.Connection.Session is null && !BridgeListening()) return (new Dictionary<string, IReadOnlyList<ArrangementClip>>(), "", "");
        var ready = _reading;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            if (await _s.Connection.RefreshAsync(limit.Token) && _s.Connection is { Gateway: { } g, Snapshot: { } n, Session: { } s })
            {
                var c = ready is not null && ReferenceEquals(ready.Gateway, g) && ready.Tracks == Mark(n) && Stopwatch.GetElapsedTime(ready.At) < Fresh ? await ready.Contents.WaitAsync(limit.Token) : null;
                if (c is not { Complete: true }) c = await ReadContentsAsync(g, n, s.BeatsPerBar, ct);
                ct.ThrowIfCancellationRequested();
                return (c.Clips, c.Reference, c.Music);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { _s.Log.Write("gather: süre doldu"); }
        return (new Dictionary<string, IReadOnlyList<ArrangementClip>>(), "", "");
    }

    /// <summary>Hata vermez. Eksik kalanı model kendisi okuyabilir.</summary>
    private async Task<Contents> ReadContentsAsync(LiveGateway g, Snapshot n, double beatsPerBar, CancellationToken ct)
    {
        var clips = new Dictionary<string, IReadOnlyList<ArrangementClip>>();
        string reference = "", music = "";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            reference = await _assistant.ReferenceAsync(g, limit.Token).ConfigureAwait(false);
            foreach (var t in n.Tracks.Take(60)) clips[t.Id] = await g.GetArrangementAsync(t.Index, limit.Token).ConfigureAwait(false);
            music = await _assistant.MusicAsync(g, n, beatsPerBar, limit.Token).ConfigureAwait(false);
            return new(clips, reference, music, true);
        }
        catch (Exception e)
        {
            _s.Log.Write("gather: " + e.GetType().Name);
            return new(clips, reference, music, false);
        }
    }

    /// <summary>Uygulama açılır açılmaz yazılan ilk ileti, kurulmakta olan bağlantıyı bekler; yoksa Pilot projeyi görmeden konuşurdu.</summary>
    private async Task<bool> ConnectedAsync()
    {
        if (_s.Connection.Session is not null || _polled is not { Task.IsCompleted: false } first || !BridgeListening()) return true;
        var go = false;
        await RunAsync("", async ct => { Think(L.T("ui.connecting")); await first.Task.WaitAsync(ct); go = true; });
        return go;
    }
}
