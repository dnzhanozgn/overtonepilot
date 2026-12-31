using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Overtone.Pilot.App.Services;

/// <summary>
/// Arayüzdeki bütün hareket buradan geçer. Hareket yalnız etkileşimde veya süren işlemde olur; boştayken hiçbir animasyon dönmez,
/// çünkü Pilot Live'ın yanında açık durur. Windows'ta animasyonlar kapalıysa her şey anında yerine geçer.
/// </summary>
public static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && RenderCapability.Tier > 0;
    public static readonly IEasingFunction Out = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    private static Duration Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    // Düğme şablonunun görünüm ayarları
    public static readonly DependencyProperty HoverBrushProperty = DependencyProperty.RegisterAttached("HoverBrush", typeof(Brush), typeof(Motion));
    public static Brush? GetHoverBrush(DependencyObject o) => (Brush?)o.GetValue(HoverBrushProperty);
    public static void SetHoverBrush(DependencyObject o, Brush? v) => o.SetValue(HoverBrushProperty, v);

    public static readonly DependencyProperty RoundProperty = DependencyProperty.RegisterAttached("Round", typeof(CornerRadius), typeof(Motion), new(new CornerRadius(17)));
    public static CornerRadius GetRound(DependencyObject o) => (CornerRadius)o.GetValue(RoundProperty);
    public static void SetRound(DependencyObject o, CornerRadius v) => o.SetValue(RoundProperty, v);

    /// <summary>Düğme logo geçişiyle dolar. Aynı anda ekranda tek dolu düğme olmalı.</summary>
    public static readonly DependencyProperty LitProperty = DependencyProperty.RegisterAttached("Lit", typeof(bool), typeof(Motion), new(false));
    public static bool GetLit(DependencyObject o) => (bool)o.GetValue(LitProperty);
    public static void SetLit(DependencyObject o, bool v) => o.SetValue(LitProperty, v);

    /// <summary>Öğe ilk göründüğünde belirir ve verilen kadar yukarı kayar.</summary>
    public static readonly DependencyProperty EnterProperty = DependencyProperty.RegisterAttached("Enter", typeof(double), typeof(Motion), new(0.0, OnEnter));
    public static double GetEnter(DependencyObject o) => (double)o.GetValue(EnterProperty);
    public static void SetEnter(DependencyObject o, double v) => o.SetValue(EnterProperty, v);

    private static void OnEnter(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement f || !Enabled) return;
        f.Loaded += Run;
        void Run(object s, RoutedEventArgs a)
        {
            f.Loaded -= Run;
            var y = new TranslateTransform();
            f.RenderTransform = y;
            // Bitince animasyon bırakılır ki Opacity'yi yazan tetikleyiciler çalışsın.
            f.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(420)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
            y.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation((double)e.NewValue, 0, Ms(520)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
        }
    }

    /// <summary>Camın üstünde imleci izleyen yumuşak ışık.</summary>
    public static readonly DependencyProperty SpotProperty = DependencyProperty.RegisterAttached("Spot", typeof(double), typeof(Motion), new(0.0, OnSpot));
    public static double GetSpot(DependencyObject o) => (double)o.GetValue(SpotProperty);
    public static void SetSpot(DependencyObject o, double v) => o.SetValue(SpotProperty, v);

    private static void OnSpot(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not Border b) return;
        b.IsHitTestVisible = false;
        b.Loaded += Attach;
        void Attach(object s, RoutedEventArgs a)
        {
            b.Loaded -= Attach;
            if ((b.TemplatedParent ?? b.Parent) is not FrameworkElement host) return;
            var radius = (double)e.NewValue;
            var light = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, RadiusX = radius, RadiusY = radius };
            // Büyük yüzeyde aynı ışık leke gibi durur; orada daha hafiftir.
            light.GradientStops.Add(new(Color.FromArgb((byte)(radius > 100 ? 0x10 : 0x2A), 255, 255, 255), 0));
            light.GradientStops.Add(new(Color.FromArgb(0, 255, 255, 255), 1));
            (b.Background, b.Opacity) = (light, 0);
            void Move(MouseEventArgs m) => light.Center = light.GradientOrigin = m.GetPosition(b);
            host.MouseEnter += (_, m) => { Move(m); Fade(b, 1, 180); };
            host.MouseMove += (_, m) => Move(m);
            host.MouseLeave += (_, _) => Fade(b, 0, 360);
        }
    }

    public static void Fade(UIElement e, double to, double ms, Action? done = null)
    {
        if (!Enabled) { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = to; done?.Invoke(); return; }
        var a = new DoubleAnimation(to, Ms(ms)) { EasingFunction = Out };
        if (done is not null) a.Completed += (_, _) => done();
        e.BeginAnimation(UIElement.OpacityProperty, a);
    }

    public static void Slide(TranslateTransform t, double from, double to, double ms)
    {
        if (!Enabled) { t.BeginAnimation(TranslateTransform.XProperty, null); t.X = to; return; }
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, to, Ms(ms)) { EasingFunction = Out });
    }

    public static void Margin(FrameworkElement e, Thickness to, double ms)
    {
        if (!Enabled || !e.IsLoaded) { e.BeginAnimation(FrameworkElement.MarginProperty, null); e.Margin = to; return; }
        e.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(to, Ms(ms)) { EasingFunction = Out });
    }

    // Kaydırma: ScrollViewer konumu bağlanabilir değildir, araya bir özellik girer.
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.RegisterAttached("Offset", typeof(double), typeof(Motion), new(0.0, (o, e) => ((ScrollViewer)o).ScrollToVerticalOffset((double)e.NewValue)));
    private static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached("Target", typeof(double), typeof(Motion), new(double.NaN));

    public static void ScrollTo(ScrollViewer s, double to, double ms = 320)
    {
        to = Math.Clamp(to, 0, s.ScrollableHeight);
        s.SetValue(TargetProperty, to);
        if (!Enabled) { s.ScrollToVerticalOffset(to); return; }
        var a = new DoubleAnimation(s.VerticalOffset, to, Ms(ms)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop };
        a.Completed += (_, _) => { if ((double)s.GetValue(TargetProperty) == to) { s.ScrollToVerticalOffset(to); s.SetValue(TargetProperty, double.NaN); } };
        s.BeginAnimation(OffsetProperty, a);
    }

    public static readonly DependencyProperty SmoothProperty = DependencyProperty.RegisterAttached("Smooth", typeof(bool), typeof(Motion), new(false, OnSmooth));
    public static bool GetSmooth(DependencyObject o) => (bool)o.GetValue(SmoothProperty);
    public static void SetSmooth(DependencyObject o, bool v) => o.SetValue(SmoothProperty, v);

    private static void OnSmooth(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not ScrollViewer s) return;
        // Kabarcıklanan olay: içteki kaydırılabilir alan tekerleği önce kendisi kullanır.
        s.MouseWheel += (_, m) => m.Handled = true;
        s.PreviewMouseWheel += (_, m) =>
        {
            if (m.Handled || s.ScrollableHeight <= 0 || InnerScrolls(m.OriginalSource as DependencyObject, s)) return;
            var from = (double)s.GetValue(TargetProperty) is var t && !double.IsNaN(t) ? t : s.VerticalOffset;
            ScrollTo(s, from - m.Delta, 260);
            m.Handled = true;
        };
    }

    private static bool InnerScrolls(DependencyObject? from, ScrollViewer outer)
    {
        for (var x = from; x is not null && x != outer; x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is ScrollViewer { ScrollableHeight: > 0, ComputedVerticalScrollBarVisibility: Visibility.Visible }) return true;
        return false;
    }
}
