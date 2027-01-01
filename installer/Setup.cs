// Overtone Pilot kurulumu. Windows 10 ve 11'le gelen .NET Framework'ün derleyicisiyle (C# 5) derlenir; ek paket gerekmez.
// Setup:      paketi içinde taşır, kullanıcının kendi klasörüne kurar. Yönetici izni istemez, internete bağlanmaz.
// Uninstall:  aynı kodun paketsiz hâli (UNINSTALL). Yalnız kurulumun yazdığı dosyaları siler; ayarlar, anahtarlar ve kitaplık kalır.
// Sessiz kullanım: /S   Başka klasör: /D="C:\..."   Çıkış: 0 tamam, 1 hata, 2 Pilot açık.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("Overtone Pilot Setup")]
[assembly: AssemblyProduct("Overtone Pilot")]
[assembly: AssemblyCompany("BeyondIQ Labs")]
[assembly: AssemblyCopyright("© BeyondIQ Labs. MIT License.")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.6.2", FrameworkDisplayName = ".NET Framework 4.6.2")]

namespace Overtone.Pilot.Setup
{
    public sealed class PilotRunningException : Exception { }

    /// <summary>Kurulumun dosya ve kayıt işleri. Pencere bilmez.</summary>
    public static class Package
    {
        public const string App = "OvertonePilot.exe", Remover = "Uninstall.exe", List = "installed-files.txt", Name = "Overtone Pilot";
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OvertonePilot";

        public static string DefaultFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name); } }
        public static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }
        public static string StartShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk"); } }
        public static string DesktopShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk"); } }
        public static bool IsInstalled(string dir) { return File.Exists(Path.Combine(dir, List)) && File.Exists(Path.Combine(dir, App)); }

        /// <summary>Bu klasörden açılmış Pilot. Başka yerdeki taşınabilir kopyaya dokunulmaz.</summary>
        public static List<Process> Running(string dir)
        {
            var mine = Path.GetFullPath(Path.Combine(dir, App));
            return Process.GetProcessesByName("OvertonePilot").Where(p =>
            {
                try { return string.Equals(p.MainModule.FileName, mine, StringComparison.OrdinalIgnoreCase); }
                catch (Exception) { return false; }
            }).ToList();
        }

        /// <summary>Pilot'u kullanıcının kapatacağı gibi kapatır, zorla sonlandırmaz.</summary>
        public static bool Close(string dir)
        {
            foreach (var p in Running(dir))
            {
                try { if (!p.CloseMainWindow() || !p.WaitForExit(20000)) return false; }
                catch (InvalidOperationException) { }
            }
            return Running(dir).Count == 0;
        }

        public static void Install(string dir, bool desktop, Action<double> progress)
        {
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            if (Running(dir).Count > 0) throw new PilotRunningException();
            if (Directory.Exists(dir) && !File.Exists(Path.Combine(dir, List)) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new IOException(Text.Get("notEmpty", dir));

            string next = dir + ".new", old = dir + ".old";
            Discard(next);
            // Yarıda kalmış bir güncelleme varsa önceki kopya yerine konur.
            if (Directory.Exists(old)) { if (Directory.Exists(dir)) Discard(old); else Directory.Move(old, dir); }
            var swapped = false;
            try
            {
                var files = Extract(next, progress);
                files.Add(List);
                File.WriteAllLines(Path.Combine(next, List), files, new UTF8Encoding(false));
                if (Running(dir).Count > 0) throw new PilotRunningException();
                if (Directory.Exists(dir)) { Retry(() => Directory.Move(dir, old)); swapped = true; }
                Retry(() => Directory.Move(next, dir));
                swapped = false;
            }
            catch
            {
                if (swapped && !Directory.Exists(dir)) Directory.Move(old, dir);
                Discard(next);
                throw;
            }
            if (Directory.Exists(old)) { try { KeepForeign(old, dir); Discard(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

            var exe = Path.Combine(dir, App);
            Shortcut.Write(StartShortcut, exe, dir);
            if (desktop) Shortcut.Write(DesktopShortcut, exe, dir);
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                var remover = "\"" + Path.Combine(dir, Remover) + "\"";
                k.SetValue("DisplayName", Name);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "BeyondIQ Labs");
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", remover);
                k.SetValue("QuietUninstallString", remover + " /S");
                k.SetValue("URLInfoAbout", "https://github.com/dnzhanozgn/overtonepilot");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(Listed(dir).Where(File.Exists).Sum(f => new FileInfo(f).Length) / 1024), RegistryValueKind.DWord);
            }
            progress(1);
        }

        public static void Remove(string dir)
        {
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            if (!File.Exists(Path.Combine(dir, List))) throw new IOException(Text.Get("notFound", dir));
            if (Running(dir).Count > 0) throw new PilotRunningException();
            Discard(dir);
            foreach (var link in new[] { StartShortcut, DesktopShortcut }) if (string.Equals(Shortcut.Target(link), Path.Combine(dir, App), StringComparison.OrdinalIgnoreCase)) File.Delete(link);
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                if (k == null || !string.Equals(k.GetValue("InstallLocation") as string, dir, StringComparison.OrdinalIgnoreCase)) return;
            Registry.CurrentUser.DeleteSubKeyTree(Key, false);
            RemoveFromLive();
        }

        /// <summary>Pilot'un Live'a koyduğu parçaları siler. Klasörleri Pilot kaydetmiştir; kullanıcının eklediği dosya ve ayrı kurduğu AbletonMCP kalır.</summary>
        private static void RemoveFromLive()
        {
            var data = Environment.GetEnvironmentVariable("OVERTONE_PILOT_DATA");
            if (string.IsNullOrEmpty(data)) data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BeyondIQ Labs", "Overtone Pilot");
            var list = Path.Combine(data, "live-folders.txt");
            try
            {
                if (!File.Exists(list)) return;
                foreach (var d in File.ReadAllLines(list).Where(l => l.EndsWith("\\Remote Scripts\\OvertonePilot", StringComparison.OrdinalIgnoreCase) && Directory.Exists(l)))
                {
                    foreach (var n in new[] { "__init__", "core", "tenant", "ableton_mcp" })
                    {
                        File.Delete(Path.Combine(d, n + ".py"));
                        var cache = Path.Combine(d, "__pycache__");
                        if (Directory.Exists(cache)) foreach (var f in Directory.GetFiles(cache, n + ".*.pyc")) File.Delete(f);
                    }
                    File.Delete(Path.Combine(d, "LICENSE-AbletonMCP.txt"));
                    foreach (var e in new[] { Path.Combine(d, "__pycache__"), d }) if (Directory.Exists(e) && !Directory.EnumerateFileSystemEntries(e).Any()) Directory.Delete(e);
                }
                File.Delete(list);
            }
            // Program kaldırıldı; Live'da kalan küçük dosya bunu başarısız saydırmaz.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        private static List<string> Extract(string to, Action<double> progress)
        {
            using (var data = Resource("payload.zip"))
            {
                using (var sha = SHA256.Create())
                using (var want = new StreamReader(Resource("payload.sha256")))
                    if (BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "") != want.ReadToEnd().Trim().ToUpperInvariant()) throw new InvalidDataException(Text.Get("damaged"));
                data.Position = 0;
                var files = new List<string>();
                using (var zip = new ZipArchive(data, ZipArchiveMode.Read))
                {
                    double total = Math.Max(1, zip.Entries.Sum(e => e.Length)), done = 0;
                    foreach (var e in zip.Entries)
                    {
                        if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) continue;
                        var file = Inside(to, e.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(file));
                        using (var from = e.Open()) using (var f = File.Create(file)) from.CopyTo(f, 1 << 17);
                        files.Add(e.FullName.Replace('/', '\\'));
                        progress((done += e.Length) / total * 0.97);
                    }
                }
                return files;
            }
        }

        private static string Inside(string dir, string relative)
        {
            var full = Path.GetFullPath(Path.Combine(dir, relative));
            if (!full.StartsWith(Path.GetFullPath(dir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(relative);
            return full;
        }

        private static IEnumerable<string> Listed(string dir)
        {
            var list = Path.Combine(dir, List);
            return File.Exists(list) ? File.ReadAllLines(list).Where(l => l.Length > 0).Select(l => Inside(dir, l)).ToList() : new List<string>();
        }

        /// <summary>Yalnız kurulumun yazdığı dosyaları ve boşalan klasörleri siler. Kullanıcının koyduğu dosya kalır.</summary>
        private static void Discard(string dir)
        {
            if (!Directory.Exists(dir)) return;
            // .new klasörünü bu program açtı; listesi henüz yazılmamış olabilir.
            if (dir.EndsWith(".new") && !File.Exists(Path.Combine(dir, List))) { Retry(() => Directory.Delete(dir, true)); return; }
            var list = Path.Combine(dir, List);
            foreach (var f in Listed(dir).Where(f => !string.Equals(f, list, StringComparison.OrdinalIgnoreCase)).Where(File.Exists)) { var file = f; Retry(() => { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); }); }
            if (File.Exists(list)) File.Delete(list);
            foreach (var d in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Concat(new[] { dir }))
                if (!Directory.EnumerateFileSystemEntries(d).Any()) { var empty = d; Retry(() => Directory.Delete(empty)); }
        }

        private static void KeepForeign(string old, string dir)
        {
            var ours = new HashSet<string>(Listed(old), StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(old, "*", SearchOption.AllDirectories).Where(f => !ours.Contains(f)))
            {
                var to = Inside(dir, f.Substring(old.Length + 1));
                if (File.Exists(to)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Move(f, to);
            }
        }

        // Virüs tarayıcısı yeni dosyaları kısa süre tutabilir.
        private static void Retry(Action a)
        {
            for (var i = 0; ; i++)
                try { a(); return; }
                catch (Exception e) { if (i == 12 || !(e is IOException || e is UnauthorizedAccessException)) throw; System.Threading.Thread.Sleep(250); }
        }
    }

    public static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, int flags);
            void GetIDList(out IntPtr id);
            void SetIDList(IntPtr id);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
            void Resolve(IntPtr window, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static void Write(string link, string target, string dir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            var s = (IShellLinkW)new ShellLink();
            s.SetPath(target);
            s.SetWorkingDirectory(dir);
            s.SetIconLocation(target, 0);
            s.SetDescription(Package.Name);
            ((IPersistFile)s).Save(link, true);
        }

        public static string Target(string link)
        {
            if (!File.Exists(link)) return null;
            try
            {
                var s = (IShellLinkW)new ShellLink();
                ((IPersistFile)s).Load(link, 0);
                var b = new StringBuilder(1024);
                s.GetPath(b, b.Capacity, IntPtr.Zero, 4);
                return b.ToString();
            }
            catch (COMException) { return null; }
        }
    }

    /// <summary>strings.txt: [dil] başlığı altında ad=metin satırları. Windows'un görüntü dili kullanılır, yoksa İngilizce.</summary>
    public static class Text
    {
        private static readonly Dictionary<string, string> Lines = Load(CultureInfo.CurrentUICulture);

        private static Dictionary<string, string> Load(CultureInfo c)
        {
            var all = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("strings.txt"), Encoding.UTF8))
            {
                Dictionary<string, string> now = null;
                for (string l; (l = r.ReadLine()) != null;)
                    if (l.StartsWith("[")) all[l.Trim('[', ']', ' ')] = now = new Dictionary<string, string>();
                    else if (l.IndexOf('=') > 0) now[l.Substring(0, l.IndexOf('='))] = l.Substring(l.IndexOf('=') + 1);
            }
            var two = c.TwoLetterISOLanguageName;
            return all.ContainsKey(c.Name) ? all[c.Name] : all.ContainsKey(two) ? all[two] : two == "pt" ? all["pt-BR"] : two == "zh" ? all["zh-CN"] : all["en"];
        }

        public static string Get(string key, params object[] a) { return string.Format(CultureInfo.CurrentCulture, Lines[key], a); }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var silent = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase));
            var given = args.FirstOrDefault(a => a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase));
            try
            {
#if UNINSTALL
                var here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                if (given == null)
                {
                    // Çalışan program kendi klasörünü silemez; geçici bir kopyası devam eder.
                    var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "overtone-uninstall-" + Guid.NewGuid().ToString("N"))).FullName;
                    var copy = Path.Combine(temp, Package.Remover);
                    File.Copy(Assembly.GetExecutingAssembly().Location, copy);
                    Process.Start(new ProcessStartInfo(copy, "/D=\"" + here + "\"" + (silent ? " /S" : "")) { UseShellExecute = false, WorkingDirectory = temp });
                    return 0;
                }
                var dir = given.Substring(3).Trim('"');
                if (silent) { Package.Remove(dir); return 0; }
