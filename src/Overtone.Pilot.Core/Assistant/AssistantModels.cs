using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;

namespace Overtone.Pilot.Core.Assistant;

public enum PilotMode { Inspect, Plan }

public sealed record ScreenFrame(string WindowTitle, byte[] Png, int Width, int Height);

public sealed record ScreenActionDraft(int X, int Y, string Target, string Reason);

/// <summary>Bir turda modele gidebilecek her şey. Bulut özeti yalnız bu nesneden üretilir.</summary>
public sealed record TurnInput(
    string Message, PilotMode Mode, SessionInfo? Session, Snapshot? Snapshot, Section? Section, IReadOnlyList<string> SelectedTrackIds, IReadOnlyList<string> LockedTrackIds,
    IReadOnlyList<(AudioSource Source, AudioReport Report)> Measurements, AudioComparison? Comparison, IReadOnlyList<Passage> Passages, IReadOnlyList<string> Preferences,
    string Goal, IReadOnlyList<string> Constraints, ScreenFrame? Screen = null)
{
    /// <summary>Son onaylanan planın adım adım sonucu; modelin yarım kalan işi sürdürebilmesi için.</summary>
    public IReadOnlyList<string> LastResults { get; init; } = [];
}

public sealed record PayloadPart(string Tag, string Text);

/// <summary>Kullanıcının gördüğü özet ile gönderilen içerik aynı nesnedir.</summary>
public sealed record CloudPayload(IReadOnlyList<PayloadPart> Parts, ScreenFrame? Screen)
{
    public string Preview => string.Join("\n\n", Parts.Select(p => $"<{p.Tag}>\n{p.Text}\n</{p.Tag}>"));
}

public sealed record ModelReply(string Reply, string Goal, IReadOnlyList<string> Constraints, string? SectionQuestion, IReadOnlyList<DraftProposal> Options, ScreenActionDraft? ScreenAction);

public enum ModelFailure { NoKey, BadKey, NoCredit, RateLimited, UnknownModel, Refused, Offline, Server, BadOutput }

public sealed class ModelException(ModelFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public ModelFailure Failure { get; } = failure;
}

/// <summary>Modelin isteyebileceği salt okunur araçlar. Sonuçlar da kullanıcıya gösterilen gönderim kaydına yazılır.</summary>
public interface IModelReadTools
{
    Task<string> ReadTrackDevicesAsync(string trackId, int? deviceIndex, string? query, CancellationToken ct);
    Task<string> ReadArrangementAsync(IReadOnlyList<string> trackIds, CancellationToken ct);
    Task<string> CatalogAsync(IReadOnlyList<string> names, CancellationToken ct) => throw new InvalidOperationException();
    Task<string> LiveReadAsync(string tool, string arguments, CancellationToken ct) => throw new InvalidOperationException();
    Task<string> DevicesAsync(CancellationToken ct) => throw new InvalidOperationException();
    Task<string> CheckActionsAsync(IReadOnlyList<DraftAction> actions, CancellationToken ct) => throw new InvalidOperationException();
}

public sealed record ToolRead(string Tool, string Request, string Result);

public interface IModelProvider
{
    bool HasKey { get; }
    Task<ModelReply> SendAsync(CloudPayload payload, IModelReadTools tools, IProgress<ToolRead>? sent, CancellationToken ct);
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);
    void ResetConversation();
}

public sealed record PreparedProposal(Proposal Proposal, PlanContext? Context);

public sealed record TurnResult(string Reply, string Goal, IReadOnlyList<string> Constraints, string? SectionQuestion, Section? SuggestedSection, IReadOnlyList<PreparedProposal> Options, ScreenActionDraft? ScreenAction);
