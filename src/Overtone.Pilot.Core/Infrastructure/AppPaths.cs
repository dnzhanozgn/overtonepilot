namespace Overtone.Pilot.Core.Infrastructure;

public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BeyondIQ Labs", "Overtone Pilot");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }
    public string LiveFolders => Path.Combine(Root, "live-folders.txt");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Actions => Path.Combine(Root, "actions.jsonl");
    public string Journal => Path.Combine(Root, "journal.jsonl");
    public string Library => Path.Combine(Root, "library.db");
    /// <summary>books.json ile birlikte gelen kitaplar. Yalnız bu bilgisayarda durur.</summary>
    public string Books => Path.Combine(Root, "Books");
    /// <summary>Suno'nun sunduğu araçların son listesi. Hesap bilgisi içermez.</summary>
    public string SunoTools => Path.Combine(Root, "suno-tools.json");
    /// <summary>.NET'in açılışta hangi kodu derlediğinin kaydı; sonraki açılışta bunlar arka planda hazırlanır. Silinirse yeniden oluşur.</summary>
    public string Startup => Path.Combine(Root, "startup");
    public string Log => Path.Combine(Root, "pilot.log");
}
