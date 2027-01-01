using System.Text.Json;
using Microsoft.Data.Sqlite;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Knowledge;

public sealed record LibraryDocument(long Id, string Title, string Path, DateTimeOffset Added, int Passages)
{
    public string Author { get; init; } = "";
    public string License { get; init; } = "";
}

public sealed record Passage(long Id, string Document, string Heading, int? Page, string Text)
{
    public string SourceId => $"K{Id}";
    public string Citation => string.Join(" · ", new[] { Document, Heading, Page is { } p ? L.F("kb.page", p) : "" }.Where(x => x.Length > 0));
    /// <summary>Yanıtın altında duran kısa künye.</summary>
    public string Short => string.Join(", ", new[] { Document, Page is { } p ? L.F("kb.page", p) : Heading }.Where(x => x.Length > 0));
}

public sealed record Preference(long Id, string Project, string Text);

/// <summary>Kitaplık klasöründeki books.json satırı: künye ve kullanım koşulu.</summary>
public sealed record BookInfo(string File, string Title, string Author = "", string License = "", string Url = "");

/// <summary>Yerel tam metin dizini ve proje tercihleri. Belgelerin tamamı bilgisayarda kalır.</summary>
public sealed class Library : IDisposable
{
    public const string Manifest = "books.json";
    private readonly Task<SqliteConnection> _open;
    private SqliteConnection Db => _open.GetAwaiter().GetResult();
    private readonly Lock _gate = new();

    /// <param name="background">Kitaplık arkada açılır; ilk kullanan, açılana kadar bekler.</param>
    public Library(string path, bool background = false) => _open = background ? Task.Run(() => OpenOrReplace(path)) : Task.FromResult(OpenOrReplace(path));

    /// <summary>Dosya okunamayacak kadar bozuktu. Silinmedi, yanına ".bozuk" adıyla kondu ve boş bir kitaplık açıldı.</summary>
    public bool Replaced { get; private set; }

    private SqliteConnection OpenOrReplace(string path)
    {
        const int corrupt = 11, notDatabase = 26;
        try { return Open(path); }
        catch (SqliteException e) when (e.SqliteErrorCode is corrupt or notDatabase)
        {
            foreach (var part in new[] { "", "-wal", "-shm" }) if (File.Exists(path + part)) File.Move(path + part, path + ".bozuk" + part, true);
            Replaced = true;
            return Open(path);
        }
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try { Prepare(db); return db; }
        catch { db.Dispose(); throw; }
    }

    private static void Prepare(SqliteConnection db)
    {
        db.Open();
        Run(db, "PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA busy_timeout=4000;");
        Run(db, """
            CREATE TABLE IF NOT EXISTS documents(id INTEGER PRIMARY KEY, title TEXT NOT NULL, path TEXT NOT NULL UNIQUE, added TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS passages(id INTEGER PRIMARY KEY, document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE, heading TEXT NOT NULL, page INTEGER, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS preferences(id INTEGER PRIMARY KEY, project TEXT NOT NULL, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS dismissed(file TEXT PRIMARY KEY);
            CREATE INDEX IF NOT EXISTS passage_document ON passages(document_id);
            """);
        if (Query(db, "PRAGMA user_version", r => r.GetInt32(0))[0] < 2) Upgrade(db);
    }

    /// <summary>Önceki sürümün belgeleri ve tercihleri korunur; yalnız arama dizini yeni biçimde yeniden kurulur.</summary>
    private static void Upgrade(SqliteConnection db)
    {
        using var t = db.BeginTransaction();
        foreach (var column in new[] { "author", "license", "url", "stamp" }) Run(db, $"ALTER TABLE documents ADD COLUMN {column} TEXT NOT NULL DEFAULT ''");
        Run(db, "CREATE VIRTUAL TABLE passage_fts USING fts5(heading, body, tokenize='porter unicode61')");
        foreach (var (id, h, b) in Query(db, "SELECT id,heading,body FROM passages", r => (r.GetInt64(0), r.GetString(1), r.GetString(2)))) Index(db, id, h, b);
        Run(db, "PRAGMA user_version=2");
        t.Commit();
    }

    private static void Index(SqliteConnection db, long id, string heading, string body) => Run(db, "INSERT INTO passage_fts(rowid,heading,body) VALUES($i,$h,$b)", ("$i", id), ("$h", TextFold.Fold(heading)), ("$b", TextFold.Fold(body)));

