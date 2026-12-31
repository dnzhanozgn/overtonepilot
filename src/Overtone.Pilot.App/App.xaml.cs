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

namespace Overtone.Pilot.App;

public partial class App : Application, IDialogs
{
    private Mutex? _instance;
    private MainViewModel? _main;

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
        L.Use(settings.Language);
        var connection = new LiveConnection((p, ct) => McpProcessHost.StartAsync(p, log, ct), () => LiveInstallation.FindServer(settings.ServerPath), log);
        var keys = new WindowsCredentialStore();
        var services = new PilotServices(settings, paths, log, connection, new LockBook(), new StopGate(), new Journal(paths.Journal), new McpAudioAnalysis(() => connection.Gateway),
            new AbPlayer(), new Library(paths.Library), new ClaudeProvider(keys, () => settings), keys, new Win32ScreenHost(), this,
            a => { if (Dispatcher.CheckAccess()) a(); else Dispatcher.BeginInvoke(a, DispatcherPriority.Normal); });
        _main = new MainViewModel(services);
        MainWindow = new MainWindow(_main, settings);
        MainWindow.Show();
        _ = _main.PollAsync();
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
    public void OpenScreen() => new ScreenWindow(_main!) { Owner = MainWindow }.ShowDialog();

    protected override void OnExit(ExitEventArgs e) { _instance?.Dispose(); base.OnExit(e); }
}
