using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Overtone.Pilot.App.Services;

namespace Overtone.Pilot.Tests;

/// <summary>Sohbetin kaydırması. Pencere ekranın dışında, odağı almadan açılır; animasyonlar gerçekten döner.</summary>
[Trait("Kategori", "Adaptor")]
public sealed class ScrollTests
{
    private static Task With(Func<ScrollViewer, StackPanel, Task> body) => Sta.RunAsync(async () =>
    {
        var list = new StackPanel();
        for (var i = 0; i < 40; i++) list.Children.Add(new Border { Height = 50 });
        var s = new ScrollViewer { Content = list, Height = 400 };
        Motion.SetSmooth(s, true);
        var w = new Window { Content = s, Width = 300, Height = 440, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        w.Show();
        try { await Task.Delay(100); await body(s, list); }
        finally { w.Close(); }
    });

    private static void Wheel(ScrollViewer s, int delta) => ((UIElement)s.Content).RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

    /// <summary>Konum beklenen yere gelir ve orada kalır. Makine yoğunken animasyon geç biter, bu yüzden süre sabit değildir.</summary>
    private static async Task At(ScrollViewer s, Func<double> expected)
    {
        for (var i = 0; i < 100 && Math.Abs(s.VerticalOffset - expected()) > 1; i++) await Task.Delay(50);
        await Task.Delay(500);
        Assert.Equal(expected(), s.VerticalOffset, 1.0);
    }

    [Fact]
    public Task En_alta_inince_orada_kalir() => With(async (s, _) =>
    {
        for (var i = 0; i < 20; i++) Wheel(s, -120);
        await At(s, () => s.ScrollableHeight);
        Wheel(s, -120);
        await At(s, () => s.ScrollableHeight);
        Wheel(s, 240);
        await At(s, () => s.ScrollableHeight - 240);
    });

    [Fact]
    public Task Alttayken_yeni_mesaji_izler_yukarida_okurken_yerinde_kalir() => With(async (s, list) =>
    {
        Motion.KeepEnd(s, true);
        await Task.Delay(700);
        list.Children.Add(new Border { Height = 300 });
        Motion.KeepEnd(s);
        await At(s, () => s.ScrollableHeight);

        for (var i = 0; i < 5; i++) Wheel(s, 120);
        var reading = s.ScrollableHeight - 600;
        await At(s, () => reading);
        list.Children.Add(new Border { Height = 300 });
        Motion.KeepEnd(s);
        await At(s, () => reading);

        Motion.KeepEnd(s, true);
        await At(s, () => s.ScrollableHeight);
    });

    /// <summary>Çubukla en alta çekmek tekerlekle inmekle aynı sonucu verir; sonraki tekerlek başa atmaz.</summary>
    [Fact]
    public Task Cubukla_inip_tekerlek_cevirmek_basa_atmaz() => With(async (s, _) =>
    {
        Wheel(s, -120);
        await At(s, () => 120);
        s.ScrollToEnd();
        await At(s, () => s.ScrollableHeight);
        Wheel(s, -120);
        await At(s, () => s.ScrollableHeight);
    });
}
