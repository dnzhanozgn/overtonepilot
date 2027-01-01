using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Overtone.Pilot.Tests;

/// <summary>EXE'yi kullanıcının görmediği ayrı bir masaüstünde açar, ölçer ve kendi kapatma yoluyla kapatır. Ekrana ve fareye dokunmaz.</summary>
internal static unsafe class Startup
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Info { public int cb; public string? r; public string desktop; public string? title; public int x, y, w, h, cx, cy, fill, flags; public short show, r2; public nint r3, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] private struct Proc { public nint process, thread; public int pid, tid; }
    private delegate bool Each(nint h, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDesktopW(string n, nint d, nint m, int f, uint a, nint s);
    [DllImport("user32", SetLastError = true)] private static extern bool SetThreadDesktop(nint d);
    [DllImport("user32")] private static extern bool EnumDesktopWindows(nint d, Each e, nint l);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] private static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32")] private static extern nint SendMessageTimeoutW(nint h, int m, nint w, nint l, int f, int ms, out nint r);
    [DllImport("user32")] private static extern bool PostMessageW(nint h, int m, nint w, nint l);
    [DllImport("kernel32")] private static extern bool GetExitCodeProcess(nint h, out int code);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessW(string app, StringBuilder? cmd, nint a, nint b, bool inherit, uint f, nint env, string dir, ref Info i, out Proc p);

    public static int Run(string pilot, string data, Action<string, string, double> o, int? hold = null, bool save = false)
    {
        var code = 0;
        var t = new Thread(() => code = Measure(pilot, data, o, hold, save));
        t.Start();
        t.Join();
        return code;
    }

    private static int Measure(string pilot, string data, Action<string, string, double> o, int? hold, bool save)
    {
        var name = "olcum" + Environment.ProcessId;
        var desk = CreateDesktopW(name, 0, 0, 0, 0x10000000, 0);
        if (desk == 0 || !SetThreadDesktop(desk)) { Console.WriteLine("HATA;masaüstü " + Marshal.GetLastWin32Error()); return 1; }
        var dir = Directory.CreateTempSubdirectory("olcum").FullName;
        foreach (var f in Directory.GetFiles(data, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dir, Path.GetRelativePath(data, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        // Kullanıcının ayar, günlük ve kitaplığına dokunulmaz.
        Environment.SetEnvironmentVariable("OVERTONE_PILOT_DATA", dir);
        var info = new Info { cb = Marshal.SizeOf<Info>(), desktop = name };
        var w = Stopwatch.StartNew();
        var began = DateTimeOffset.Now;
        if (!CreateProcessW(Path.Combine(pilot, "OvertonePilot.exe"), null, 0, 0, false, 0, 0, pilot, ref info, out var made)) { Console.WriteLine("HATA;süreç " + Marshal.GetLastWin32Error()); return 1; }
        using var p = Process.GetProcessById(made.pid);
        nint main = 0;
        while (main == 0 && w.ElapsedMilliseconds < 30000)
        {
            EnumDesktopWindows(desk, (h, _) => { var s = new StringBuilder(64); GetWindowTextW(h, s, 64); if (GetWindowThreadProcessId(h, out var pid) != 0 && pid == made.pid && IsWindowVisible(h) && s.ToString().Contains("Pilot")) main = h; return true; }, 0);
            if (main == 0) Thread.Sleep(5);
        }
        if (main == 0) { Console.WriteLine("HATA;pencere yok"); p.Kill(); return 1; }
        o("açılış: pencere", "ms", w.Elapsed.TotalMilliseconds);
        if (hold is { } ms)
        {
            Thread.Sleep(ms);
            w.Restart();
            PostMessageW(main, 0x10, 0, 0);
            if (!p.WaitForExit(20000)) { Console.WriteLine("HATA;kapanmadı"); p.Kill(true); return 1; }
            o($"{ms} ms sonra kapatma", "ms", w.Elapsed.TotalMilliseconds);
            // Pilot'un başlattığı sunucu sahipsiz kalmamalı.
            var left = Log(dir).Where(x => x.Contains("mcp start pid=")).Select(x => int.Parse(x.Split("pid=")[1])).Count(Alive);
            GetExitCodeProcess(made.process, out var exit);
            if (exit != 0 || left > 0 || Log(dir).Any(x => x.Contains(" ui: ") || x.Contains(" task: "))) { Console.WriteLine($"HATA;çıkış {exit}, kalan süreç {left}\n" + string.Join('\n', Log(dir))); return 1; }
            try { Directory.Delete(dir, true); } catch (IOException) { }
            return 0;
        }
        // Pencere iletilere yanıt veriyor mu? En uzun donma ve 300 ms kesintisiz akıcı olduğu ilk an.
        double longest = 0, smooth = -1, since = w.Elapsed.TotalMilliseconds;
        while (w.ElapsedMilliseconds < 8000)
        {
            var at = w.Elapsed.TotalMilliseconds;
            SendMessageTimeoutW(main, 0, 0, 0, 0, 10000, out _);
            var took = w.Elapsed.TotalMilliseconds - at;
            longest = Math.Max(longest, took);
            if (took > 60) since = w.Elapsed.TotalMilliseconds;
            if (smooth < 0 && w.Elapsed.TotalMilliseconds - since > 300) smooth = since;
            Thread.Sleep(5);
        }
        o("açılış: kullanılabilir", "ms", smooth);
        o("açılış: en uzun donma", "ms", longest);
        p.Refresh();
        o("açılış: bellek", "MB", p.WorkingSet64 / 1048576.0);
        o("açılış: işlemci", "ms", p.TotalProcessorTime.TotalMilliseconds);
        var log = Log(dir);
        if (log.FirstOrDefault(x => x.Contains("mcp start")) is { } line) o("açılış: Live sunucusunun başlaması", "ms", (DateTimeOffset.Parse(line.Split(' ')[0]) - began).TotalMilliseconds);
        w.Restart();
        PostMessageW(main, 0x10, 0, 0);
        if (!p.WaitForExit(15000)) { Console.WriteLine("HATA;kapanmadı"); p.Kill(true); return 1; }
        o("kapanış", "ms", w.Elapsed.TotalMilliseconds);
        if (save) foreach (var f in Directory.GetFiles(Path.Combine(dir, "startup"), "pilot-*")) File.Copy(f, Path.Combine(pilot, Path.GetFileName(f)), true);
        // Kayıt sonraki açılışa kalsın diye, istenirse veri klasörüne geri yazılır.
        if (Environment.GetEnvironmentVariable("OLCUM_SAKLA") is not null && Directory.Exists(Path.Combine(dir, "startup")))
        {
            Directory.CreateDirectory(Path.Combine(data, "startup"));
            foreach (var f in Directory.GetFiles(Path.Combine(dir, "startup"))) File.Copy(f, Path.Combine(data, "startup", Path.GetFileName(f)), true);
        }
        foreach (var bad in log.Where(x => x.Contains(" ui: ") || x.Contains(" task: "))) Console.WriteLine("GUNLUK;" + bad);
        try { Directory.Delete(dir, true); } catch (IOException) { }
        return 0;
    }

    private static string[] Log(string dir) => File.Exists(Path.Combine(dir, "pilot.log")) ? File.ReadAllLines(Path.Combine(dir, "pilot.log")) : [];
    private static bool Alive(int pid) { try { using var p = Process.GetProcessById(pid); return p.ProcessName.Contains("ableton", StringComparison.OrdinalIgnoreCase); } catch (ArgumentException) { return false; } }
}