    /// <param name="hasRights">Kullanıcı, belgeyi kullanma hakkı olduğunu beyan etti.</param>
    public Task<LibraryDocument> AddAsync(string path, bool hasRights, CancellationToken ct, BookInfo? info = null) => Task.Run(() =>
    {
        if (!hasRights) throw new InvalidOperationException(L.T("kb.needsRights"));
        path = Path.GetFullPath(path);
        var title = info?.Title is { Length: > 0 } named ? named : Path.GetFileName(path);
        var parts = DocumentText.Read(path, ct).ToList();
        if (DocumentText.Garbled(parts)) throw new InvalidDataException(L.F("kb.garbled", Path.GetFileName(path)));
        if (parts.Count == 0) throw new InvalidDataException(L.F("kb.noText", Path.GetFileName(path)));
        lock (_gate)
        {
            using var t = Db.BeginTransaction();
            if (Query("SELECT id FROM documents WHERE path=$p", r => r.GetInt64(0), ("$p", path)) is [var old]) Delete(old);
            Run("DELETE FROM dismissed WHERE file=$f", ("$f", Path.GetFileName(path)));
            var added = DateTimeOffset.Now;
            Run("INSERT INTO documents(title,path,added,author,license,url,stamp) VALUES($t,$p,$a,$w,$l,$u,$s)",
                ("$t", title), ("$p", path), ("$a", added.ToString("O")), ("$w", info?.Author ?? ""), ("$l", info?.License ?? ""), ("$u", info?.Url ?? ""), ("$s", Stamp(path)));
            var id = LastId();
            foreach (var x in parts)
            {
                ct.ThrowIfCancellationRequested();
                Run("INSERT INTO passages(document_id,heading,page,body) VALUES($d,$h,$g,$b)", ("$d", id), ("$h", x.Heading), ("$g", x.Page), ("$b", x.Text));
                Index(Db, LastId(), x.Heading, x.Text);
            }
            t.Commit();
            return new LibraryDocument(id, title, path, added, parts.Count) { Author = info?.Author ?? "", License = info?.License ?? "" };
        }
    }, ct);

    private static string Stamp(string path) => new FileInfo(path) is var f ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : "";

    /// <summary>Klasördeki books.json'da künyesi olan belgelerden yeni veya değişmiş olanları dizinler. Kullanıcının listeden sildiği belge geri gelmez.</summary>
    public async Task<int> SyncBooksAsync(string folder, IProgress<BookInfo>? doing, CancellationToken ct)
    {
        var list = Path.Combine(folder, Manifest);
        if (!File.Exists(list)) return 0;
        var books = JsonSerializer.Deserialize<List<BookInfo>>(await File.ReadAllTextAsync(list, ct).ConfigureAwait(false), JsonSerializerOptions.Web) ?? [];
        var added = 0;
        foreach (var b in books)
        {
            // Künye dosyası klasörün dışını gösteremez.
            if (b.File != Path.GetFileName(b.File)) continue;
            var path = Path.GetFullPath(Path.Combine(folder, b.File));
            if (!File.Exists(path)) continue;
            bool known;
            lock (_gate) known = Query("SELECT 1 FROM documents WHERE path=$p AND stamp=$s UNION SELECT 1 FROM dismissed WHERE file=$f", r => 1, ("$p", path), ("$s", Stamp(path)), ("$f", b.File)).Count > 0;
            if (known) continue;
            doing?.Report(b);
            try { await AddAsync(path, true, ct, b).ConfigureAwait(false); added++; }
            catch (Exception e) when (e is not OperationCanceledException and not SqliteException) { }
        }
        return added;
    }

    public IReadOnlyList<LibraryDocument> Documents()
    {
        lock (_gate) return Query("SELECT d.id,d.title,d.path,d.added,(SELECT count(*) FROM passages p WHERE p.document_id=d.id),d.author,d.license FROM documents d ORDER BY d.title",
            r => new LibraryDocument(r.GetInt64(0), r.GetString(1), r.GetString(2), DateTimeOffset.Parse(r.GetString(3)), r.GetInt32(4)) { Author = r.GetString(5), License = r.GetString(6) });
    }

