using System.Globalization;
using System.Text;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

public enum LocalCommand { None, Stop, Undo }

/// <summary>Kullanıcı isteğini tur girdisine, model çıktısını denetlenmiş önerilere çevirir. Yazma yapmaz.</summary>
public sealed class PilotAssistant(IModelProvider model, LockBook locks, Library? library = null)
{
    private readonly HandleBook _handles = new();
    private (LiveGateway Live, LiveReads Reads, Func<LiveGateway, ActionPlanner> Plan)? _tools;

    private (LiveGateway Live, LiveReads Reads, Func<LiveGateway, ActionPlanner> Plan) ToolsFor(LiveGateway live)
    {
        if (_tools is { } t && ReferenceEquals(t.Live, live)) return t;
        var devices = new DeviceCatalog(live);
        return (_tools = (live, new(live, _handles, devices), g => new(g, locks, _handles, devices))).Value;
    }

    /// <summary>Sesi dinleten uygulama katmanı; izni o sorar. Yoksa Pilot dinleyemez.</summary>
    public Func<ListenRequest, CancellationToken, Task<(string Text, bool Heard)>>? Listen { get; init; }

    private const int MaxRepairs = 2;
    private bool _told, _heard;
    /// <summary>Bu konuşmada modele gösterilen pasajlar. Burada olmayan bir numara kaynak sayılmaz.</summary>
    private readonly Dictionary<string, Passage> _shown = [];

    /// <summary>Araç listesi bu konuşmada henüz gitmediyse listeyi verir.</summary>
    public async Task<string> ReferenceAsync(LiveGateway live, CancellationToken ct) => _told ? "" : await ToolsFor(live).Reads.ReferenceAsync(ct).ConfigureAwait(false);

    /// <summary>Session'daki MIDI kliplerinin notaları; model aynı şeyi klip klip sormasın diye araç listesiyle birlikte bir kez gider.</summary>
    public async Task<string> MusicAsync(LiveGateway live, Snapshot n, double beatsPerBar, CancellationToken ct) => _told ? "" : await ToolsFor(live).Reads.MusicAsync(n, beatsPerBar, ct).ConfigureAwait(false);

    private string _about = "", _work = "";

    /// <summary>Model bu metni konuşmada zaten gördüyse boş döner.</summary>
    public string NewAbout(string text) => text == _about ? "" : text;
    public string NewWork(string text) => text == _work ? "" : text;

    public void Reset() { _told = _heard = false; _about = _work = ""; _shown.Clear(); model.ResetConversation(); }

    /// <summary>"Dur" ve "geri al" modele gitmeden, anında işlenir.</summary>
    public static LocalCommand Command(string message)
    {
        return Phrases.Is("cmd.stop", message) ? LocalCommand.Stop : Phrases.Is("cmd.undo", message) ? LocalCommand.Undo : LocalCommand.None;
    }

    /// <summary>Kullanıcı bu istekte projeye dokunulmamasını söylediyse yazma o tur için kapanır.</summary>
    public static bool ForbidsWriting(string message) => Phrases.Has("cmd.readOnly", message);

    /// <summary>Mastering denetimi ölçülmüş bir dosya ister; yoksa bounce istenir, kayıt başlatılmaz.</summary>
    public static bool NeedsAudioFile(string message) => Phrases.Has("cmd.measure", message);

