using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.App.Views;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Knowledge;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Screen;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.App;

public partial class App : Application, IDialogs
{
    static App() => LearnStartup(new(Environment.GetEnvironmentVariable("OVERTONE_PILOT_DATA")), AppContext.BaseDirectory);

    /// <summary>Açılışı hızlandırır: önceki açılışta derlenen kod, pencere kurulurken öteki çekirdeklerde hazırlanır. Yapılamazsa uygulama yalnız daha yavaş açılır.</summary>
    internal static void LearnStartup(AppPaths paths, string app)
    {
        try
        {
            // Kayıt yalnız onu yazan derlemeye uyar.
            var name = "pilot-" + typeof(App).Assembly.GetName().Version!.ToString(3);
            Directory.CreateDirectory(paths.Startup);
            foreach (var old in Directory.GetFiles(paths.Startup, "pilot-*").Where(f => Path.GetFileName(f) != name)) File.Delete(old);
            var mine = Path.Combine(paths.Startup, name);
            // Paketle gelen kayıt, yeni sürümün ilk açılışını da hızlandırır.
            if (!File.Exists(mine) && File.Exists(Path.Combine(app, name))) File.Copy(Path.Combine(app, name), mine);
            System.Runtime.ProfileOptimization.SetProfileRoot(paths.Startup);
            System.Runtime.ProfileOptimization.StartProfile(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private Mutex? _instance;
    private MainViewModel? _main;

    private static void PrepareLive(AppPaths paths, PilotLog log)
    {
        try
        {
            if (BridgeFiles.Installed() == true || LiveInstallation.UserLibraries().Count == 0) return;
            // Kaldırma programı Live'a konan parçaları bu listeden bulur.
            File.WriteAllLines(paths.LiveFolders, BridgeFiles.Install());
            log.Write("live: parçalar kuruldu");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write("live: " + e.Message); }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // İki Pilot aynı seti ve günlüğü paylaşamaz; yürütücü kilidi süreç içindir.
        _instance = new Mutex(true, @"Local\BeyondIQ.Overtone.Pilot", out var first);
        if (!first) { MessageBox.Show(L.T("ui.alreadyRunning"), "Overtone Pilot"); Shutdown(); return; }

        // Geliştirme denemeleri kullanıcının ayar ve günlüğüne karışmasın diye veri klasörü değiştirilebilir.
        var paths = new AppPaths(Environment.GetEnvironmentVariable("OVERTONE_PILOT_DATA"));
        var log = new PilotLog(paths.Log);
        DispatcherUnhandledException += (_, x) => { log.Write("ui: " + x.Exception); MessageBox.Show(PilotLog.Redact(x.Exception.Message), "Overtone Pilot"); x.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, x) => { log.Write("task: " + x.Exception); x.SetObserved(); };
        var settings = PilotSettings.Load(paths.Settings);
        L.Use(settings.UiLanguage);
        var connection = new LiveConnection(async (p, ct) => new BridgedHost(await McpProcessHost.StartAsync(p, log, ct).ConfigureAwait(false), new PilotBridge(PilotBridge.DefaultStateFile)), () => LiveInstallation.FindServer(settings.ServerPath), log);
        // Live'ın parçaları kullanıcıya iş bırakmadan yerine konur. Deneme verisiyle açılınca gerçek klasöre dokunulmaz.
        Action? prepareLive = Environment.GetEnvironmentVariable("OVERTONE_PILOT_DATA") is null ? () => PrepareLive(paths, log) : null;
        if (prepareLive is not null) _ = Task.Run(prepareLive);
        // En uzun bekleyiş sunucunun açılışıdır; pencere hazırlanırken başlar.
        _ = Task.Run(async () => { try { await connection.EnsureServerAsync(CancellationToken.None); } catch (OperationCanceledException) { } });
        var library = new Library(paths.Library, true);
        var journal = new Journal(paths.Journal, true);
        var keys = new WindowsCredentialStore();
        var ears = new WindowsCredentialStore(WindowsCredentialStore.Gemini);
        var suno = new SunoAccount(new WindowsCredentialStore(WindowsCredentialStore.Suno), log: log, toolsFile: paths.SunoTools);
        // Live bu dosyalara bağlanır; uygulama kaldırılsa da silinmeyen, kullanıcının bildiği bir klasörde durur.
        var sounds = new SunoSounds(suno, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Overtone Pilot", "Suno"), log: log);
        var listener = new GeminiListener(ears, () => settings, log: log);
        var services = new PilotServices(settings, paths, log, connection, new LockBook(), new StopGate(), journal, new McpAudioAnalysis(() => connection.Gateway, () => LiveInstallation.IsBundled(LiveInstallation.FindServer(settings.ServerPath))),
            new AbPlayer(), library, new ClaudeProvider(keys, () => settings, log: log), keys, listener, ears, new Win32ScreenHost(),
            suno, sounds, this,
            a => { if (Dispatcher.CheckAccess()) a(); else Dispatcher.BeginInvoke(a, DispatcherPriority.Normal); }) { LoadInBackground = true, PrepareLive = prepareLive, Microphone = new WindowsMicrophone(), Transcriber = listener };
        _main = new MainViewModel(services);
        MainWindow = new MainWindow(_main, settings);
        MainWindow.ContentRendered += (_, _) => log.Write($"startup: pencere {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms");
        MainWindow.Show();
        _ = _main.PollAsync();
        _ = _main.SyncBooksAsync();
        if (e.Args.Where(File.Exists).ToList() is { Count: > 0 } files) _ = _main.DropAsync(files);
    }

    public string? PickAudio()
    {
        var d = new OpenFileDialog { Filter = L.T("ui.audioFilter") };
        return d.ShowDialog(MainWindow) == true ? d.FileName : null;
    }

    public string? PickServer()
    {
        var d = new OpenFileDialog { Filter = "mcp-server-ableton-live.exe|mcp-server-ableton-live.exe", Title = L.T("ui.pickServer") };
        return d.ShowDialog(MainWindow) == true ? d.FileName : null;
    }

    public IReadOnlyList<string> PickDocuments()
    {
        var d = new OpenFileDialog { Filter = "PDF, Markdown, TXT|*.pdf;*.md;*.markdown;*.txt", Multiselect = true };
        return d.ShowDialog(MainWindow) == true ? d.FileNames : [];
    }

    public void OpenSettings() => new SettingsWindow(new SettingsViewModel(_main!.Services)) { Owner = MainWindow }.ShowDialog();
    public void OpenConnections() => new ConnectionsWindow(new ConnectionsViewModel(_main!)) { Owner = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? MainWindow }.ShowDialog();
    public void OpenScreen() => new ScreenWindow(_main!) { Owner = MainWindow }.ShowDialog();

    public void OpenBrowser(Uri address)
    {
        // Kabuk yalnız web adresi açar; dosya veya komut buradan çalıştırılamaz.
        if (address.Scheme != Uri.UriSchemeHttps) throw new ArgumentException(address.Scheme);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    protected override void OnExit(ExitEventArgs e) { _instance?.Dispose(); base.OnExit(e); }
}
