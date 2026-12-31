namespace Overtone.Pilot.Core.Infrastructure;

public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BeyondIQ Labs", "Overtone Pilot");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }
    public string Settings => Path.Combine(Root, "settings.json");
    public string Actions => Path.Combine(Root, "actions.jsonl");
    public string Journal => Path.Combine(Root, "journal.jsonl");
    public string Library => Path.Combine(Root, "library.db");
    public string Log => Path.Combine(Root, "pilot.log");
}
