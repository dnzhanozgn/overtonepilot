using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overtone.Pilot.Core.Execution;

/// <summary>Araç çağrılarının günlüğü. Çağrıdan önce diske iner; aynı kimliğin son satırı geçerlidir.</summary>
public sealed class ActionJournal
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private readonly List<ActionRecord> _items = [];
    private readonly Lock _gate = new();

    public ActionJournal(string path)
    {
        _path = path;
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
            try { if (JsonSerializer.Deserialize<ActionRecord>(line, Options) is { } r) Upsert(r.Status == JournalStatus.Pending ? r with { Status = JournalStatus.Unknown } : r); }
            catch (JsonException) { }
    }

    public event Action? Changed;
    public IReadOnlyList<ActionRecord> Items { get { lock (_gate) return [.. _items]; } }

    public void Record(ActionRecord r)
    {
        lock (_gate)
        {
            using (var f = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                f.Write(JsonSerializer.SerializeToUtf8Bytes(r, Options));
                f.WriteByte((byte)'\n');
                f.Flush(true);
            }
            Upsert(r);
        }
        Changed?.Invoke();
    }

    private void Upsert(ActionRecord r)
    {
        var i = _items.FindIndex(x => x.Id == r.Id);
        if (i < 0) _items.Add(r); else _items[i] = r;
    }
}