#else
                var dir = given == null ? Package.DefaultFolder : given.Substring(3).Trim('"');
                if (silent) { Package.Install(dir, false, p => { }); return 0; }
#endif
                new Application().Run(new SetupWindow(dir).Window);
                return 0;
            }
            catch (PilotRunningException) { return 2; }
            catch (Exception e)
            {
                if (!silent) MessageBox.Show(e.Message, Package.Name);
                return 1;
            }
        }
    }

    /// <summary>Tek pencere, tek düğme. Görünüm Setup.xaml'da.</summary>
    public sealed class SetupWindow
    {
#if UNINSTALL
        private static readonly bool Removing = true;
#else
        private static readonly bool Removing = false;
#endif
        private readonly string _dir;
        private readonly TextBlock _title, _body, _more;
        private readonly Button _main, _close;
        private readonly CheckBox _desktop;
        private readonly FrameworkElement _bar, _content;
        private Action _next;
        private bool _busy;

        public Window Window { get; private set; }

        public SetupWindow(string dir)
        {
            _dir = dir;
            using (var x = Assembly.GetExecutingAssembly().GetManifestResourceStream("Setup.xaml")) Window = (Window)XamlReader.Load(x);
            _title = Find<TextBlock>("Title"); _body = Find<TextBlock>("Body"); _more = Find<TextBlock>("More");
            _main = Find<Button>("Main"); _close = Find<Button>("Close"); _desktop = Find<CheckBox>("Desktop"); _bar = Find<FrameworkElement>("Bar"); _content = Find<FrameworkElement>("Content");
            var logo = new BitmapImage();
            logo.BeginInit(); logo.CacheOption = BitmapCacheOption.OnLoad; logo.DecodePixelWidth = 640; logo.StreamSource = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"); logo.EndInit();
            Find<Image>("Logo").Source = logo;
            Window.Title = Package.Name;
            Window.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) Window.DragMove(); };
            Window.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && !_busy) Window.Close(); };
            Window.Closing += (s, e) => e.Cancel = _busy;
            _close.Click += (s, e) => Window.Close();
            System.Windows.Automation.AutomationProperties.SetName(_close, Text.Get("close"));
            _main.Click += (s, e) => _next();
            _more.MouseLeftButtonUp += (s, e) => Process.Start("https://github.com/dnzhanozgn/overtonepilot#getting-started");
            _desktop.Content = Text.Get("desktop");
            Start();
        }

        private T Find<T>(string name) where T : class { return (T)Window.FindName(name); }

        private void Start()
        {
            var update = Package.IsInstalled(_dir);
            if (Removing) Show(Text.Get("removeTitle"), Text.Get("removeBody"), Text.Get("remove"), Work);
            else
            {
                Show(Text.Get(update ? "updateTitle" : "installTitle"), Text.Get(update ? "updateBody" : "installBody"), Text.Get(update ? "update" : "install"), Work);
                _desktop.Visibility = Visibility.Visible;
                _desktop.IsChecked = !update || File.Exists(Package.DesktopShortcut);
            }
        }

        public void Show(string title, string body, string button, Action next)
        {
            _title.Text = title; _body.Text = body; _main.Content = button; _next = next;
            _main.Visibility = string.IsNullOrEmpty(button) ? Visibility.Collapsed : Visibility.Visible;
            _desktop.Visibility = _more.Visibility = Visibility.Collapsed;
            _close.IsEnabled = !_busy;
            _content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
            if (_main.Visibility == Visibility.Visible) _main.Focus();
        }

        private void Progress(double p)
        {
            _bar.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(Math.Max(0, Math.Min(1, p)) * ((FrameworkElement)_bar.Parent).ActualWidth, TimeSpan.FromMilliseconds(220)));
        }

        private async void Work()
        {
            var desktop = _desktop.IsChecked == true;
            _busy = true;
            Show(Text.Get(Removing ? "removing" : "installing"), "", null, null);
            Exception error = null;
            try { await Task.Run(() => { if (Removing) Package.Remove(_dir); else Package.Install(_dir, desktop, p => Window.Dispatcher.BeginInvoke(new Action(() => Progress(p)))); }); }
            catch (Exception e) { error = e; }
            _busy = false;
            if (error is PilotRunningException) { Progress(0); Show(Text.Get("runningTitle"), Text.Get("runningBody"), Text.Get("closePilot"), CloseAndRetry); }
            else if (error != null) { Progress(0); Show(Text.Get("failed"), error.Message, Text.Get("retry"), Work); }
            else if (Removing) { Progress(1); Show(Text.Get("removed"), Text.Get("removedBody"), Text.Get("close"), Window.Close); }
            else
            {
                Show(Text.Get("done"), Text.Get("doneBody"), Text.Get("open"), () => { Process.Start(new ProcessStartInfo(Path.Combine(_dir, Package.App)) { WorkingDirectory = _dir, UseShellExecute = true }); Window.Close(); });
                _more.Text = Text.Get("more");
                _more.Visibility = Visibility.Visible;
            }
        }

        private async void CloseAndRetry()
        {
            _busy = true;
            _main.IsEnabled = false;
            var closed = await Task.Run(() => Package.Close(_dir));
            _busy = false;
            _main.IsEnabled = true;
            if (closed) Work(); else Show(Text.Get("runningTitle"), Text.Get("closeYourself"), Text.Get("retry"), Work);
        }
    }
}