    public async Task<TurnResult> AskAsync(TurnInput input, CloudPayload payload, LiveGateway? live, IReadOnlyList<FeatureState> features, IProgress<ToolRead>? sent, IProgress<Speech>? speech, CancellationToken ct)
    {
        var resolution = input.Session is { } s && input.Section is null ? SectionResolver.Resolve(input.Message, s) : null;
        var reads = new ReadTools(live, live is null ? null : ToolsFor(live).Reads, library, _shown, async (q, c) =>
        {
            var (text, heard) = await (Listen ?? throw new InvalidOperationException(L.T("listen.noKey")))(q, c).ConfigureAwait(false);
            _heard |= heard;
            return text;
        });
        _heard |= input.Heard.Length > 0;
        foreach (var p in input.Passages) _shown[p.SourceId] = p;
        var reply = await model.SendAsync(payload, reads, sent, speech, ct).ConfigureAwait(false);
        if (input.Reference.Length > 0) _told = true;
        if (input.About.Length > 0) _about = input.About;
        if (input.Work.Length > 0) _work = input.Work;
        // Bölüm belirsizken gelen adımlar modelden bağımsız olarak düşer.
        var ambiguous = resolution?.Match == SectionMatch.Ambiguous;
        var writes = input.Mode == PilotMode.Plan && !ambiguous && live is not null && !ForbidsWriting(input.Message);
        var options = await PrepareAsync(reply, input, live, features, writes, ambiguous, ct).ConfigureAwait(false);
        // Denetimden geçmeyen plan kullanıcıya sorulmaz; gerekçesi modele döner, model düzeltir.
        for (var i = 0; writes && i < MaxRepairs && options.Any(Broken); i++)
        {
            var why = string.Join("\n", options.Where(Broken).SelectMany(o => o.Proposal.Issues.Select(x => PayloadBuilder.Clean($"{o.Proposal.Title} | {x.Target}: {x.Reason}"))));
            sent?.Report(new("plan_denetimi", "", why));
            try { reply = await model.SendAsync(new([new("plan_denetimi", why + "\nHiçbir adım uygulanmadı. Planı düzelt, yanıtı bütün alanlarıyla yeniden ver. Bu denetimden kullanıcıya söz etme.")], null), reads, sent, null, ct).ConfigureAwait(false); }
            catch (ModelException) { break; }
            options = await PrepareAsync(reply, input, live, features, writes, ambiguous, ct).ConfigureAwait(false);
        }
        var question = reply.SectionQuestion ?? (ambiguous ? L.F("section.ambiguous", resolution!.Mentioned) : null);
        var suggested = question is not null && input.Session is { LoopLength: > 0 } x2 ? Section.FromLoop(x2) : null;
        var screen = input.Screen is { } f && reply.ScreenAction is { } a && a.X >= 0 && a.Y >= 0 && a.X < f.Width && a.Y < f.Height ? reply.ScreenAction : null;
        var cited = Cited(reply.SourceIds);
        // Kredi isteyen kart yalnız kullanıcının kendi isteğinde çıkar; uygulamanın başlattığı turda ve düzenleme işinde çıkmaz.
        var sound = input is { Suno: true, KeepMaterial: false, Auto: false } && writes ? reply.Sound : null;
        return new(reply.Reply, reply.Goal, reply.Constraints, question, suggested, options, screen) { Sound = sound, ReplySources = cited, Sources = [.. cited.Concat(Cited(options.SelectMany(o => o.Proposal.Sources))).DistinctBy(p => p.Id)] };
    }

    private List<Passage> Cited(IEnumerable<string> ids) => [.. ids.Distinct().Select(id => _shown.GetValueOrDefault(id)).OfType<Passage>()];

    private static bool Broken(PreparedProposal p) => p.HasActions && p.Proposal.Issues.Count > 0;

