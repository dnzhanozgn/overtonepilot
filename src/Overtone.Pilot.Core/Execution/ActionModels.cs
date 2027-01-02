using System.Text.Json.Nodes;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Core.Execution;

/// <summary>Modelin istediği AbletonMCP çağrısı. Denetlenip ActionStep'e dönmeden çalıştırılamaz.</summary>
public sealed record DraftAction(string Tool, JsonObject Arguments, string Summary);

public sealed record ActionTrack(int Index, string? Id);

/// <summary>
/// Kullanıcının gördüğü ve onayladığı çağrının kendisi. Title ve Detail çağrıdan üretilir, Summary modelin açıklamasıdır.
/// Track.Id boşsa kanal bu planın önceki adımında oluşacaktır.
/// </summary>
public sealed record ActionStep(string Id, string Tool, JsonObject Arguments, string Title, string Detail, string Summary, IReadOnlyList<ActionTrack> Tracks, bool Reversible, string? Warning = null, string? DeviceName = null, IReadOnlyDictionary<string, ActionCell>? Before = null)
{
    /// <summary>Tarayıcıdan yüklenecek öğenin adı; adres yüklemeden hemen önce bu adla tazelenir.</summary>
    public string? Item { get; init; }
}

public sealed record ActionCell(JsonNode? Value, string? Display, string Label);

public enum ActionOutcome { Verified, Accepted, Mismatch, NotApplied, Unknown, Stale, Blocked, Stopped, NotRun }

public sealed record ActionResult(ActionStep Step, ActionOutcome Outcome, string Message)
{
    public bool Ok => Outcome is ActionOutcome.Verified or ActionOutcome.Accepted;
}

public enum UndoKind { Settings, Track, Device, Clip, Notes, Arrangement, Bridge, Return, Automation, Routing, Move }

/// <summary>Geri almak için gereken eski durum ve Pilot'un bıraktığı son durum. İkincisi değiştiyse geri alınmaz.</summary>
public sealed record ActionUndo(UndoKind Kind, JsonObject Data);

public sealed record ActionRecord(string Id, string Batch, DateTimeOffset Time, SetIdentity Set, string Proposal, string Tool, JsonObject Arguments, string Title, string Detail, IReadOnlyList<string> TrackIds,
    JournalStatus Status = JournalStatus.Pending, string? Note = null, ActionUndo? Undo = null, bool Kept = false)
{
    /// <summary>Planın dayanağı.</summary>
    public string? Basis { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool CanUndo => !Kept && Undo is not null && (Status is JournalStatus.Verified or JournalStatus.Mismatch);
}
