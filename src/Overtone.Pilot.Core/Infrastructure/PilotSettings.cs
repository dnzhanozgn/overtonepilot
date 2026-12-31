using System.Text.Json;

namespace Overtone.Pilot.Core.Infrastructure;

public sealed class PilotSettings
{
    public string Language { get; set; } = "tr";
    public string Model { get; set; } = "claude-opus-5-6";
    public string Effort { get; set; } = "medium";
    public string? ServerPath { get; set; }
    public bool Topmost { get; set; }
    /// <summary>Açıkken her ileti, gidecek özet onaylandıktan sonra yollanır.</summary>
    public bool ConfirmCloudSummary { get; set; } = true;
    public double WindowWidth { get; set; } = 860;
    public double WindowHeight { get; set; } = 760;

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