    public void Remove(long id)
    {
        lock (_gate)
        {
            using var t = Db.BeginTransaction();
            foreach (var path in Query("SELECT path FROM documents WHERE id=$d", r => r.GetString(0), ("$d", id))) Run("INSERT OR IGNORE INTO dismissed(file) VALUES($f)", ("$f", Path.GetFileName(path)));
            Delete(id);
            t.Commit();
        }
    }

    private void Delete(long id)
    {
        Run("DELETE FROM passage_fts WHERE rowid IN (SELECT id FROM passages WHERE document_id=$d)", ("$d", id));
        Run("DELETE FROM documents WHERE id=$d", ("$d", id));
    }

    public IReadOnlyList<Passage> Search(string query, int limit = 4) => Search([query], limit);

    /// <summary>
    /// Her sorgu iki kez aranır: bütün kavramların birlikte geçtiği pasajlar ve herhangi birinin geçtiği pasajlar. Sıralamalar birleştirilir;
    /// böylece bir konuyu gerçekten anlatan pasaj, tek sözcüğü çok yineleyenin önüne geçer. Bir belge listeyi tek başına dolduramaz.
    /// </summary>
    public IReadOnlyList<Passage> Search(IReadOnlyList<string> queries, int limit)
    {
        var score = new Dictionary<long, double>();
        lock (_gate)
        {
            foreach (var q in queries.Take(5))
            {
                var terms = QueryTerms.Of(q);
                if (terms.Count == 0) continue;
                Add(string.Join(" OR ", terms), 1);
                if (terms.Count > 1) Add(string.Join(" AND ", terms), 1.6);
                // Uzun soruda bütün sözcükler bir arada geçmez; ikişer ikişer yakın geçenler aranır.
                if (terms.Count > 3) Add(string.Join(" OR ", terms.SelectMany((a, i) => terms.Skip(i + 1).Take(3).Select(b => $"({a} AND {b})"))), 1.2);
            }
            var found = new List<(Passage P, long Document)>();
            foreach (var id in score.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Select(x => x.Key))
            {
                if (found.Count == limit) break;
                var (p, d) = Load(id);
                // Komşu pasajlar aynı cümleyi paylaşır; çevresi istenirse Around verir.
                if (found.Any(x => Math.Abs(x.P.Id - id) == 1) || found.Count(x => x.Document == d) >= Math.Max(2, limit / 3)) continue;
                found.Add((p, d));
            }
            return [.. found.Select(x => x.P)];
        }

        void Add(string match, double weight)
        {
            var rank = 0;
            foreach (var id in Query("SELECT rowid FROM passage_fts WHERE passage_fts MATCH $q ORDER BY bm25(passage_fts, 2.5, 1.0) LIMIT 60", r => r.GetInt64(0), ("$q", match)))
                score[id] = score.GetValueOrDefault(id) + weight / (20 + rank++);
        }
    }

    private (Passage, long) Load(long id) => Query("SELECT p.id,d.title,p.heading,p.page,p.body,d.id FROM passages p JOIN documents d ON d.id=p.document_id WHERE p.id=$i",
        r => (new Passage(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4)), r.GetInt64(5)), ("$i", id))[0];

    /// <summary>Bir pasajın aynı belgede hemen öncesi ve sonrası.</summary>
    public IReadOnlyList<Passage> Around(string sourceId)
    {
        if (sourceId.Length < 2 || sourceId[0] != 'K' || !long.TryParse(sourceId.AsSpan(1), out var id)) return [];
        lock (_gate) return [.. Query("SELECT q.id FROM passages p JOIN passages q ON q.document_id=p.document_id AND q.id BETWEEN p.id-1 AND p.id+2 WHERE p.id=$i ORDER BY q.id", r => r.GetInt64(0), ("$i", id)).Select(x => Load(x).Item1)];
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

    private long LastId() => Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];

    private static SqliteCommand Command(SqliteConnection db, string sql, (string, object?)[] args)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (n, v) in args) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return c;
    }

    private void Run(string sql, params (string, object?)[] args) => Run(Db, sql, args);
    private static void Run(SqliteConnection db, string sql, params (string, object?)[] args) { using var c = Command(db, sql, args); c.ExecuteNonQuery(); }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args) => Query(Db, sql, map, args);
    private static List<T> Query<T>(SqliteConnection db, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var c = Command(db, sql, args);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    public void Dispose()
    {
        try { Db.Dispose(); }
        catch (SqliteException) { }
    }
}
