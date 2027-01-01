using System.Text.Json;
using System.Text.Json.Serialization;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Core.Execution;

public enum JournalStatus { Pending, Verified, Mismatch, NotApplied, Unknown, Undone }

public sealed record JournalEntry(
    string Id, DateTimeOffset Time, SetIdentity Set, StepTarget Target, string Proposal, double OldValue, string? OldDisplay, double? RequestedValue, string? RequestedDisplay,
    JournalStatus Status = JournalStatus.Pending, double? ReadBack = null, string? ReadBackDisplay = null, string? OperationId = null, string? Note = null, bool Kept = false)
{
    /// <summary>Planın dayanağı; Pilot sonradan "neden" sorusunu tahminle değil kayıttan yanıtlasın diye.</summary>
    public string? Basis { get; init; }
    [JsonIgnore] public bool CanUndo => !Kept && ReadBack is not null && (Status is JournalStatus.Verified or JournalStatus.Mismatch);
}

/// <summary>Eski değer, yazmadan önce diske iner. Her durum değişikliği yeni satırdır; son satır geçerlidir.</summary>
public sealed class Journal
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private readonly List<JournalEntry> _entries = [];
    private readonly Lock _gate = new();

    /// <param name="background">Kayıtlar arkada okunur; ilk isteyen, okuma bitene kadar bekler.</param>
    public Journal(string path, bool background = false)
    {
        _path = path;
        if (background) Loaded = Task.Run(Load); else Load();
    }

    public Task Loaded { get; } = Task.CompletedTask;

    private void Load()
    {
        if (!File.Exists(_path)) return;
        foreach (var line in File.ReadLines(_path))
        {
            JournalEntry? e;
            try { e = JsonSerializer.Deserialize<JournalEntry>(line, Options); } catch (JsonException) { continue; }
            if (e is not null) Upsert(e);
        }
        // Uygulama yazma sırasında kapandıysa sonucu bilinmiyor.
        for (var i = 0; i < _entries.Count; i++)
            if (_entries[i].Status == JournalStatus.Pending) _entries[i] = _entries[i] with { Status = JournalStatus.Unknown };
    }

    public event Action? Changed;
    public IReadOnlyList<JournalEntry> Entries { get { Loaded.GetAwaiter().GetResult(); lock (_gate) return [.. _entries]; } }

    public void Record(JournalEntry e)
    {
        Loaded.GetAwaiter().GetResult();
        lock (_gate)
        {
            JsonLines.Append(_path, JsonSerializer.SerializeToUtf8Bytes(e, Options));
            Upsert(e);
        }
        Changed?.Invoke();
    }

    private void Upsert(JournalEntry e)
    {
        var i = _entries.FindIndex(x => x.Id == e.Id);
        if (i < 0) _entries.Add(e); else _entries[i] = e;
    }
}
