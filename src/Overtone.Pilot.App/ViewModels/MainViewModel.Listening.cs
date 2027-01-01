using System.IO;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.App.ViewModels;

/// <summary>Pilot'un kulağı. Dinle denince parçayı kendisi çalıp kaydeder; Gemini'ye yalnız tek kanala indirilmiş bir kopya gider.</summary>
public sealed partial class MainViewModel
{
    private sealed class Heard(string text) { public string Text => text; public bool Told; }
    private readonly List<Heard> _heard = [];
    /// <summary>Bu turda Pilot parçayı Live'da çalıp kaydedebilir mi. "Projeye dokunma" ve yalnız inceleme bunu kapatır.</summary>
    private bool _mayPlay;
    /// <summary>Dinlemek için Live'da kayıt sürüyor; bitmeden uygulama kapanmaz.</summary>
    private bool _capturing;
    /// <param name="Item">Kayıt alınamadıysa null; nedeni Why içindedir.</param>
    /// <param name="Offset">Kırpılamayan kayıtta bölümün dosyada başladığı saniye.</param>
    private sealed record Take(Core.Live.Section Section, AudioItem? Item, double? Offset, string Why);
    /// <summary>Bu turda çalınan bölümler; aynı bölüm, kayıt başarısız olsa da aynı turda iki kez çalınmaz.</summary>
    private readonly List<Take> _fresh = [];
    /// <summary>Arrangement'ın son klibinin bittiği vuruş; bölüm seçilmemişse parçanın tamamı kaydedilir.</summary>
    private double _songEnd;

    private string SourceId(AudioItem i) => $"S{Audio.Items.IndexOf(i) + 1}";

    /// <summary>Modelin elindeki sesleri ve dinlemenin açık olup olmadığını anlatır.</summary>
    private string ListeningText()
    {
        if (!_s.Listener.HasKey) return "kapalı: Gemini anahtarı yok, kullanıcı Bağlantılar'dan ekleyebilir";
        var head = $"açık: listen_audio, {_s.Settings.GeminiModel} modeline dinletir.{(Section is { } x ? $" Kullanıcı {x.Label} bölümünü seçti; kaynak ve ölçü vermezsen orası çalınıp dinlenir" : "")}{(_s.Settings.AskBeforeListening ? " Uygulama her dinlemede kullanıcıdan izin ister" : "")}";
        return Audio.Items.Count == 0 ? head + "\naçık ses yok"
            : head + "\nsesler: " + string.Join("; ", Audio.Items.Select(i => $"{SourceId(i)} {(i.Badge.Length > 0 ? i.Badge + " " : "")}{i.Label}{(i == Audio.Selected ? ", seçili" : "")}"));
    }

    private List<AudioItem> Pick(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return (Audio.Selected ?? Audio.Items.LastOrDefault()) is { } one ? [one] : [];
        return [.. names.Select(n => Audio.Items.FirstOrDefault(i => string.Equals(SourceId(i), n.Trim(), StringComparison.OrdinalIgnoreCase) || i.Badge.Length > 0 && string.Equals(i.Badge, n.Trim(), StringComparison.OrdinalIgnoreCase))).OfType<AudioItem>().Distinct().Take(2)];
    }

