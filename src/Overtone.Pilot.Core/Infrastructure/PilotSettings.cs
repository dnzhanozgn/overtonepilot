using System.Text.Json;

namespace Overtone.Pilot.Core.Infrastructure;

public sealed class PilotSettings
{
    /// <summary>Arayüz dili. Eski sürümlerin hiç sorulmadan yazdığı "Language" alanı okunmaz.</summary>
    public string UiLanguage { get; set; } = Localization.L.Default;
    public string Model { get; set; } = "claude-opus-5-6";
    /// <summary>Çalışma hızı: low hızlı, medium dengeli, high özenli. max, eski sürümlerden kalma en derin düzeydir ve özenli sayılır.</summary>
    public string Effort { get; set; } = "medium";
    /// <summary>Sesi dinleyen Gemini modeli.</summary>
    public string GeminiModel { get; set; } = "gemini-helium";
    /// <summary>Kullanıcı bir kez "her zaman" dedi: Pilot'un dinlemesi için ses kopyası her seferinde sorulmadan Google'a gider.</summary>
    public bool AskBeforeListening { get; set; }
    /// <summary>Kullanıcı, konuşmasının yazıya çevrilmek için Google'a gittiğini okudu ve kabul etti.</summary>
    public bool VoiceAllowed { get; set; }
    public string? ServerPath { get; set; }
    /// <summary>Live bir kez bağlandı; Control Surface seçimi yapılmış demektir.</summary>
    public bool LiveLinkedOnce { get; set; }
    public bool Topmost { get; set; }
    /// <summary>Açıkken her ileti, gidecek özet onaylandıktan sonra yollanır. Kapalıyken özet yine sohbette durur; ekran karesi her durumda sorulur.</summary>
    public bool AskBeforeSending { get; set; }
    public double WindowWidth { get; set; } = 860;
    public double WindowHeight { get; set; } = 760;
    /// <summary>Kapalıyken Pilot her zamanki gibi görev çubuğuna iner, kedi görünmez.</summary>
    public bool ShowMono { get; set; } = true;
    /// <summary>Küçültülmüş görünümün sürüklenip bırakıldığı yer, ekran pikseli. Boşsa sağ alt köşe.</summary>
    public int? MonoX { get; set; }
    public int? MonoY { get; set; }
    /// <summary>Suno, hesabın planı ses üretmeye yetmediği için geri çevirdi. Yeniden bağlanınca sıfırlanır.</summary>
    public bool SunoPlanTooSmall { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static PilotSettings Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<PilotSettings>(File.ReadAllText(path), Options) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, path, true);
    }
}
