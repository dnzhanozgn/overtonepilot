using System.Globalization;
using System.Text;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

public enum LocalCommand { None, Stop, Undo }

/// <summary>Kullanıcı isteğini tur girdisine, model çıktısını denetlenmiş önerilere çevirir. Yazma yapmaz.</summary>
public sealed class PilotAssistant(IModelProvider model, LockBook locks)
{
    private readonly HandleBook _handles = new();
    private (LiveGateway Live, LiveReads Reads, ActionPlanner Planner)? _tools;

    private (LiveGateway Live, LiveReads Reads, ActionPlanner Planner) ToolsFor(LiveGateway live)
    {
        if (_tools is { } t && ReferenceEquals(t.Live, live)) return t;
        var devices = new DeviceCatalog(live);
        var planner = new ActionPlanner(live, locks, _handles, devices);
        return (_tools = (live, new(live, _handles, devices, planner), planner)).Value;
    }

    /// <summary>"Dur" ve "geri al" modele gitmeden, anında işlenir.</summary>
    public static LocalCommand Command(string message)
    {
        var t = TextFold.Fold(message).Trim(' ', '.', '!');
        return t is "dur" or "durdur" or "stop" or "iptal" ? LocalCommand.Stop
            : t is "geri al" or "geri al lutfen" or "undo" or "bunu geri al" ? LocalCommand.Undo : LocalCommand.None;
    }

    /// <summary>Kullanıcı bu istekte projeye dokunulmamasını söylediyse yazma o tur için kapanır.</summary>
    public static bool ForbidsWriting(string message)
    {
        var t = TextFold.Fold(message);
        return ReadOnlyPhrases.Any(t.Contains);
    }

    private static readonly string[] ReadOnlyPhrases = ["projeye dokunma", "dokunmadan", "hicbir seyi degistirme", "hicbir sey degistirme", "klipleri degistirme", "sadece incele", "yalniz incele", "yalnizca incele", "sadece olc", "don't change", "read only"];

    /// <summary>Mastering denetimi ölçülmüş bir dosya ister; yoksa bounce istenir, kayıt başlatılmaz.</summary>
    public static bool NeedsAudioFile(string message)
    {
        var t = TextFold.Fold(message);
        return AudioPhrases.Any(t.Contains);
    }

    private static readonly string[] AudioPhrases = ["headroom", "lufs", "true peak", "dinamikleri", "dinamigi", "mastering oncesi", "master oncesi", "spektral", "faz korelasyon"];

    public async Task<TurnResult> AskAsync(TurnInput input, CloudPayload payload, LiveGateway? live, IReadOnlyList<FeatureState> features, IProgress<ToolRead>? sent, CancellationToken ct)
    {
        var resolution = input.Session is { } s && input.Section is null ? SectionResolver.Resolve(input.Message, s) : null;
        var reply = await model.SendAsync(payload, new ReadTools(live, live is null ? null : ToolsFor(live).Reads), sent, ct).ConfigureAwait(false);
        // Bölüm belirsizken gelen adımlar modelden bağımsız olarak düşer.
        var ambiguous = resolution?.Match == SectionMatch.Ambiguous;
        var writes = input.Mode == PilotMode.Plan && !ambiguous && live is not null && !ForbidsWriting(input.Message);
        var options = new List<PreparedProposal>();
        foreach (var o in reply.Options.Take(3))
        {
            var draft = o with { Steps = [.. o.Steps.Select(x => x with { TrackId = input.Snapshot is { } n ? PayloadBuilder.FullId(x.TrackId, n) ?? x.TrackId : x.TrackId })], SourceIds = [.. o.SourceIds.Where(id => input.Passages.Any(p => p.SourceId == id))] };
            // Ölçüm yokken "ölçüme dayanıyor" etiketi kullanıcıya ulaşmaz.
            if (draft.BasisKind == "measurement" && input.Measurements.Count == 0) draft = draft with { BasisKind = "hypothesis" };
            if (draft.BasisKind == "source_quote" && draft.SourceIds.Count == 0) draft = draft with { BasisKind = "hypothesis" };
            if (draft.Steps.Count + draft.Actions.Count > 0 && ambiguous) draft = draft with { Steps = [], Actions = [], Advice = draft.Advice ?? L.T("section.adviceOnly") };
            if (live is null) { options.Add(new(Advice(draft with { Steps = [], Actions = [] }), null)); continue; }
            var (p, context) = await new PlanBuilder(live, locks, ToolsFor(live).Planner).BuildAsync(draft, writes, features, ct).ConfigureAwait(false);
            options.Add(new(p, context));
        }
        var question = reply.SectionQuestion ?? (ambiguous ? L.F("section.ambiguous", resolution!.Mentioned) : null);
        var suggested = question is not null && input.Session is { LoopLength: > 0 } x2 ? Section.FromLoop(x2) : null;
        var screen = input.Screen is { } f && reply.ScreenAction is { } a && a.X >= 0 && a.Y >= 0 && a.X < f.Width && a.Y < f.Height ? reply.ScreenAction : null;
        return new(reply.Reply, reply.Goal, reply.Constraints, question, suggested, options, screen);
    }

    private static Proposal Advice(DraftProposal d) => new(Guid.NewGuid().ToString("N"), d.Title, d.Goal, d.Section, d.Basis, d.BasisKind, d.ExpectedEffect, d.Risk, d.Verification, d.Advice, [], [], d.SourceIds);

    private sealed class ReadTools(LiveGateway? live, LiveReads? reads) : IModelReadTools
    {
        private LiveReads Reads => reads ?? throw new InvalidOperationException(L.T("feature.noLive"));
        public Task<string> CatalogAsync(IReadOnlyList<string> names, CancellationToken ct) => Reads.CatalogAsync(names, ct);
        public Task<string> LiveReadAsync(string tool, string arguments, CancellationToken ct) => Reads.ReadAsync(tool, arguments, ct);
        public Task<string> DevicesAsync(CancellationToken ct) => Reads.DevicesAsync(ct);
        public Task<string> CheckActionsAsync(IReadOnlyList<DraftAction> actions, CancellationToken ct) => Reads.CheckAsync(actions, ct);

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
            foreach (var id in trackIds.Distinct().Take(40))
            {
                var (snapshot, track) = await FindAsync(id, ct).ConfigureAwait(false);
                var clips = await Live.GetArrangementAsync(track.Index, ct).ConfigureAwait(false);
                b.AppendLine($"{PayloadBuilder.ShortId(track.Id)} {PayloadBuilder.Clean(snapshot.DisplayName(track))}: {(clips.Count == 0 ? "Arrangement klibi yok" : "")}");
                foreach (var c in clips) b.AppendLine($"  ölçü {BarMath.Describe(c.Start, c.End, s.BeatsPerBar)} {(c.IsMidi ? "MIDI" : "ses")} {PayloadBuilder.Clean(c.Name)}");
            }
            return b.ToString();
        }

        private async Task<(Snapshot, TrackSummary)> FindAsync(string id, CancellationToken ct)
        {
            var n = await Live.GetSnapshotAsync(ct).ConfigureAwait(false);
            var full = PayloadBuilder.FullId(id, n);
            return (n, n.Tracks.FirstOrDefault(t => t.Id == full) ?? throw new InvalidOperationException(L.T("plan.trackMissing")));
        }

        private static string Inv(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
    }
}
