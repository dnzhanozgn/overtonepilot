using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Overtone.Pilot.Core.Screen;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

/// <summary>
/// Gerçek Windows penceresi: testin kendi açtığı pencereden tek kare alır, bir kez tıklar. Kısa süre odağı ve fareyi kullanır,
/// bu yüzden yalnız OVERTONE_SCREEN=1 ile çalışır.
/// </summary>
[Trait("Kategori", "GercekEkran")]
public sealed class RealScreenTests(ITestOutputHelper output)
{
    [DllImport("user32")] private static extern bool SetProcessDPIAware();

    internal sealed class ScreenFactAttribute : FactAttribute
    {
        public ScreenFactAttribute() { if (Environment.GetEnvironmentVariable("OVERTONE_SCREEN") != "1") Skip = "OVERTONE_SCREEN=1 değil"; }
    }

    [ScreenFact]
    public async Task Secilen_pencereden_tek_kare_alinir_ve_onayli_tiklama_gider()
    {
        SetProcessDPIAware();
        using var d = new TempDir();
        var (title, mark) = ("Pilot ekran testi " + Environment.ProcessId, d.File("tik.txt"));
        var script = $$"""
            Add-Type -AssemblyName System.Windows.Forms
            $f = New-Object Windows.Forms.Form -Property @{ Text = '{{title}}'; Width = 420; Height = 320; BackColor = [Drawing.Color]::FromArgb(243, 26, 152); TopMost = $true }
            $f.Add_MouseClick({ [IO.File]::AppendAllText('{{mark}}', 'x') })
            [Windows.Forms.Application]::Run($f)
            """;
        using var p = Process.Start(new ProcessStartInfo("powershell", "-NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) { CreateNoWindow = true })!;
        try
        {
            var host = new Win32ScreenHost();
            WindowRef? w = null;
            for (var i = 0; i < 100 && w is null; i++) { await Task.Delay(100); w = host.Windows().FirstOrDefault(x => x.Title == title); }
            Assert.NotNull(w);
            await Task.Delay(300);
            var frame = host.Capture(w);
            var (x, y) = (frame.Bounds.Width / 2, frame.Bounds.Height / 2);
            var at = (y * frame.Bounds.Width + x) * 4;
            Assert.Equal((152, 26, 243), (frame.Bgra[at], frame.Bgra[at + 1], frame.Bgra[at + 2]));
            Assert.False(File.Exists(mark));

            var r = await new ScreenActions(host).ClickAsync(frame, x, y, true, () => false, default);
            await Task.Delay(400);
            output.WriteLine($"{frame.Bounds.Width}x{frame.Bounds.Height}, tıklama: {r.Done} {r.Message}");
            // Windows odağı vermezse tıklama yapılmamış olmalı.
            Assert.Equal(r.Done ? "x" : "", File.Exists(mark) ? File.ReadAllText(mark) : "");
        }
        finally { if (!p.HasExited) p.Kill(); }
    }
}
