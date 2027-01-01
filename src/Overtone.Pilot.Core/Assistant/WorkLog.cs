using System.Globalization;
using System.Text;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>Pilot'un bu sette gerçekten yaptıkları, diskteki işlem günlüğünden. Model kendi işini hatırladığını sanmaz, buradan okur.</summary>
public static class WorkLog
{
    private const int FullPlans = 6, MaxLines = 90;

    private sealed record Line(DateTimeOffset Time, string Plan, string? Basis, string Text, bool Earlier);

    public static string For(SetIdentity now, IEnumerable<JournalEntry> settings, IEnumerable<ActionRecord> actions)
    {
        bool Mine(SetIdentity s) => s.Scope == now.Scope || s.FilePath is { Length: > 0 } f && string.Equals(f, now.FilePath, StringComparison.OrdinalIgnoreCase);
        var lines = settings.Where(e => Mine(e.Set)).Select(e => new Line(e.Time, e.Proposal, e.Basis, $"{e.Target.Describe()}: {Show(e.OldValue, e.OldDisplay)} → {New(e)} | {State(e.Status, e.Kept)}{Why(e.Status, e.Note)}", e.Set.Scope != now.Scope))
            .Concat(actions.Where(r => Mine(r.Set)).Select(r => new Line(r.Time, r.Proposal, r.Basis, $"{Short(r.Title)}{(r.Detail.Length > 0 ? ": " + Short(r.Detail) : "")} | {State(r.Status, r.Kept)}{Why(r.Status, r.Note)}", r.Set.Scope != now.Scope)))
            .OrderBy(x => x.Time).ToList();
        if (lines.Count == 0) return "Bu sette henüz hiçbir şey değiştirmedin.";
        // Bir planın adımları art arda yazılır; aynı ad sonra yeniden kullanıldıysa ayrı plandır.
        var plans = new List<List<Line>>();
        foreach (var x in lines)
            if (plans.LastOrDefault() is { } last && last[^1].Plan == x.Plan && x.Time - last[^1].Time < TimeSpan.FromMinutes(5)) last.Add(x);
            else plans.Add([x]);
        // Yer sınırlıysa ayrıntı en yeni planlarda kalır.
        var full = new HashSet<List<Line>>();
        var room = MaxLines;
        foreach (var p in plans.AsEnumerable().Reverse().Take(FullPlans))
        {
            if (full.Count > 0 && p.Count > room) break;
            full.Add(p);
            room -= p.Count;
        }
        var b = new StringBuilder("Bu sette yaptıkların, eskiden yeniye:");
        foreach (var p in plans)
        {
            b.Append(CultureInfo.InvariantCulture, $"\n\"{Short(p[0].Plan)}\", {p[0].Time.LocalDateTime:yyyy-MM-dd HH:mm}, {p.Count} adım{(p[0].Earlier ? ", önceki oturumda" : "")}");
            if (p.Select(x => x.Basis).FirstOrDefault(x => x is { Length: > 0 }) is { } basis) b.Append(" | dayanak: ").Append(basis);
            if (!full.Contains(p)) { b.Append(" | ").AppendJoin(", ", p.GroupBy(x => x.Text[(x.Text.LastIndexOf(" | ", StringComparison.Ordinal) + 3)..].Split(':')[0]).Select(g => $"{g.Count()} {g.Key}")); continue; }
            foreach (var x in p.Take(MaxLines)) b.Append("\n- ").Append(x.Text);
            if (p.Count > MaxLines) b.Append(CultureInfo.InvariantCulture, $"\n- … {p.Count - MaxLines} adım daha");
        }
        return b.ToString();
    }

    /// <summary>Planın dayanağı günlüğe tek satır olarak yazılır: türü, gerekçesi ve kullanılan kitaplar.</summary>
    public static string Basis(Proposal p, IEnumerable<string> books)
    {
        var kind = p.BasisKind switch { "session_data" => "proje verisi", "measurement" => "ölçüm", "listening" => "dinleme modelinin duyduğu", "user_heard" => "kullanıcının duyduğu", "source_quote" => "kitap", _ => "hipotez" };
        var from = string.Join("; ", books.Distinct());
        return Short($"{kind}. {p.Basis}", 400) + (from.Length > 0 ? $" Kitap: {from}." : " Kitap kullanılmadı.");
    }

    /// <summary>Modelin kendini tanıması için: ürün, sürüm, çalıştığı model ve kitaplığı.</summary>
    public static string About(string version, string model, IReadOnlyList<Knowledge.LibraryDocument> books) =>
        $"Overtone Pilot {version}, BeyondIQ Labs ürünü. Üzerinde çalıştığın model: {model}.\n" + (books.Count == 0 ? "Kitaplığın boş."
            : $"Kitaplığında {books.Count} belge var, search_library bunlarda arar: " + string.Join("; ", books.Take(80).Select(d => d.Author.Length > 0 ? $"{d.Title} ({d.Author})" : d.Title)) + (books.Count > 80 ? $"; ve {books.Count - 80} belge daha" : "") + ".");

    private static string State(JournalStatus s, bool kept) => kept ? "uygulandı, kullanıcı korudu" : s switch
    {
        JournalStatus.Verified => "uygulandı, Live'dan doğrulandı", JournalStatus.Mismatch => "yazıldı ama Live başka değer gösterdi", JournalStatus.NotApplied => "uygulanmadı",
        JournalStatus.Undone => "geri alındı", JournalStatus.Pending => "sürüyor", _ => "sonucu bilinmiyor",
    };

    private static string Why(JournalStatus s, string? note) => s is JournalStatus.Verified or JournalStatus.Undone || string.IsNullOrWhiteSpace(note) ? "" : ": " + Short(note);
    private static string New(JournalEntry e) => e.ReadBack is { } r && e.Status is JournalStatus.Verified or JournalStatus.Mismatch ? Show(e.ReadBack ?? 0, e.ReadBackDisplay ?? e.RequestedDisplay) : e.RequestedDisplay ?? (e.RequestedValue is { } v ? Number(v) : "?");
    private static string Show(double v, string? display) => display is { Length: > 0 } d ? d : Number(v);
    private static string Number(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Short(string s, int max = 160) => s.ReplaceLineEndings(" ") is var t && t.Length > max ? t[..max] + "…" : t;
}
