using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Overtone.Pilot.Mascot;

namespace Overtone.Pilot.Tests;

[Trait("Kategori", "Adaptor")]
public sealed class MonoTests
{
    [Theory, InlineData(80), InlineData(120), InlineData(160)]
    public void Vurus_monoton_saatle_ilerler_ve_calma_degisince_yeniden_sabitlenir(double bpm)
    {
        var now = 100.0;
        var c = new BeatClock(() => now);
        Assert.True(double.IsNaN(c.Now()));
        c.Set(true, 8, bpm);
        now += 1.5;
        Assert.Equal(8 + 1.5 * bpm / 60, c.Now(), 6);
        // Okuma gecikmesinin küçük farkı konumu oynatmaz, geri sarma oynatır.
        c.Set(true, c.Now() + 0.05, bpm);
        Assert.Equal(8 + 1.5 * bpm / 60, c.Now(), 6);
        c.Set(true, 2, bpm);
        Assert.Equal(2, c.Now(), 6);
        // Tempo değişimi, konum aynı kalsa da yeniden sabitler.
        now += 1;
        var at = c.Now();
        c.Set(true, at, bpm * 2);
        now += 1;
        Assert.Equal(at + bpm * 2 / 60, c.Now(), 6);
        c.Set(false, at, bpm);
        Assert.False(c.Playing || c.HasBeat);
        c.Set(true, 4, bpm);
        Assert.Equal(4, c.Now(), 6);
    }

    [Fact]
    public void Loop_sonunda_basa_doner_disindayken_donmez()
    {
        var now = 0.0;
        var c = new BeatClock(() => now);
        c.Set(true, 38, 120, (32, 8));
        now = 2;
        Assert.Equal(34, c.Now(), 6);
        // Loop'tan sonra başlayan çalma loop'a girmez.
        c.Set(true, 60, 120, (32, 8));
        now = 4;
        Assert.Equal(64, c.Now(), 6);
        // Okuma yarım saniye önceyi anlatıyorsa o kadar ileri sayılır.
        c.Set(true, 0, 120, age: 0.5);
        Assert.Equal(1, c.Now(), 6);
        c.Set(true, null, 0);
        Assert.True(c.Playing);
        Assert.False(c.HasBeat);
    }

    [Fact]
    public void Durus_onceligi_kittekiyle_aynidir()
    {
        Assert.Equal(MonoPose.Thinking, MonoMood.Decide(true, true, true, true, true));
        Assert.Equal(MonoPose.Reply, MonoMood.Decide(false, true, true, true, true));
        Assert.Equal(MonoPose.Listening, MonoMood.Decide(false, false, true, true, true));
        Assert.Equal(MonoPose.Dance, MonoMood.Decide(false, false, false, true, true));
        Assert.Equal(MonoPose.Listening, MonoMood.Decide(false, false, false, true, false));
        Assert.Equal(MonoPose.Idle, MonoMood.Decide(false, false, false, false, true));
    }