    /// <summary>Modelin dinleme isteği arka plandan gelir; kart ve izin arayüzde sorulur.</summary>
    private Task<(string Text, bool Heard)> ListenForModelAsync(ListenRequest q, CancellationToken ct)
    {
        var done = new TaskCompletionSource<(string, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _s.Ui(async () =>
        {
            try
            {
                // Durdur, izin kartı açıkken de turu keser.
                using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _work?.Token ?? CancellationToken.None);
                var (note, heard) = await HearAsync(q, both.Token);
                // Araç sonucu olarak gidiyor; ayrıca yinelenmesin.
                if (heard is not null) heard.Told = true;
                done.TrySetResult((note, heard is not null));
            }
            catch (OperationCanceledException) { done.TrySetCanceled(); }
            catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task;
    }

    private async Task<(string Note, Heard? Heard)> HearAsync(ListenRequest q, CancellationToken ct)
    {
        _unheard = null;
        if (!_s.Listener.HasKey) return ("Dinleme kapalı: Gemini anahtarı yok. Kullanıcı Bağlantılar'dan ekleyebilir. Duymuş gibi konuşma.", null);
        var (section, items) = (q.Sources.Count > 0 ? null : Asked(q), new List<AudioItem>());
        if (section is null)
        {
            items = Pick(q.Sources);
            if (items.Count == 0 && q.Sources.Count > 0) return ("Böyle bir ses yok. " + ListeningText(), null);
            if (items.Count == 0 && (section = Whole()) is null) return ("Açık ses yok, parçanın tamamı da tek seferde kaydedilemeyecek kadar uzun ya da boş. from_bar ve to_bar ile en çok beş dakikalık bir aralık ver.", null);
        }
        if (section is not null)
        {
            var take = await PlayAsync(section, ct);
            if (take.Item is not { } made) return (take.Why, null);
            (items, q) = ([made], q with { Start = take.Offset, Seconds = take.Offset is null ? null : section.Seconds(_s.Connection.Session?.Tempo ?? 120) });
        }
        // Önce ve sonra ancak ikisi de aynı müzikal aralıksa karşılaştırılır.
        if (items is [{ Role: AudioRole.Before } x, { Role: AudioRole.After } y] && !AudioViewModel.RangesAgree(x.Range, y.Range)) return ("A ve B aynı aralığı kapsamıyor, birlikte dinletilmedi.", null);

        var start = q.Start is { } at and >= 0 ? at : 0;
        var share = ListeningClip.MaxSeconds / items.Count;
        var match = items is [{ Role: AudioRole.Before }, { Role: AudioRole.After }] && Audio.Comparison is { Match.Available: true } c ? c.Match : null;
        Think(L.T("look.listenPrepare"));
        var sources = await Task.Run(() => items.Select((i, n) => new HeardSource(SourceId(i), i.Source, ListeningClip.Make(i.Path, start, q.Seconds is { } s and > 0 ? s : share, items.Count, n == 0 ? match?.GainADb ?? 0 : match?.GainBDb ?? 0, ct))).ToList(), ct);
        if (sources.FirstOrDefault(s => s.Clip.Silent) is { } quiet) { _unheard = L.T("listen.silent"); return ($"{quiet.Id} bu aralıkta sessiz, dinletilmedi. Başka bir aralık dene ya da kullanıcıya söyle.", null); }

        if (_s.Settings.AskBeforeListening)
        {
            StopThinking();
            var card = new ListenItem(string.Join(" + ", items.Select(i => i.Label)), sources.Sum(s => s.Clip.Seconds), _s.Settings.GeminiModel, q.Question);
            Add(card);
            var answer = await card.AskAsync(ct);
            if (answer == ListenAnswer.No) return ("Kullanıcı bu kez dinletmek istemedi. Duymadan, bunu belli ederek yanıtla; yeniden isteme.", null);
            if (answer == ListenAnswer.Always) { _s.Settings.AskBeforeListening = false; SaveSettings(); }
        }
        Think(L.F("look.listen", items[0].Label));
        var h = await _s.Listener.ListenAsync([.. sources.Select(s => s.Clip)], HeardText.Context(q.Question, sources, match is not null), L.Languages.First(l => l.Code == L.Language).Name, ct);
        var heard = new Heard(HeardText.For(h, sources, q.Question, _s.Connection.Session?.BeatsPerBar ?? 4));
        _heard.Add(heard);
        return (heard.Text, heard);
    }

    /// <summary>Kullanıcı sesi kendisi dinletir; Pilot duyduklarını yorumlar.</summary>
    [RelayCommand]
    private Task LetListenAsync() => ListenAndTellAsync(new((Audio.Selected ?? Audio.Items.LastOrDefault()) is { } i ? [SourceId(i)] : [], null, null, ""));

    /// <summary>Seçili bölümü Live'da çalar, dinler ve anlatır.</summary>
    [RelayCommand]
    private Task ListenSectionAsync() => ListenAndTellAsync(new([], null, null, ""));

    private async Task ListenAndTellAsync(ListenRequest q)
    {
        if (IsBusy) { Say(TextKind.Note, L.T("ui.waitOrStop")); return; }
        if (!_s.Listener.HasKey)
        {
            Add(new ChoiceItem(L.T("ui.listenNoKey"), [new(L.T("ui.listenAddKey"), "", async () => { OpenLinks(); if (_s.Listener.HasKey) await ListenAndTellAsync(q); })]));
            return;
        }
        Heard? heard = null;
        await RunAsync("", async ct =>
        {
            Think(L.T("look.listenPrepare"));
            _mayPlay = true;
            _fresh.Clear();
            (var note, heard) = await HearAsync(q, ct);
            StopThinking();
            if (heard is null) { if (_unheard is { } why) Say(TextKind.Note, why); return; }
            var read = new ReadItem(L.T("ui.heardBy"));
            read.Add(new("listen_audio", q.Question, note));
            Add(read);
        });
        if (heard is null) return;
        if (HasModel) await AskModelAsync(L.T("ui.heardAsk"), true);
        else Say(TextKind.Pilot, heard.Text);
    }

    /// <summary>Çalınıp dinlenmesi istenen aralık: modelin verdiği ölçüler, yoksa kullanıcının seçtiği bölüm.</summary>
    private Core.Live.Section? Asked(ListenRequest q) => q is { FromBar: { } a, ToBar: { } b } && _s.Connection.Session is { } s ? BarMath.FromBars(a, b, s.BeatsPerBar) : Section;

    /// <summary>Parçanın tamamı; kayıt sınırını aşıyorsa loop.</summary>
    private Core.Live.Section? Whole()
    {
        if (_s.Connection.Session is not { } s) return null;
        if (_songEnd > 0 && BarMath.FromBars(1, (int)Math.Ceiling(_songEnd / s.BeatsPerBar), s.BeatsPerBar) is var all && all.Seconds(s.Tempo) <= RecordingService.MaxSeconds) return all;
        return s.LoopLength > 0 ? Core.Live.Section.FromLoop(s) : null;
    }

    /// <summary>Son dinleme neden olmadı; düğmeyle istendiğinde kullanıcıya olduğu gibi yazılır.</summary>
    private string? _unheard;

    /// <summary>Bölümü Live'da baştan sona çalıp kaydeder. Kart sormaz; ilerleme tek satırda görünür, Durdur keser.</summary>
    private async Task<Take> PlayAsync(Core.Live.Section x, CancellationToken ct)
    {
        Take No(string why) => new(x, null, null, why);
        if (_fresh.FirstOrDefault(t => Math.Abs(t.Section.StartBeat - x.StartBeat) < 1e-6 && Math.Abs(t.Section.EndBeat - x.EndBeat) < 1e-6) is { } same) return same;
        if (!_mayPlay) return No("Kullanıcı bu istekte projeye dokunulmasını istemedi; Live'da çalıp kaydetmek geçici bir kanal açar. Duymuş gibi konuşma. Bir bounce bırakırsa dinleyebileceğini söyle.");
        if (_s.Connection is not { Session: { } s, Gateway: { } g }) { _unheard = L.T("ui.recordNoLive"); return No("Live bağlı değil, dinlenemedi. " + _unheard); }
        var length = x.Seconds(s.Tempo);
        void Show(double done) => Think(L.F("look.playing", x.Label, Clock(done * length), Clock(length)));
        Show(0);
        _capturing = true;
        try
        {
            var open = true;
            var (features, locked, progress) = (_s.Connection.Features, _s.Locks.All.ToHashSet(), new Progress<double>(d => { if (open) Show(Math.Clamp(d, 0, 1)); }));
            var r = await Task.Run(() => new RecordingService(g).ListenAsync(x, features, locked, progress, ct), CancellationToken.None);
            open = false;
            foreach (var p in r.CleanupProblems) Say(TextKind.Note, p);
            ct.ThrowIfCancellationRequested();
            if (r.Source is null || Audio.Add(r.Source) is not { } item) { _unheard = r.Message; var failed = No($"Kayıt alınamadı, parçayı duymadın: {r.Message} Kullanıcıya nedenini ve ne yapması gerektiğini tek cümleyle söyle, duymuş gibi konuşma. Aynı bölümü bu turda yeniden çaldırma."); _fresh.Add(failed); return failed; }
            var take = new Take(x, item, r.Offset, "");
            _fresh.Add(take);
            return take;
        }
        finally { _capturing = false; }
        static string Clock(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");
    }
}
