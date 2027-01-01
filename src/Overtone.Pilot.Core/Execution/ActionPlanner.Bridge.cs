using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Execution;

/// <summary>Pilot köprüsünün araçları: hedef klip, çakışma ve eski değerler plan kurulurken okunur, aynı koşullar Live'da yazmadan hemen önce yeniden aranır.</summary>
public sealed partial class ActionPlanner
{
    private async Task<(string Change, bool Reversible, string? Warning)> BridgeAsync(string tool, JsonObject a, SessionInfo session, Track? track, CancellationToken ct)
    {
        string At(double beat) => L.F("action.atBar", BarMath.BeatToBar(beat, session.BeatsPerBar));
        string Bars((string Name, double Start, double End) c) => $"{Clean(c.Name)} ({L.F("action.bars", BarMath.Describe(c.Start, c.End, session.BeatsPerBar))})";
        if (tool == "edit_locator")
        {
            var time = LiveGateway.D(a["time"]) ?? 0;
            var op = (string?)a["op"];
            if (op == "rename" && !ActionCatalog.NamesLocators(session)) throw new Rejected(L.F("action.needsLive", "12", session.LiveVersion));
            var name = session.Locators.FirstOrDefault(l => Math.Abs(l.Time - time) < 1e-3)?.Name;
            return ($"{At(time)}: {L.T("bridge.locator." + op)}{(name is null ? "" : " " + name)}{(op == "rename" ? " → " + LiveGateway.S(a["name"]) : "")}", op != "delete" || ActionCatalog.NamesLocators(session), null);
        }

        var line = await LineAsync(track!, ct).ConfigureAwait(false) ?? throw new Rejected(L.T("bridge.lineUnknown"));
        (string Name, double Start, double End)? source = null;
        if (LiveGateway.I(a["arrangement_clip_index"]) is { } ci)
        {
            source = ci < line.Count ? line[ci] : throw new Rejected(L.F("action.noArrangementClip", track!.Name, line.Count));
            (a["expected_start"], a["expected_end"]) = (source.Value.Start, source.Value.End);
        }
        switch (tool)
        {
            case "copy_arrangement_clip" or "move_arrangement_clip":
                var c = source!.Value;
                var length = c.End - c.Start;
                var first = LiveGateway.D(a["destination_time"]) ?? 0;
                var move = tool[0] == 'm';
                var count = move ? 1 : LiveGateway.I(a["count"]) ?? 1;
                var every = LiveGateway.D(a["every"]) ?? length;
                if (every < length - 1e-3) throw new Rejected(L.T("bridge.selfOverlap"));
                var made = Enumerable.Range(0, count).Select(i => (c.Name, Start: first + i * every, End: first + i * every + length)).ToList();
                if (!move && made.Any(m => Overlap(m, c))) throw new Rejected(L.T("bridge.selfOverlap"));
                var rest = move ? [.. line.Where(x => x != c)] : line;
                var hit = rest.Where(x => made.Any(m => Overlap(m, x))).ToList();
                if (hit.Count > 0) a["overwrite"] = true;
                // Kısmen örtülen klibi Live kırpar; ondan sonraki sıra kestirilmez.
                track!.Line = hit.Any(h => !made.Any(m => h.Item2 >= m.Start - 1e-3 && h.Item3 <= m.End + 1e-3)) ? null : [.. rest.Except(hit).Concat(made).OrderBy(x => x.Item2)];
                var text = $"{Bars(c)} → {string.Join(", ", made.Take(8).Select(m => At(m.Start)))}{(count > 8 ? $" … ({count})" : "")}";
                return (text, hit.Count == 0, hit.Count == 0 ? null : L.F("action.overwrites", string.Join(", ", hit.Select(Bars))));
            case "create_arrangement_clip":
                var start = LiveGateway.D(a["start_time"]) ?? 0;
                var clip = (LiveGateway.S(a["name"]) ?? "", start, start + (LiveGateway.D(a["length"]) ?? 0));
                if (line.Any(x => Overlap(clip, x))) throw new Rejected(L.T("action.rangeTaken"));
                track!.Line = [.. line.Append(clip).OrderBy(x => x.Item2)];
                return ($"{Bars(clip)}, {L.F("bridge.notes", (a["notes"] as JsonArray)?.Count ?? 0)}", true, null);
            case "set_arrangement_clip":
                var wanted = a.Where(x => x.Key is not ("track_index" or "arrangement_clip_index") && !x.Key.StartsWith("expected", StringComparison.Ordinal) && x.Value is not null).ToList();
                if (wanted.Count == 0) throw new Rejected(L.T("bridge.nothing"));
                var now = await CurrentAsync(track!, source!.Value, ct).ConfigureAwait(false);
                if (now is not null)
                {
                    if (wanted.FirstOrDefault(w => !now.ContainsKey(w.Key)).Key is { } missing) throw new Rejected(L.F("bridge.audioOnly", Label(missing)));
                    a["expected"] = new JsonObject(wanted.Where(w => now[w.Key] is not null).Select(w => KeyValuePair.Create(w.Key, now[w.Key]?.DeepClone())));
                }
                return ($"{Bars(source.Value)}, {string.Join(", ", wanted.Select(w => $"{Label(w.Key)}: {(now is null ? "" : ActionState.Show(now[w.Key]) + " → ")}{ActionState.Show(w.Value)}"))}", true, null);
            case "write_arrangement_notes":
                return ($"{Bars(source!.Value)}, {L.F(LiveGateway.B(a["replace"]) ? "bridge.notesReplace" : "bridge.notesAdd", (a["notes"] as JsonArray)?.Count ?? 0)}", true, null);
            default:
                if (source is null && a["clip_index"] is null) throw new Rejected(L.T("action.noSlot"));
                return ($"{(source is { } s ? Bars(s) : L.F("bridge.slot", (LiveGateway.I(a["clip_index"]) ?? 0) + 1))}, {L.F("bridge.warp", (a["edits"] as JsonArray)?.Count ?? 0)}", true, null);
        }

        static bool Overlap((string, double Start, double End) x, (string, double Start, double End) y) => x.Start < y.End - 1e-3 && x.End > y.Start + 1e-3;
    }

    /// <summary>Klibin şu anki ayarları; klip bu planın önceki adımında oluşacaksa null.</summary>
    private async Task<JsonObject?> CurrentAsync(Track track, (string Name, double Start, double End) c, CancellationToken ct)
    {
        if (track.Live is not { } live0) return null;
        var i = (await _state.ArrangementAsync(live0, ct).ConfigureAwait(false)).FindIndex(x => Math.Abs(x.Start - c.Start) < 1e-3 && Math.Abs(x.End - c.End) < 1e-3);
        return i < 0 ? null : (await live.ReadRawAsync("read_clips", new() { ["track_index"] = live0, ["arrangement_clip_index"] = i }, ct).ConfigureAwait(false))["clip"] as JsonObject;
    }
}
