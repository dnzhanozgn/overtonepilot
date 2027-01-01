using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Core.Assistant;

/// <summary>
/// "Aranje et" kullanıcının kendi parçalarını dizmek demektir, yeni bir beat yazmak değil. Bu ayrımı model değil uygulama tutar:
/// düzenleme isteğinden sonra, kullanıcı açıkça yeni bir şey istemedikçe plan kanal açamaz ve nota yazamaz.
/// </summary>
public static partial class OwnMaterial
{
    /// <summary>true: yalnız kendi malzemesi. false: yeni parça istedi. null: bu ileti kararı değiştirmez.</summary>
    public static bool? Decide(string message)
    {
        if (message.Trim() == L.T("ui.try1")) return true;
        var t = TextFold.Fold(message);
        if (Phrases.Has("cmd.noAdd", message) || Refuses().IsMatch(t)) return true;
        return Asks().IsMatch(t) || Phrases.Has("cmd.add", message) ? false : Arranges().IsMatch(t) || Phrases.Has("cmd.arrange", message) ? true : null;
    }

    /// <summary>"Projeyi incele": iş emri değil, sohbet açılışı. Yanıtı plan değil yorumdur.</summary>
    public static bool AsksReview(string message) => message.Trim() == L.T("ui.startInspect") || Phrases.Is("cmd.review", message) || Review().IsMatch(TextFold.Fold(message.Trim()));

    [GeneratedRegex(@"^(\w+[,!.]? )?((bu|su) )?(proje|parca|sarki|beat|set)\w* (bir )?(incele|bak|yorumla|degerlendir)(r misin|sana|sene|yalim|ar misin)?[.!?]*$")] private static partial Regex Review();

    /// <summary>Hazır beat ve melodi üreteçleri. Parçayı dinlemeden rastgele bir şey koydukları için hiçbir istekte plana giremez.</summary>
    public static bool Generates(DraftAction a) => a.Tool == "apply_recipe" || a.Tool.StartsWith("generate_", StringComparison.Ordinal);

    /// <summary>Sıfırdan nota yazan eylem. Suno kullanılabiliyorsa yeni sesler oradan gelir; Suno yoksa Pilot parçaya göre MIDI yazar.</summary>
    public static bool Composes(DraftAction a) => a.Tool is "write_clip_notation" or "create_arrangement_clip" || a.Tool == "create_clip" && a.Arguments["audio_path"] is null;

    public static bool Adds(DraftAction a) => a.Tool is "setup_session" or "apply_recipe" || a.Tool.StartsWith("generate_", StringComparison.Ordinal)
        || a.Tool is "write_clip_notation" or "create_clip" or "write_arrangement_notes" or "create_arrangement_clip" || a.Tool == "edit_notes" && a.Arguments["add"] is JsonArray { Count: > 0 }
        || a.Tool == "create_track" && (string?)a.Arguments["kind"] is not "return";

    [GeneratedRegex(@"\b(ekle|ekler|eklesen|eklesene|ekleyelim|ekleyip|ekleyerek|ekleyebilir\w*|yaz|yazar|yazsana|yazalim|yazip|bestele\w*)\b|\b(uret|olustur)(?!me|ma)\w*|\b(davul|beat|bas|bass|melodi|akor|pad|lead|synth|ritim|perkusyon|arpej)\w*\s+(yap|kur|koy|lazim|gerek|istiyorum)(?!ma\b|ma[yd])\w*")]
    private static partial Regex Asks();
    [GeneratedRegex(@"\b(ekleme|eklemeden|eklemeyin|yeni \w+ istemiyorum)\b")] private static partial Regex Refuses();
    [GeneratedRegex(@"\baranj|\baranje|\bduzenle|\bduzeni|\bdizil|\buzat|\byapisini|\bgecis|\bmix|\bmiks|\bmaster|\bsadelestir")] private static partial Regex Arranges();
}
