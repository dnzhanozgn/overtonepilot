using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Overtone.Pilot.App.Services;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

/// <summary>Düğme efektleri gerçek pencerede, ekranın dışında ve kullanıcının faresine dokunmadan oynatılır.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class EffectTests(ITestOutputHelper output)
{
    private static IEnumerable<DependencyObject> All(DependencyObject o) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => VisualTreeHelper.GetChild(o, i)).SelectMany(x => All(x).Prepend(x));
    private static void Mouse(UIElement e, RoutedEvent what) => e.RaiseEvent(new MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = what });
    private static void Press(UIElement e) => e.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
    private static Border Glow(Button b) => All(b).OfType<Border>().Single(x => x.Effect is BlurEffect);

    private static Task With(Func<Window, Button, Button, Button, Task> body) => Sta.RunAsync(async () =>
    {
        Sta.UseAppResources();
        if (!Motion.Enabled) return;
        Button Make(string style, object content) => new() { Style = (Style)Application.Current.FindResource(style), Content = content, Margin = new(12), HorizontalAlignment = HorizontalAlignment.Left };
        var icon = new System.Windows.Shapes.Path { Style = (Style)Application.Current.FindResource("Plus") };
        Motion.SetTurn(icon, 90);
        var (main, plain, round) = (Make("Primary", "Planı uygula"), Make("Btn", "Ölçerek uygula"), Make("Round", icon));
        var w = new Window { Content = new StackPanel { Children = { main, plain, round } }, Background = (Brush)Application.Current.FindResource("Bg"), WindowStyle = WindowStyle.None, Width = 260, Height = 190, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        var at = Motion.At;
        Motion.At = (_, _) => new(38, 8);
        w.Show();
        try { await Task.Delay(150); await body(w, main, plain, round); }
        finally { Motion.At = at; w.Close(); }
    });

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 80 && !done(); i++) await Task.Delay(50); Assert.True(done()); }

    /// <summary>Simgenin çizildiği alanın, düğmenin ortasından kayması (piksel). Kenar yumuşatması ağırlık sayılır.</summary>
    private static Vector Drift(Button b, double scale)
    {
        var n = (int)Math.Round(b.ActualWidth * scale);
        var bmp = new RenderTargetBitmap(n, n, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var v = new DrawingVisual();
        using (var g = v.RenderOpen()) { g.DrawRectangle(Brushes.Black, null, new(0, 0, b.ActualWidth, b.ActualHeight)); g.DrawRectangle(new VisualBrush(b) { Stretch = Stretch.None }, null, new(0, 0, b.ActualWidth, b.ActualHeight)); }
        bmp.Render(v);
        var px = new byte[n * n * 4];
        bmp.CopyPixels(px, n * 4, 0);
        double Ink(int x, int y) => Math.Clamp((px[(y * n + x) * 4 + 1] - 110) / 145.0, 0, 1);
        var (from, to) = ((int)(n * 0.2), (int)(n * 0.8));
        // Her kenarın yeri, en dolu sütun ya da satırın yumuşatma payıyla bulunur.
        double Middle(Func<int, double> peak)
        {
            var hit = Enumerable.Range(from, to - from).Where(i => peak(i) > 0.05).ToArray();
            return (hit[0] + 1 - peak(hit[0]) + hit[^1] + peak(hit[^1])) / 2 - n / 2.0;
        }
        return new(Middle(x => Enumerable.Range(from, to - from).Max(y => Ink(x, y))), Middle(y => Enumerable.Range(from, to - from).Max(x => Ink(x, y))));
    }

    [Fact]
    public Task Yuvarlak_dugmelerin_simgesi_tam_ortada() => With(async (w, _, _, round) =>
    {
        await Task.Yield();
        FrameworkElement Icon(string glyph, double size) => new TextBlock { Text = glyph, Style = (Style)Application.Current.FindResource("Icon"), FontSize = size };
        FrameworkElement Mark(string style) => new System.Windows.Shapes.Path { Style = (Style)Application.Current.FindResource(style) };
        // Oynat üçgeni gözün beklediği gibi biraz sağda durur; yalnız düşeyi denetlenir.
        foreach (var (name, icon, across) in new[] { ("artı", Mark("Plus"), true), ("ok", Mark("Arrow"), true), ("duraklat", Icon("\uE769", 14), true), ("oynat", Icon("\uE768", 14), false), ("durdur", Icon("\uE71A", 14), true) })
        {
            round.Content = icon;
            w.UpdateLayout();
            foreach (var s in new[] { 1, 1.25, 1.5, 2 })
            {
                var d = Drift(round, s);
                output.WriteLine($"{name} ×{s}: {d.X:0.00} {d.Y:0.00}");
                if (icon is System.Windows.Shapes.Path || s == 1) Assert.True((!across || Math.Abs(d.X) <= 0.26) && Math.Abs(d.Y) <= 0.26, $"{name} ×{s}: {d.X:0.00} {d.Y:0.00}");
            }
        }
    });

    [Fact]
    public Task Ana_dugme_isigi_yanar_soner_ve_bostayken_cizilmez() => With(async (w, main, plain, _) =>
    {
        var glow = Glow(main);
        Assert.Equal(Visibility.Collapsed, glow.Visibility);
        // Işık yalnız ana düğmededir; sıradan düğme sade kalır.
        Assert.DoesNotContain(All(plain).OfType<Border>(), x => x.Effect is not null);
        Mouse(main, UIElement.MouseEnterEvent);
        await Until(() => glow.Opacity > 0.49);
        Shot(w, "efekt-isik");
        Mouse(main, UIElement.MouseLeaveEvent);
        await Until(() => glow.Visibility == Visibility.Collapsed);

        // Dolu düğme (yazı varken Gönder) hafifçe parlar, kapanınca söner.
        Motion.SetLit(main, true);
        await Until(() => glow.Opacity > 0.27);
        main.IsEnabled = false;
        await Until(() => glow.Visibility == Visibility.Collapsed);
    });

    [Fact]
    public Task Basinca_dalga_yayilir_ve_iz_birakmaz_simge_doner() => With(async (w, main, plain, round) =>
    {
        var rest = All(plain).OfType<Border>().Count(x => x.Background is RadialGradientBrush);
        int Waves() => All(plain).OfType<Border>().Count(x => x.Background is RadialGradientBrush);
        // Art arda basmak dalgaları biriktirmez.
        for (var i = 0; i < 5; i++) { Press(plain); await Task.Delay(40); }
        await Task.Delay(120);
        Assert.Equal(rest + 1, Waves());
        Shot(w, "efekt-dalga");
        await Until(() => Waves() == rest);

        var turn = (RotateTransform)((FrameworkElement)round.Content).RenderTransform;
        Mouse(round, UIElement.MouseEnterEvent);
        await Until(() => turn.Angle > 89);
        Mouse(round, UIElement.MouseLeaveEvent);
        await Until(() => turn.Angle < 1);
    });

    [Fact]
    public Task Kapali_dugme_belirirken_parlayip_sonmez() => With(async (_, _, plain, _) =>
    {
        Motion.SetAppear(plain, true);
        (plain.IsEnabled, plain.Visibility) = (false, Visibility.Collapsed);
        await Task.Delay(60);
        plain.Visibility = Visibility.Visible;
        var top = 0.0;
        for (var i = 0; i < 30; i++) { top = Math.Max(top, plain.Opacity); await Task.Delay(20); }
        Assert.InRange(top, 0.35, 0.41);
    });

    [Fact]
    public Task Efektler_bitince_islemci_bosa_doner() => With(async (_, main, plain, _) =>
    {
        var (ms, last) = (new List<double>(), default(TimeSpan));
        void Frame(object? s, EventArgs e) { var t = ((RenderingEventArgs)e).RenderingTime; if (t == last) return; if (last != default) ms.Add((t - last).TotalMilliseconds); last = t; }
        CompositionTarget.Rendering += Frame;
        foreach (var b in new[] { main, plain, main, plain }) { Mouse(b, UIElement.MouseEnterEvent); Press(b); await Task.Delay(250); Mouse(b, UIElement.MouseLeaveEvent); }
        CompositionTarget.Rendering -= Frame;
        ms.Sort();
        output.WriteLine($"efekt sürerken {ms.Count} kare, ortanca {ms[ms.Count / 2]:0.0} ms, %95 {ms[(int)(ms.Count * 0.95)]:0.0} ms");
        await Task.Delay(1500);
        // Oynayan animasyon kalmadıysa pencere yeni kare istemez.
        Assert.All(All(main).Concat(All(plain)).OfType<Border>(), x => Assert.False(x.Background is LinearGradientBrush { RelativeTransform: TranslateTransform { HasAnimatedProperties: true } }));
        using var me = Process.GetCurrentProcess();
        var from = me.TotalProcessorTime;
        await Task.Delay(1500);
        me.Refresh();
        output.WriteLine($"boşta işlemci: çekirdeğin %{(me.TotalProcessorTime - from).TotalMilliseconds / 15:0.0}'i");
    });

    private static void Shot(FrameworkElement e, string name)
    {
        if (Environment.GetEnvironmentVariable("OVERTONE_SHOTS") is not { Length: > 0 } dir) return;
        var bmp = new RenderTargetBitmap((int)e.ActualWidth * 2, (int)e.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(e);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bmp) } };
        using var f = File.Create(Path.Combine(dir, name + ".png"));
        png.Save(f);
    }
}