    /// <summary>Oturan kedi pencereye sığar, on iki saniyelik döngüde kıpırdar ama ön patileri yerinden oynamaz; hareket kapalıyken sabittir.</summary>
    [Fact]
    public Task Oturan_kedi_sigar_ve_patileri_oynamaz() => Sta.RunAsync(() =>
    {
        const int side = 224;
        var times = new[] { 0, 0.9, 1.84, 2, 3.7, 6.9, 8.5, 10.37 };
        var sheet = new DrawingVisual();
        var frames = new List<byte[]>();
        byte[] Draw(double t, bool still, DrawingContext? g, int i)
        {
            var m = new MonoSprite { Width = side / 2, Height = side / 2 };
            m.LoadArt(Path.Combine(AppContext.BaseDirectory, "Assets", "Mono"));
            m.ShowPose(MonoPose.Idle, 0, still);
            m.SetIdleTime(t);
            m.Measure(new(side / 2, side / 2));
            m.Arrange(new(0, 0, side / 2, side / 2));
            var bmp = new RenderTargetBitmap(side, side, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(m);
            var px = new byte[side * side * 4];
            bmp.CopyPixels(px, side * 4, 0);
            g?.DrawRectangle(i / 4 == 0 ? new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x19)) : Brushes.White, null, new Rect(i % 4 * 230, i / 4 * 230, 230, 230));
            g?.DrawImage(bmp, new Rect(i % 4 * 230 + 3, i / 4 * 230 + 3, side, side));
            return px;
        }
        using (var g = sheet.RenderOpen())
            foreach (var (t, i) in times.Select((t, i) => (t, i)))
            {
                var px = Draw(t, false, g, i);
                byte A(int x, int y) => px[(y * side + x) * 4 + 3];
                Assert.True(Enumerable.Range(0, side).All(k => A(0, k) < 40 && A(side - 1, k) < 40 && A(k, 0) < 40 && A(k, side - 1) < 40), $"{t} kenar");
                frames.Add(px);
            }
        Assert.Equal(times.Length, frames.Select(Convert.ToHexString).Distinct().Count());
        // Ön patiler: çizimin 1140-1220. satırları, 460-740. sütunları.
        byte[] Paws(byte[] px) => [.. from y in Enumerable.Range(196, 10) from x in Enumerable.Range(84, 42) from c in Enumerable.Range(0, 4) select px[(y * side + x) * 4 + c]];
        Assert.All(frames, f => Assert.Equal(Paws(frames[0]), Paws(f)));
        Assert.Equal(Draw(0, true, null, 0), Draw(6.9, true, null, 0));
        if (Environment.GetEnvironmentVariable("OVERTONE_SHOTS") is { Length: > 0 } dir)
        {
            var all = new RenderTargetBitmap(920, 460, 96, 96, PixelFormats.Pbgra32);
            all.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(all));
            using var f = File.Create(Path.Combine(dir, "mono-oturma.png"));
            png.Save(f);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Gorunen_alana_doner_ve_balon_genis_yanda_acilir()
    {
        var area = new PixelRect(-1920, 0, 0, 1040);
        Assert.Equal(new PixelRect(-112, 928, 0, 1040), new PixelRect(500, 2000, 612, 2112).MoveInto(area));
        Assert.Equal(new PixelRect(-1920, 0, -1808, 112), new PixelRect(-3000, -50, -2888, 62).MoveInto(area));
        var right = new PixelRect(-136, 900, -24, 1012);
        var b = right.Beside(344, 200, area, 4);
        Assert.Equal((-484, 812), (b.Left, b.Top));
        Assert.Equal(-1896 + 112 + 4, new PixelRect(-1896, 900, -1784, 1012).Beside(344, 200, area, 4).Left);
    }

    /// <summary>96 ve 144 DIP, açık ve koyu zemin: köşeler saydam kalır, atkının ucu kesilmez, vuruşlar ayrı duruştur.</summary>
    [Fact]
    public Task Cizim_saydam_ve_tam_sigar() => Sta.RunAsync(() =>
    {
        var art = Path.Combine(AppContext.BaseDirectory, "Assets", "Mono");
        var sheet = new DrawingVisual();
        using (var g = sheet.RenderOpen())
            for (var row = 0; row < 4; row++)
            {
                var side = row < 2 ? 96 : 144;
                var y = row < 2 ? row * 110 : 220 + (row - 2) * 158;
                g.DrawRectangle(row % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x19)), null, new Rect(0, y, 1120, side + 14));
                var poses = new List<byte[]>();
                foreach (var ((pose, beat), i) in new[] { (MonoPose.Idle, 0.0), (MonoPose.Listening, 0), (MonoPose.Thinking, 0), (MonoPose.Reply, 0), (MonoPose.Dance, 0), (MonoPose.Dance, 0.5), (MonoPose.Dance, 1.5) }.Select((p, i) => (p, i)))
                {
                    var m = new MonoSprite { Width = side, Height = side };
                    m.LoadArt(art);
                    m.ShowPose(pose, beat);
                    m.Measure(new(side, side));
                    m.Arrange(new(0, 0, side, side));
                    var bmp = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(m);
                    var px = new byte[side * side * 4];
                    bmp.CopyPixels(px, side * 4, 0);
                    byte A(int x, int yy) => px[(yy * side + x) * 4 + 3];
                    Assert.True(A(0, 0) == 0 && A(side - 1, 0) == 0 && A(0, side - 1) == 0 && A(side - 1, side - 1) == 0, $"{pose} {beat} köşe");
                    // Kenar sütunları ve satırları boş: hiçbir parça pencerenin dışına taşmıyor.
                    Assert.True(Enumerable.Range(0, side).All(k => A(0, k) < 40 && A(side - 1, k) < 40 && A(k, 0) < 40 && A(k, side - 1) < 40), $"{side} {pose} {beat} kenar");
                    Assert.True(A(side / 2, side / 2) > 200);
                    poses.Add(px);
                    g.DrawImage(bmp, new Rect(8 + i * 158, y + 7, side, side));
                }
                Assert.Equal(7, poses.Select(Convert.ToHexString).Distinct().Count());
            }
        if (Environment.GetEnvironmentVariable("OVERTONE_SHOTS") is { Length: > 0 } dir)
        {
            var all = new RenderTargetBitmap(1120, 540, 96, 96, PixelFormats.Pbgra32);
            all.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(all));
            using var f = File.Create(Path.Combine(dir, "mono-duruslar.png"));
            png.Save(f);
        }
        return Task.CompletedTask;
    });
}
