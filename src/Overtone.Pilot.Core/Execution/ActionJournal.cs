using System.Text.Json;
using System.Text.Json.Serialization;
using Overtone.Pilot.Core.Infrastructure;

namespace Overtone.Pilot.Core.Execution;

/// <summary>Araç çağrılarının günlüğü. Çağrıdan önce diske iner; aynı kimliğin son satırı geçerlidir.</summary>
public sealed class ActionJournal
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private readonly List<ActionRecord> _items = [];
    private readonly Lock _gate = new();

    /// <param name="background">Kayıtlar arkada okunur; ilk isteyen, okuma bitene kadar bekler.</param>
    public ActionJournal(string path, bool background = false)
    {
        _path = path;
        if (background) Loaded = Task.Run(Load); else Load();
    }

    public Task Loaded { get; } = Task.CompletedTask;

    private void Load()
    {
        if (!File.Exists(_path)) return;
        foreach (var line in File.ReadLines(_path))
            try { if (JsonSerializer.Deserialize<ActionRecord>(line, Options) is { } r) Upsert(r.Status == JournalStatus.Pending ? r with { Status = JournalStatus.Unknown } : r); }
            catch (JsonException) { }
    }

    public event Action? Changed;
    public IReadOnlyList<ActionRecord> Items { get { Loaded.GetAwaiter().GetResult(); lock (_gate) return [.. _items]; } }

    public void Record(ActionRecord r)
    {
        Loaded.GetAwaiter().GetResult();
        lock (_gate)
        {
            JsonLines.Append(_path, JsonSerializer.SerializeToUtf8Bytes(r, Options));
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