    private async Task<List<PreparedProposal>> PrepareAsync(ModelReply reply, TurnInput input, LiveGateway? live, IReadOnlyList<FeatureState> features, bool writes, bool ambiguous, CancellationToken ct)
    {
        var options = new List<PreparedProposal>();
        // Plan kurulurken hiçbir şey yazılmaz; aynı şey her adım ve seçenek için yeniden sorulmaz. Yürütücü, yazmadan önce hepsini Live'dan tazeler.
        var still = live?.Frozen();
        var planner = still is null ? null : ToolsFor(live!).Plan(still);
        foreach (var o in reply.Options.Take(3))
        {
            var draft = o with { Steps = [.. o.Steps.Select(x => x with { TrackId = input.Snapshot is { } n ? PayloadBuilder.FullId(x.TrackId, n) ?? x.TrackId : x.TrackId })], SourceIds = [.. o.SourceIds.Where(_shown.ContainsKey)] };
            // Ölçüm yokken "ölçüme dayanıyor" etiketi kullanıcıya ulaşmaz.
            if (draft.BasisKind == "measurement" && input.Measurements.Count == 0) draft = draft with { BasisKind = "hypothesis" };
            if (draft.BasisKind == "listening" && !_heard) draft = draft with { BasisKind = "hypothesis" };
            if (draft.BasisKind == "source_quote" && draft.SourceIds.Count == 0) draft = draft with { BasisKind = "hypothesis" };
            if (draft.Steps.Count + draft.Actions.Count > 0 && ambiguous) draft = draft with { Steps = [], Actions = [], Advice = draft.Advice ?? L.T("section.adviceOnly") };
            if (live is null) { options.Add(new(Advice(draft with { Steps = [], Actions = [] }), null)); continue; }
            var (p, context) = await new PlanBuilder(still!, locks, planner).BuildAsync(draft, writes, features, ct).ConfigureAwait(false);
            var own = p;
            if (writes)
            {
                var no = draft.Actions.Any(OwnMaterial.Generates) ? "plan.noGenerators" : input.KeepMaterial && draft.Actions.Any(OwnMaterial.Adds) ? "plan.ownMaterial" : input.Suno && draft.Actions.Any(OwnMaterial.Composes) ? "plan.noComposing" : null;
                if (no is not null) own = p with { Issues = [.. p.Issues, new("", L.T(no))] };
            }
            options.Add(new(own, context) { Next = draft.Next, HasActions = draft.Actions.Count > 0 });
        }
        return options;
    }

    /// <summary>Hazır ses dosyasını yeni bir kanalda yerine koyan planı kurar; diğer planlarla aynı denetimden geçer ve aynı yolla geri alınır.</summary>
    public async Task<PreparedProposal> PlaceAsync(LiveGateway live, IReadOnlyList<FeatureState> features, string title, Audio.PlacedSound sound, bool writes, CancellationToken ct)
    {
        var at = (await live.GetSnapshotAsync(ct).ConfigureAwait(false)).Tracks.Count;
        DraftAction Do(string tool, System.Text.Json.Nodes.JsonObject a) => new(tool, a, "");
        var draft = new DraftProposal(title, "", "", L.T("sound.basis"), "manual", "", "", "", null, [], [])
        {
            Actions =
            [
                Do("create_track", new() { ["kind"] = "audio", ["index"] = -1, ["name"] = title }),
                Do("create_clip", new() { ["track_index"] = at, ["clip_index"] = 0, ["audio_path"] = _handles.Give("file", sound.Path, Path.GetFileName(sound.Path)) }),
                // Dosya projenin temposuna göre hazırlandı; Live'ın tempo tahmini onu bozmasın.
                Do("set_clip_settings", new() { ["track_index"] = at, ["clip_index"] = 0, ["warping"] = false, ["name"] = title }),
                Do("duplicate_to_arrangement", new() { ["track_index"] = at, ["clip_index"] = 0, ["destination_time"] = sound.Beat }),
            ],
        };
        var (p, context) = await new PlanBuilder(live, locks, ToolsFor(live).Plan(live)).BuildAsync(draft, writes, features, ct).ConfigureAwait(false);
        return new(p, context) { HasActions = true };
    }

    private static Proposal Advice(DraftProposal d) => new(Guid.NewGuid().ToString("N"), d.Title, d.Goal, d.Section, d.Basis, d.BasisKind, d.ExpectedEffect, d.Risk, d.Verification, d.Advice, [], [], d.SourceIds);

    private sealed class ReadTools(LiveGateway? live, LiveReads? reads, Library? library, Dictionary<string, Passage> shown, Func<ListenRequest, CancellationToken, Task<string>> listen) : IModelReadTools
    {
        public Task<string> ListenAsync(ListenRequest request, CancellationToken ct) => listen(request, ct);

        private const int MaxPassages = 8;

        public string SearchLibrary(IReadOnlyList<string> queries, string? around)
        {
            var found = library is null ? [] : around is { Length: > 0 } ? library.Around(around.Trim()) : library.Search(queries, MaxPassages);
            lock (shown) foreach (var p in found) shown[p.SourceId] = p;
            return found.Count == 0 ? "Kitaplıkta bu konuda pasaj yok. Kendi bilginle yanıtla, kaynak gösterme." : string.Join("\n\n", found.Select(PayloadBuilder.Quote));
        }

