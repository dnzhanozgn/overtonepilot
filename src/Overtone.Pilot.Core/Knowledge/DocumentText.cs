using System.Text;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Localization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Outline;

namespace Overtone.Pilot.Core.Knowledge;

/// <summary>Bir belgeyi aranabilir pasajlara böler. İçindekiler, dizin, kaynakça ve sayfa başlıkları pasaj olmaz; bunlar aramada gerçek anlatımın önüne geçer.</summary>
public static partial class DocumentText
{
    private const int Target = 1000, Overlap = 180, Shortest = 90;

    public sealed record Piece(string Heading, int? Page, string Text);

    public static IEnumerable<Piece> Read(string path, CancellationToken ct) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" => Pdf(path, ct),
        ".md" or ".markdown" => Markdown(path, ct),
        ".txt" => Chunk(File.ReadAllText(path)).Select(c => new Piece("", null, c)),
        _ => throw new NotSupportedException(L.T("kb.unsupported")),
    };

    /// <summary>Bazı PDF'lerde yazı tipi eşlemesi bozuktur: sayfa okunur görünür ama çıkan metin anlamsızdır. Böyle bir belge aramaya girmez.</summary>
    internal static bool Garbled(IReadOnlyList<Piece> parts)
    {
        var sample = parts.Where((_, i) => i % Math.Max(1, parts.Count / 40) == 0).Select(p => p.Text).ToList();
        var all = sample.Sum(x => x.Length);
        if (all < 200) return false;
        var odd = sample.Sum(x => x.Count(c => char.IsControl(c) && c is not ('\n' or '\t' or '\r') || c == '\uFFFD'));
        // Latin harfli gerçek metinde sesli harf ve boşluk vardır; kaydırılmış alfabede ikisi de kaybolur.
        var latin = sample.Sum(x => x.Count(char.IsAsciiLetter));
        var vowels = sample.Sum(x => x.Count(c => "aeiouAEIOU".Contains(c)));
        return odd * 50 > all || latin * 2 > all && vowels * 5 < latin;
    }

    private static IEnumerable<Piece> Markdown(string path, CancellationToken ct)
    {
        var levels = new string[7];
        var body = new StringBuilder();
        var skip = false;
        foreach (var line in File.ReadLines(path).Append("# "))
        {
            ct.ThrowIfCancellationRequested();
            if (Heading().Match(line) is not { Success: true } h) { body.AppendLine(line); continue; }
            if (!skip) foreach (var c in Chunk(body.ToString())) yield return new(Join(levels), null, c);
            body.Clear();
            var level = h.Groups[1].Length;
            levels[level] = h.Groups[2].Value.Trim();
            Array.Clear(levels, level + 1, 6 - level);
            skip = Back().IsMatch(levels[level]);
        }
    }

    // En üst başlık ile en yakın başlık yeter; aradakiler alıntıyı uzatır.
    private static string Join(string?[] levels)
    {
        var set = levels.Where(x => !string.IsNullOrEmpty(x)).ToList();
        return set.Count > 1 ? $"{set[0]} › {set[^1]}" : set.FirstOrDefault() ?? "";
    }

    private sealed record Leaf(int Number, List<string> Lines, Dictionary<string, double> Big);

    private static IEnumerable<Piece> Pdf(string path, CancellationToken ct)
    {
        var pages = new List<Leaf>();
        var sizes = new Dictionary<double, int>();
        var chapters = new List<(int Page, string Title)>();
        using (var pdf = PdfDocument.Open(path))
        {
            if (pdf.TryGetBookmarks(out var marks))
                chapters = [.. marks.GetNodes().OfType<DocumentBookmarkNode>().Where(b => b.Level <= 1 && b.PageNumber > 0 && b.Title.Trim().Length is > 2 and < 100).Select(b => (b.PageNumber, Tidy(b.Title))).OrderBy(b => b.PageNumber)];
            foreach (var page in pdf.GetPages())
            {
                ct.ThrowIfCancellationRequested();
                foreach (var l in page.Letters) { var s = Math.Round(l.PointSize, 1); sizes[s] = sizes.GetValueOrDefault(s) + 1; }
                pages.Add(new(page.Number, [.. ContentOrderTextExtractor.GetText(page).ReplaceLineEndings("\n").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)], Runs(page)));
            }
        }
        var normal = sizes.Count == 0 ? 0 : sizes.MaxBy(x => x.Value).Key;
        // Her sayfada yinelenen üst ve alt satırlar.
        var running = pages.SelectMany(p => p.Lines.Take(2).Concat(p.Lines.TakeLast(2)).Select(Bare).Distinct()).GroupBy(x => x).Where(g => g.Count() > 3).Select(g => g.Key).ToHashSet();

        string chapter = "", heading = "";
        var skip = false;
        var next = 0;
        foreach (var p in pages)
        {
            ct.ThrowIfCancellationRequested();
            for (; next < chapters.Count && chapters[next].Page <= p.Number; next++) { (chapter, heading) = (chapters[next].Title, ""); skip = Back().IsMatch(chapter); }
            if (Contents(p.Lines)) continue;
            var body = new StringBuilder();
            var pieces = new List<Piece>();
            void Flush()
            {
                if (!skip) foreach (var c in Chunk(body.ToString())) pieces.Add(new(chapter.Length == 0 || chapter == heading ? heading : heading.Length == 0 ? chapter : $"{chapter} › {heading}", p.Number, c));
                body.Clear();
            }
            for (var i = 0; i < p.Lines.Count; i++)
            {
                var line = p.Lines[i];
                if ((i < 2 || i >= p.Lines.Count - 2) && (running.Contains(Bare(line)) || PageNumber().IsMatch(line))) continue;
                if (line.Length is > 3 and < 90 && line.Any(char.IsLetter) && p.Big.TryGetValue(Squeeze(line), out var size) && size > normal * 1.12)
                {
                    Flush();
                    var title = Tidy(line);
                    if (chapters.Count == 0 && size > normal * 1.6) (chapter, heading) = (title, ""); else heading = title;
                    skip = Back().IsMatch(title) || skip && size <= normal * 1.6;
                    continue;
                }
                body.AppendLine(line);
            }
            Flush();
            foreach (var x in pieces) yield return x;
        }
    }

    /// <summary>Sayfadaki satırlar ve punto büyüklükleri; başlıklar buradan tanınır.</summary>
    private static Dictionary<string, double> Runs(Page page)
    {
        var found = new Dictionary<string, double>();
        var b = new StringBuilder();
        double y = double.NaN, size = 0;
        void End() { if (b.Length is > 2 and < 90) found[Squeeze(b.ToString())] = size; b.Clear(); }
        foreach (var l in page.Letters)
        {
            if (Math.Abs(l.StartBaseLine.Y - y) > 1.5) { End(); (y, size) = (l.StartBaseLine.Y, l.PointSize); }
            b.Append(l.Value);
        }
        End();
        return found;
    }

    private static bool Contents(List<string> lines) => lines.Count > 5 && lines.Count(x => Leader().IsMatch(x)) is var n && (n >= 6 || n * 3 > lines.Count);

    internal static IEnumerable<string> Chunk(string text)
    {
        text = Spaces().Replace(Hyphen().Replace(text.ReplaceLineEndings("\n"), "$1$2"), " ").Trim();
        var b = new StringBuilder();
        var last = "";
        var fresh = false;
        foreach (var sentence in Sentence().Split(text))
        {
            for (var s = sentence; s.Length > 0; s = s.Length > Target ? s[Target..] : "")
            {
                var part = s.Length > Target ? s[..Target] : s;
                if (fresh && b.Length + part.Length > Target)
                {
                    if (Useful(b.ToString())) yield return b.ToString();
                    b.Clear();
                    // Düşünce iki pasajın arasında kopmasın diye son cümle yinelenir.
                    if (last.Length is > 0 and <= Overlap) b.Append(last);
                }
                if (b.Length > 0) b.Append(' ');
                b.Append(part);
                (last, fresh) = (part, true);
            }
        }
        if (fresh && (b.Length >= Shortest || b.Length == text.Length) && Useful(b.ToString())) yield return b.ToString();
    }

    private static bool Useful(string s)
    {
        if (s.Length < Shortest) return s.Any(char.IsLetter);
        var letters = s.Count(char.IsLetter);
        return letters > s.Length * 0.6 && !Imprint().IsMatch(s) && Citation().Count(s) * 110 < s.Length;
    }

    private static string Tidy(string s) => Spaces().Replace(s, " ").Trim();
    private static string Bare(string s) => string.Concat(s.Where(char.IsLetter)).ToLowerInvariant();
    private static string Squeeze(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^\W*(chapter \d+|appendix \w+|[\divx]+)?[\s.:]*(references?|bibliography|works cited|index|contents|table of contents|list of (figures|tables)|kaynakça|kaynaklar|acknowledge?ments?|external links|see also|media attributions|assignments)\W*$", RegexOptions.IgnoreCase)] private static partial Regex Back();
    [GeneratedRegex(@"(\.\s?){5,}|\.{4,}\s*\d+$")] private static partial Regex Leader();
    [GeneratedRegex(@"^\W*(page\s*)?[\divxl]+\W*$", RegexOptions.IgnoreCase)] private static partial Regex PageNumber();
    [GeneratedRegex(@"all rights reserved|\bISBN\b|library of congress", RegexOptions.IgnoreCase)] private static partial Regex Imprint();
    [GeneratedRegex(@"\(\d{4}[a-z]?\)|\bet al\b|\bpp?\. ?\d|\bdoi\b|\bvol\. ?\d|https?://", RegexOptions.IgnoreCase)] private static partial Regex Citation();
    [GeneratedRegex(@"(\p{Ll})[-\u00AD]\n(\p{Ll})")] private static partial Regex Hyphen();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=[.!?…])\s+")] private static partial Regex Sentence();
}
