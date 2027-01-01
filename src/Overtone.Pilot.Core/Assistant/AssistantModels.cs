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
    /// <summary>Kanal kimliğine göre Arrangement klipleri. Okunamayan kanal burada yer almaz.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ArrangementClip>> Arrangement { get; init; } = new Dictionary<string, IReadOnlyList<ArrangementClip>>();
    /// <summary>AbletonMCP araç listesi; konuşmada bir kez gider ki model her işte yeniden sormasın.</summary>
    public string Reference { get; init; } = "";
    /// <summary>Session'daki MIDI kliplerinin notaları; konuşmada bir kez, araç listesiyle birlikte gider.</summary>
    public string Music { get; init; } = "";
    /// <summary>Kullanıcı kendi parçasının düzenlenmesini istedi; plan yeni kanal veya üretilmiş parça ekleyemez.</summary>
    public bool KeepMaterial { get; init; }
    /// <summary>Kullanıcı projeyi yorumlamasını istedi. Uygulamanın söylediği selam; model yeniden selam vermesin diye gider. Doluysa bu turda plan yoktur.</summary>
    public string Greeting { get; init; } = "";
    /// <summary>Uygulamanın dili. Kullanıcı başka dilde yazdıysa model onun dilinde yanıtlar.</summary>
    public string Language { get; init; } = "";
    /// <summary>Pilot'un bir seçim kartıyla karşıladığı, kullanıcı kartı geçip yeni bir şey yazınca yanıtsız kalan iletiler.</summary>
    public string Unanswered { get; init; } = "";
    /// <summary>Bu turu kullanıcı değil uygulama başlattı: yarım kalan ya da sıradaki aşama.</summary>
    public bool Auto { get; init; }
    /// <summary>Pilot'un kendisi: sürüm, model ve kitaplık. Yalnız değişince gider.</summary>
    public string About { get; init; } = "";
    /// <summary>Pilot'un bu sette yaptıkları, durumlarıyla. Yalnız değişince gider.</summary>
    public string Work { get; init; } = "";
    /// <summary>Kullanıcının seçtiği çalışma hızı: low, high ya da max. Başka her değer dengelidir ve gitmez.</summary>
    public string Speed { get; init; } = "";
    /// <summary>Dinleme açık mı, elde hangi sesler var.</summary>
    public string Listening { get; init; } = "";
    /// <summary>Modelin henüz görmediği dinleme sonuçları.</summary>
    public string Heard { get; init; } = "";
    /// <summary>Kullanıcı Suno'ya girmiş ve planı ses üretmeye yetiyor. Değilse yeni parçaları Pilot MIDI olarak yazar.</summary>
    public bool Suno { get; init; }
}

public sealed record PayloadPart(string Tag, string Text);

/// <summary>Kullanıcının gördüğü özet ile gönderilen içerik aynı nesnedir.</summary>
public sealed record CloudPayload(IReadOnlyList<PayloadPart> Parts, ScreenFrame? Screen)
{
    public string Preview => string.Join("\n\n", Parts.Select(p => $"<{p.Tag}>\n{p.Text}\n</{p.Tag}>"));
}

public sealed record ModelReply(string Reply, string Goal, IReadOnlyList<string> Constraints, string? SectionQuestion, IReadOnlyList<DraftProposal> Options, ScreenActionDraft? ScreenAction)
{
    /// <summary>Yanıtın dayandığı kitap pasajları.</summary>
    public IReadOnlyList<string> SourceIds { get; init; } = [];
    /// <summary>Suno'dan istenen ses.</summary>
    public Suno.SoundDraft? Sound { get; init; }
}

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
    string SearchLibrary(IReadOnlyList<string> queries, string? around) => throw new InvalidOperationException();
    Task<string> ListenAsync(ListenRequest request, CancellationToken ct) => throw new InvalidOperationException();
}

public sealed record ToolRead(string Tool, string Request, string Result);

/// <summary>Pilot'un tur sürerken kullanıcıya söyledikleri: ara söz, yazılmakta olan yanıt veya planın kaçıncı adımında olduğu.</summary>
public enum SpeechKind { Note, Reply, Plan }
public sealed record Speech(SpeechKind Kind, string Text, int Steps = 0);

public interface IModelProvider
{
    bool HasKey { get; }
    /// <summary>Gönderimden önce bağlantıyı hazırlar. Modele bir şey göndermez.</summary>
    Task WarmAsync(CancellationToken ct) => Task.CompletedTask;
    Task<ModelReply> SendAsync(CloudPayload payload, IModelReadTools tools, IProgress<ToolRead>? sent, IProgress<Speech>? speech, CancellationToken ct);
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct);
    void ResetConversation();
}

public sealed record PreparedProposal(Proposal Proposal, PlanContext? Context)
{
    public string? Next { get; init; }
    public bool HasActions { get; init; }
}

public sealed record TurnResult(string Reply, string Goal, IReadOnlyList<string> Constraints, string? SectionQuestion, Section? SuggestedSection, IReadOnlyList<PreparedProposal> Options, ScreenActionDraft? ScreenAction)
{
    /// <summary>Yanıtta ve önerilerde kullanılan pasajlar; yalnız bu konuşmada modele gerçekten gösterilenler.</summary>
    public IReadOnlyList<Passage> Sources { get; init; } = [];
    public IReadOnlyList<Passage> ReplySources { get; init; } = [];
    /// <summary>Kullanıcıya önerilecek Suno sesi. Kredi, kullanıcı karttaki düğmeye basınca harcanır.</summary>
    public Suno.SoundDraft? Sound { get; init; }
}
