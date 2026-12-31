using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Overtone.Pilot.Core.Knowledge;

public sealed record LibraryDocument(long Id, string Title, string Path, DateTimeOffset Added, int Passages);

public sealed record Passage(long Id, string Document, string Heading, int? Page, string Text)
{
    public string SourceId => $"K{Id}";
    public string Citation => string.Join(" · ", new[] { Document, Heading, Page is { } p ? L.F("kb.page", p) : "" }.Where(x => x.Length > 0));
}

public sealed record Preference(long Id, string Project, string Text);

/// <summary>Yerel tam metin dizini ve proje tercihleri. Belgelerin tamamı bilgisayarda kalır.</summary>
public sealed partial class Library : IDisposable
{
    private const int PassageLength = 700;
    private readonly SqliteConnection _db;
    private readonly Lock _gate = new();

    public Library(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Run("PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL;");
        Run("""
            CREATE TABLE IF NOT EXISTS documents(id INTEGER PRIMARY KEY, title TEXT NOT NULL, path TEXT NOT NULL UNIQUE, added TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS passages(id INTEGER PRIMARY KEY, document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE, heading TEXT NOT NULL, page INTEGER, body TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS passage_index USING fts5(folded, tokenize='unicode61');
            CREATE TABLE IF NOT EXISTS preferences(id INTEGER PRIMARY KEY, project TEXT NOT NULL, body TEXT NOT NULL);
            """);
    }

    /// <param name="hasRights">Kullanıcı, belgeyi kullanma hakkı olduğunu beyan etti.</param>
    public Task<LibraryDocument> AddAsync(string path, bool hasRights, CancellationToken ct) => Task.Run(() =>
    {
        if (!hasRights) throw new InvalidOperationException(L.T("kb.needsRights"));
        path = Path.GetFullPath(path);
        var title = Path.GetFileName(path);
        var parts = Extract(path, ct).ToList();
        if (parts.Count == 0) throw new InvalidDataException(L.F("kb.noText", title));
        lock (_gate)
        {
            using var t = _db.BeginTransaction();
            RemoveByPath(path);
            var added = DateTimeOffset.Now;
            Run("INSERT INTO documents(title,path,added) VALUES($t,$p,$a)", ("$t", title), ("$p", path), ("$a", added.ToString("O")));
            var id = LastId();
            foreach (var (heading, page, text) in parts)
            {
                ct.ThrowIfCancellationRequested();
                Run("INSERT INTO passages(document_id,heading,page,body) VALUES($d,$h,$g,$b)", ("$d", id), ("$h", heading), ("$g", page), ("$b", text));
                Run("INSERT INTO passage_index(rowid,folded) VALUES($i,$f)", ("$i", LastId()), ("$f", TextFold.Fold(heading + " " + text)));
            }
            t.Commit();
            return new LibraryDocument(id, title, path, added, parts.Count);
        }
    }, ct);

    public IReadOnlyList<LibraryDocument> Documents()
    {
        lock (_gate) return Query("SELECT d.id,d.title,d.path,d.added,(SELECT count(*) FROM passages p WHERE p.document_id=d.id) FROM documents d ORDER BY d.title",
            r => new LibraryDocument(r.GetInt64(0), r.GetString(1), r.GetString(2), DateTimeOffset.Parse(r.GetString(3)), r.GetInt32(4)));
    }

    public void Remove(long id)
    {
        lock (_gate)
        {
            using var t = _db.BeginTransaction();
            Run("DELETE FROM passage_index WHERE rowid IN (SELECT id FROM passages WHERE document_id=$d)", ("$d", id));
            Run("DELETE FROM documents WHERE id=$d", ("$d", id));
            t.Commit();
        }
    }