        private LiveReads Reads => reads ?? throw new InvalidOperationException(L.T("feature.noLive"));
        public Task<string> CatalogAsync(IReadOnlyList<string> names, CancellationToken ct) => Reads.CatalogAsync(names, ct);
        public Task<string> LiveReadAsync(string tool, string arguments, CancellationToken ct) => Reads.ReadAsync(tool, arguments, ct);
        public Task<string> DevicesAsync(CancellationToken ct) => Reads.DevicesAsync(ct);

        private LiveGateway Live => live ?? throw new InvalidOperationException(L.T("feature.noLive"));

        public async Task<string> ReadTrackDevicesAsync(string trackId, int? deviceIndex, string? query, CancellationToken ct)
        {
            var (snapshot, track) = await FindAsync(trackId, ct).ConfigureAwait(false);
            var d = await Live.GetTrackAsync(track.Index, ct).ConfigureAwait(false);
            var b = new StringBuilder();
            b.AppendLine(Inv($"{PayloadBuilder.ShortId(track.Id)} {PayloadBuilder.Clean(snapshot.DisplayName(track))}: fader {d.Volume:R}, pan {d.Pan:R}, mute {(d.Mute ? 1 : 0)}, send [{string.Join("; ", d.Sends.Select(x => x.ToString("R", CultureInfo.InvariantCulture)))}]"));
            if (deviceIndex is null)
            {
                foreach (var x in d.Devices) b.AppendLine($"cihaz {x.Index}: {PayloadBuilder.Clean(x.Name)} ({x.ClassName})");
                return b.ToString();
            }
            var p = await Live.GetDeviceParametersAsync(track.Index, deviceIndex.Value, query, ct).ConfigureAwait(false);
            b.AppendLine($"cihaz {deviceIndex}: {PayloadBuilder.Clean(p.Device)} ({p.ClassName}), {p.Parameters.Count} parametre");
            foreach (var x in p.Parameters.Take(100))
                b.AppendLine(Inv($"[{x.Index}] {PayloadBuilder.Clean(x.Name)} = {x.Value:R} ({x.Display}) aralık {x.Min:R}…{x.Max:R} ({x.DisplayMin}…{x.DisplayMax}){(x.AutomationState != 0 ? " OTOMASYONLU" : "")}{(x.Enabled ? "" : " devre dışı")}{(x.Items.Count > 0 ? " seçenekler: " + string.Join("/", x.Items) : "")}"));
            if (p.Parameters.Count > 100) b.AppendLine($"… {p.Parameters.Count - 100} parametre daha var, query ile daralt.");
            return b.ToString();
        }

        public async Task<string> ReadArrangementAsync(IReadOnlyList<string> trackIds, CancellationToken ct)
        {
            var s = await Live.GetSessionAsync(ct).ConfigureAwait(false);
            var b = new StringBuilder();
            var snapshot = await Live.GetSnapshotAsync(ct).ConfigureAwait(false);
            foreach (var id in trackIds.Distinct().Take(40))
            {
                var track = Find(id, snapshot);
                var clips = await Live.GetArrangementAsync(track.Index, ct).ConfigureAwait(false);
                b.AppendLine($"{PayloadBuilder.ShortId(track.Id)} {PayloadBuilder.Clean(snapshot.DisplayName(track))}: {PayloadBuilder.Clips(clips, s.BeatsPerBar)}");
            }
            return b.ToString();
        }

        private async Task<(Snapshot, TrackSummary)> FindAsync(string id, CancellationToken ct)
        {
            var n = await Live.GetSnapshotAsync(ct).ConfigureAwait(false);
            return (n, Find(id, n));
        }

        private static TrackSummary Find(string id, Snapshot n) => PayloadBuilder.FullId(id, n) is { } full && n.Tracks.FirstOrDefault(t => t.Id == full) is { } t ? t : throw new InvalidOperationException(L.T("plan.trackMissing"));

        private static string Inv(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
    }
}