    public IReadOnlyList<Passage> Search(string query, int limit = 4)
    {
        // Sorgu FTS sözdizimi olarak yorumlanmaz; kelimeler tırnaklanıp önek olarak aranır.
        var words = Word().Matches(TextFold.Fold(query)).Select(m => m.Value).Where(w => w.Length > 2 && !Stop.Contains(w)).Distinct().Take(12).ToList();
        if (words.Count == 0) return [];
        var match = string.Join(" OR ", words.Select(w => $"\"{(w.Length > 5 ? w[..5] : w)}\"*"));
        lock (_gate) return Query("""
            SELECT p.id,d.title,p.heading,p.page,p.body FROM passage_index i JOIN passages p ON p.id=i.rowid JOIN documents d ON d.id=p.document_id
            WHERE passage_index MATCH $q ORDER BY bm25(passage_index) LIMIT $n
            """, r => new Passage(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4)), ("$q", match), ("$n", limit));
    }

    public IReadOnlyList<Preference> Preferences(string project)
    {
        lock (_gate) return Query("SELECT id,project,body FROM preferences WHERE project=$p ORDER BY id", r => new Preference(r.GetInt64(0), r.GetString(1), r.GetString(2)), ("$p", project));
    }

    public void SavePreference(string project, string text, long? id = null)
    {
        lock (_gate)
        {
            if (id is null) Run("INSERT INTO preferences(project,body) VALUES($p,$b)", ("$p", project), ("$b", text));
            else Run("UPDATE preferences SET body=$b WHERE id=$i", ("$b", text), ("$i", id));
        }
    }

    public void DeletePreference(long id) { lock (_gate) Run("DELETE FROM preferences WHERE id=$i", ("$i", id)); }

    internal static IEnumerable<(string Heading, int? Page, string Text)> Extract(string path, CancellationToken ct)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".pdf":
                using (var pdf = PdfDocument.Open(path))
                    foreach (var page in pdf.GetPages())
                    {
                        ct.ThrowIfCancellationRequested();
                        foreach (var chunk in Chunk(ContentOrderTextExtractor.GetText(page))) yield return ("", page.Number, chunk);
                    }
                break;
            case ".md" or ".markdown" or ".txt":
                var markdown = !path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
                var heading = "";
                var body = new StringBuilder();
                foreach (var line in File.ReadLines(path))
                {
                    ct.ThrowIfCancellationRequested();
                    if (markdown && Heading().Match(line) is { Success: true } h)
                    {
                        foreach (var c in Chunk(body.ToString())) yield return (heading, null, c);
                        body.Clear();
                        heading = h.Groups[1].Value.Trim();
                    }
                    else body.AppendLine(line);
                }
                foreach (var c in Chunk(body.ToString())) yield return (heading, null, c);
                break;
            default: throw new NotSupportedException(L.T("kb.unsupported"));
        }
    }

    private static IEnumerable<string> Chunk(string text)
    {
        var b = new StringBuilder();
        foreach (var sentence in Sentence().Split(Spaces().Replace(text, " ").Trim()))
        {
            for (var s = sentence; s.Length > 0; s = s.Length > PassageLength ? s[PassageLength..] : "")
            {
                var part = s.Length > PassageLength ? s[..PassageLength] : s;
                if (b.Length > 0 && b.Length + part.Length > PassageLength) { yield return b.ToString(); b.Clear(); }
                if (b.Length > 0) b.Append(' ');
                b.Append(part);
            }
        }
        if (b.Length > 0) yield return b.ToString();
    }

    private static readonly HashSet<string> Stop = ["icin", "ile", "bir", "daha", "gibi", "nasil", "olan", "the", "and", "for", "with", "biraz", "once", "kadar"];
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();
    [GeneratedRegex(@"^#{1,6}\s+(.+)$")] private static partial Regex Heading();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=[.!?…])\s+")] private static partial Regex Sentence();

    private void RemoveByPath(string path)
    {
        Run("DELETE FROM passage_index WHERE rowid IN (SELECT p.id FROM passages p JOIN documents d ON d.id=p.document_id WHERE d.path=$p)", ("$p", path));
        Run("DELETE FROM documents WHERE path=$p", ("$p", path));
    }

    private long LastId() => Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];

    private SqliteCommand Command(string sql, (string, object?)[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (n, v) in args) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return c;
    }

    private void Run(string sql, params (string, object?)[] args) { using var c = Command(sql, args); c.ExecuteNonQuery(); }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var c = Command(sql, args);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    public void Dispose() => _db.Dispose();
}
