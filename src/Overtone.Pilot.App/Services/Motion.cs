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

    private static readonly IEasingFunction Spring = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 });
    private static readonly IEasingFunction Glide = Frozen(new CubicEase { EasingMode = EasingMode.EaseInOut });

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
    public static readonly DependencyProperty LitProperty = DependencyProperty.RegisterAttached("Lit", typeof(bool), typeof(Motion), new(false, (o, _) => (o.GetValue(HaloLayerProperty) as Halo)?.Update()));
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
            var wait = GetStagger(f) * Order(f);
            // Bitince animasyon bırakılır ki Opacity'yi yazan tetikleyiciler çalışsın.
            f.BeginAnimation(UIElement.OpacityProperty, After(wait, 0, Rest(f), 420));
            y.BeginAnimation(TranslateTransform.YProperty, After(wait, (double)e.NewValue, 0, 520));
        }
    }

    /// <summary>Listedeki öğeler sırayla belirir; değer iki öğe arasındaki süredir (ms).</summary>
    public static readonly DependencyProperty StaggerProperty = DependencyProperty.RegisterAttached("Stagger", typeof(double), typeof(Motion), new(0.0));
    public static double GetStagger(DependencyObject o) => (double)o.GetValue(StaggerProperty);
    public static void SetStagger(DependencyObject o, double v) => o.SetValue(StaggerProperty, v);

    private static int Order(FrameworkElement f) => GetStagger(f) > 0 && VisualTreeHelper.GetParent(f) is { } box && ItemsControl.ItemsControlFromItemContainer(box) is { } list ? Math.Clamp(list.ItemContainerGenerator.IndexFromContainer(box), 0, 8) : 0;

    // Kapalı düğme yarı saydam durur; belirme 1'e çıkıp sonra sönmesin.
    private static double Rest(UIElement e) => (double)e.GetAnimationBaseValue(UIElement.OpacityProperty);

    // Beklerken başlangıç değeri tutulur; yalnız BeginTime verilseydi öğe önce görünüp sonra kaybolurdu.
    private static DoubleAnimationUsingKeyFrames After(double wait, double from, double to, double ms)
    {
        var a = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (wait > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(wait))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(wait + ms)), Out));
        return a;
    }

    /// <summary>Gizliyken görünür olan öğe birden çıkmaz, yumuşakça belirir.</summary>
    public static readonly DependencyProperty AppearProperty = DependencyProperty.RegisterAttached("Appear", typeof(bool), typeof(Motion), new(false, OnAppear));
    public static bool GetAppear(DependencyObject o) => (bool)o.GetValue(AppearProperty);
    public static void SetAppear(DependencyObject o, bool v) => o.SetValue(AppearProperty, v);

    private static void OnAppear(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is FrameworkElement f) f.IsVisibleChanged += (_, v) => { if ((bool)v.NewValue && Enabled && f.IsLoaded) f.BeginAnimation(UIElement.OpacityProperty, After(0, 0, Rest(f), 320)); };
    }

    /// <summary>Bağlı değer dolunca öğe küçükten büyüyerek yerine oturur (adımın onay işareti).</summary>
    public static readonly DependencyProperty PopProperty = DependencyProperty.RegisterAttached("Pop", typeof(string), typeof(Motion), new("", OnPop));
    public static string GetPop(DependencyObject o) => (string)o.GetValue(PopProperty);
    public static void SetPop(DependencyObject o, string v) => o.SetValue(PopProperty, v);

    private static void OnPop(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement { IsLoaded: true } f || !Enabled || e.NewValue is not string { Length: > 0 }) return;
        var s = new ScaleTransform();
        (f.RenderTransformOrigin, f.RenderTransform) = (new(0.5, 0.5), s);
        var grow = new DoubleAnimation(0.4, 1, Ms(420)) { EasingFunction = Spring };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        f.BeginAnimation(UIElement.OpacityProperty, After(0, 0, 1, 240));
    }

    /// <summary>Süren düşünmenin nefesi. Değer sıradır; öğe ekrandan kalkınca durur.</summary>
    public static readonly DependencyProperty PulseProperty = DependencyProperty.RegisterAttached("Pulse", typeof(int), typeof(Motion), new(0, OnPulse));
    public static int GetPulse(DependencyObject o) => (int)o.GetValue(PulseProperty);
    public static void SetPulse(DependencyObject o, int v) => o.SetValue(PulseProperty, v);

    private static void OnPulse(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement f || !Enabled) return;
        f.Loaded += (_, _) => f.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.2, Ms(720)) { BeginTime = TimeSpan.FromMilliseconds(180 * (int)e.NewValue), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        f.Unloaded += (_, _) => f.BeginAnimation(UIElement.OpacityProperty, null);
    }

    /// <summary>Camın üstünde imleci izleyen yumuşak ışık.</summary>
    public static readonly DependencyProperty SpotProperty = DependencyProperty.RegisterAttached("Spot", typeof(double), typeof(Motion), new(0.0, OnSpot));
    public static double GetSpot(DependencyObject o) => (double)o.GetValue(SpotProperty);
    public static void SetSpot(DependencyObject o, double v) => o.SetValue(SpotProperty, v);

    /// <summary>Camın kenarı imlece yakın yerde ışık alır.</summary>
    public static readonly DependencyProperty RimProperty = DependencyProperty.RegisterAttached("Rim", typeof(double), typeof(Motion), new(0.0, OnRim));
    public static double GetRim(DependencyObject o) => (double)o.GetValue(RimProperty);
    public static void SetRim(DependencyObject o, double v) => o.SetValue(RimProperty, v);

    /// <summary>İmlecin öğeye göre yeri. Testler gerçek fareye dokunmadan bunu değiştirir.</summary>
    public static Func<MouseEventArgs, IInputElement, Point> At { get; set; } = (m, e) => m.GetPosition(e);

    private static void OnSpot(DependencyObject o, DependencyPropertyChangedEventArgs e) => Follow(o, (double)e.NewValue, false);
    private static void OnRim(DependencyObject o, DependencyPropertyChangedEventArgs e) => Follow(o, (double)e.NewValue, true);

    private static void Follow(DependencyObject o, double radius, bool rim)
    {
        if (o is not Border b) return;
        b.IsHitTestVisible = false;
        b.Loaded += Attach;
        void Attach(object s, RoutedEventArgs a)
        {
            b.Loaded -= Attach;
            if ((b.TemplatedParent ?? b.Parent) is not FrameworkElement host) return;
            var light = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, RadiusX = radius, RadiusY = radius };
            // Büyük yüzeyde aynı ışık leke gibi durur; orada daha hafiftir.
            light.GradientStops.Add(new(Color.FromArgb((byte)(rim ? 0x9C : radius > 100 ? 0x10 : 0x2A), 255, 255, 255), 0));
            light.GradientStops.Add(new(Color.FromArgb(0, 255, 255, 255), 1));
            b.Opacity = 0;
            if (rim) b.BorderBrush = light; else b.Background = light;
            void Move(MouseEventArgs m) => light.Center = light.GradientOrigin = At(m, b);
            host.MouseEnter += (_, m) => { Move(m); Fade(b, 1, 180); };
            host.MouseMove += (_, m) => Move(m);
            host.MouseLeave += (_, _) => Fade(b, 0, 360);
        }
    }

    // ---- Düğmenin ışığı ----

    /// <summary>Düğmenin altında logo geçişinden yumuşak bir ışık: üstüne gelince ve düğme doluyken görünür.</summary>
    public static readonly DependencyProperty HaloProperty = DependencyProperty.RegisterAttached("Halo", typeof(bool), typeof(Motion), new(false));
    public static bool GetHalo(DependencyObject o) => (bool)o.GetValue(HaloProperty);
    public static void SetHalo(DependencyObject o, bool v) => o.SetValue(HaloProperty, v);
    private static readonly DependencyProperty HaloLayerProperty = DependencyProperty.RegisterAttached("HaloLayer", typeof(object), typeof(Motion));

    /// <summary>Düğme şablonunun kökünde durur; basınca yayılan dalgayı ve ana düğmenin ışığını kurar.</summary>
    public static readonly DependencyProperty TouchProperty = DependencyProperty.RegisterAttached("Touch", typeof(bool), typeof(Motion), new(false, OnTouch));
    public static bool GetTouch(DependencyObject o) => (bool)o.GetValue(TouchProperty);
    public static void SetTouch(DependencyObject o, bool v) => o.SetValue(TouchProperty, v);

    private static void OnTouch(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not Grid root || !Enabled) return;
        root.Loaded += Attach;
        void Attach(object s, RoutedEventArgs a)
        {
            root.Loaded -= Attach;
            if (root.TemplatedParent is not Control host) return;
            var round = GetRound(host);
            var wave = new Border { CornerRadius = round, IsHitTestVisible = false, Opacity = 0 };
            // Yazının altında kalır; içerik son çocuktur.
            root.Children.Insert(root.Children.Count - 1, wave);
            host.PreviewMouseLeftButtonDown += (_, m) => Wave(wave, At(m, wave));
            if (!GetHalo(host)) return;
            var halo = new Halo(root, host, round);
            host.SetValue(HaloLayerProperty, halo);
            halo.Update();
        }
    }

    private static void Wave(Border b, Point at)
    {
        var light = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = at, GradientOrigin = at };
        light.GradientStops.Add(new(Color.FromArgb(0x30, 255, 255, 255), 0));
        light.GradientStops.Add(new(Color.FromArgb(0x26, 255, 255, 255), 0.7));
        light.GradientStops.Add(new(Color.FromArgb(0, 255, 255, 255), 1));
        b.Background = light;
        var reach = new Vector(Math.Max(at.X, b.ActualWidth - at.X), Math.Max(at.Y, b.ActualHeight - at.Y)).Length * 1.4;
        var grow = new DoubleAnimation(6, Math.Max(12, reach), Ms(620)) { EasingFunction = Out };
        light.BeginAnimation(RadialGradientBrush.RadiusXProperty, grow);
        light.BeginAnimation(RadialGradientBrush.RadiusYProperty, grow);
        var fade = new DoubleAnimation(1, 0, Ms(720)) { EasingFunction = Glide };
        fade.Completed += (_, _) => { if (ReferenceEquals(b.Background, light)) b.Background = null; };
        b.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private sealed class Halo
    {
        private readonly Control _host;
        private readonly Border _glow, _sheen;
        private bool _over;

        public Halo(Grid root, Control host, CornerRadius round)
        {
            _host = host;
            _glow = new() { CornerRadius = round, Margin = new(3, 5, 3, -3), IsHitTestVisible = false, Opacity = 0, Visibility = Visibility.Collapsed, Background = (Brush)host.FindResource("Overtone"), Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 20, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance } };
            _sheen = new() { CornerRadius = round, IsHitTestVisible = false };
            root.Children.Insert(0, _glow);
            root.Children.Insert(root.Children.Count - 1, _sheen);
            host.MouseEnter += (_, _) => { _over = true; Update(); Sheen(); };
            host.MouseLeave += (_, _) => { _over = false; Update(); };
            host.IsEnabledChanged += (_, _) => Update();
        }

        public void Update()
        {
            var to = !_host.IsEnabled ? 0 : _over ? 0.5 : GetLit(_host) ? 0.28 : 0;
            if (to > 0) _glow.Visibility = Visibility.Visible;
            // Görünmeyen bulanıklık çizilmesin.
            Fade(_glow, to, to > 0 ? 320 : 520, to > 0 ? null : () => { if (_glow.Opacity < 0.01) _glow.Visibility = Visibility.Collapsed; });
        }

        private void Sheen()
        {
            var move = new TranslateTransform(-1, 0);
            var light = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0.35), RelativeTransform = move };
            light.GradientStops.Add(new(Color.FromArgb(0, 255, 255, 255), 0.25));
            light.GradientStops.Add(new(Color.FromArgb(0x3C, 255, 255, 255), 0.5));
            light.GradientStops.Add(new(Color.FromArgb(0, 255, 255, 255), 0.75));
            _sheen.Background = light;
            var pass = new DoubleAnimation(-1, 1, Ms(950)) { EasingFunction = Glide };
            pass.Completed += (_, _) => { if (ReferenceEquals(_sheen.Background, light)) _sheen.Background = null; };
            move.BeginAnimation(TranslateTransform.XProperty, pass);
        }
    }

    /// <summary>Düğmenin simgesi, üstüne gelince döner (derece).</summary>
    public static readonly DependencyProperty TurnProperty = DependencyProperty.RegisterAttached("Turn", typeof(double), typeof(Motion), new(0.0, OnIcon));
    public static double GetTurn(DependencyObject o) => (double)o.GetValue(TurnProperty);
    public static void SetTurn(DependencyObject o, double v) => o.SetValue(TurnProperty, v);

    /// <summary>Düğmenin simgesi, üstüne gelince yukarı kayar (piksel).</summary>
    public static readonly DependencyProperty NudgeProperty = DependencyProperty.RegisterAttached("Nudge", typeof(double), typeof(Motion), new(0.0, OnIcon));
    public static double GetNudge(DependencyObject o) => (double)o.GetValue(NudgeProperty);
    public static void SetNudge(DependencyObject o, double v) => o.SetValue(NudgeProperty, v);

    private static void OnIcon(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement f || !Enabled) return;
        var turn = e.Property == TurnProperty;
        f.Loaded += Attach;
        void Attach(object s, RoutedEventArgs a)
        {
            f.Loaded -= Attach;
            DependencyObject? x = f;
            while (x is not null and not System.Windows.Controls.Primitives.ButtonBase) x = VisualTreeHelper.GetParent(x);
            if (x is not UIElement host) return;
            Transform move = turn ? new RotateTransform() : new TranslateTransform();
            (f.RenderTransformOrigin, f.RenderTransform) = (new(0.5, 0.5), move);
            var p = turn ? RotateTransform.AngleProperty : TranslateTransform.YProperty;
            void Go(double to) => move.BeginAnimation(p, new DoubleAnimation(to, Ms(380)) { EasingFunction = Out });
            host.MouseEnter += (_, _) => Go(turn ? (double)e.NewValue : -(double)e.NewValue);
            host.MouseLeave += (_, _) => Go(0);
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

    private static readonly DependencyProperty AtEndProperty = DependencyProperty.RegisterAttached("AtEnd", typeof(bool), typeof(Motion), new(true));

    public static void ScrollTo(ScrollViewer s, double to, double ms = 320)
    {
        to = Math.Clamp(to, 0, s.ScrollableHeight);
        s.SetValue(TargetProperty, to);
        if (!Enabled) { s.ScrollToVerticalOffset(to); s.SetValue(TargetProperty, double.NaN); return; }
        // Bitince değer tutulur. Bırakılsaydı özellik başlangıçtaki 0'a döner, liste en üste sıçrardı.
        var a = new DoubleAnimation(s.VerticalOffset, to, Ms(ms)) { EasingFunction = Out };
        a.Completed += (_, _) => { if ((double)s.GetValue(TargetProperty) == to) s.SetValue(TargetProperty, double.NaN); };
        s.BeginAnimation(OffsetProperty, a);
    }

    /// <summary>Kullanıcı en alttaysa listeyi orada tutar. Yukarıda bir şey okuyorsa yerinden oynatmaz; force onu her durumda alta indirir.</summary>
    public static void KeepEnd(ScrollViewer s, bool force = false)
    {
        if (force) s.SetValue(AtEndProperty, true);
        if ((bool)s.GetValue(AtEndProperty)) s.Dispatcher.BeginInvoke(() => { if ((bool)s.GetValue(AtEndProperty)) ScrollTo(s, double.MaxValue, 420); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // Çubuk elle tutulunca süren kaydırma durur; önce bulunulan yer yazılır ki değer başa dönmesin.
    private static void Hold(ScrollViewer s)
    {
        s.SetValue(OffsetProperty, s.VerticalOffset);
        s.BeginAnimation(OffsetProperty, null);
        s.SetValue(TargetProperty, double.NaN);
    }

    private static bool NearEnd(ScrollViewer s, double at) => at >= s.ScrollableHeight - 24;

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
            s.SetValue(AtEndProperty, NearEnd(s, from - m.Delta));
            m.Handled = true;
        };
        s.PreviewMouseLeftButtonDown += (_, m) => { if (OnBar(m.OriginalSource as DependencyObject, s)) Hold(s); };
        // Süren tekerlek hareketi, klavyeyle gidilen yeri geri çekmesin.
        s.PreviewKeyDown += (_, k) => { if (k.Key is Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Up or Key.Down) Hold(s); };
        s.ScrollChanged += (_, m) =>
        {
            if (m.OriginalSource != s || m.ExtentHeightChange != 0 || m.ViewportHeightChange != 0 || !double.IsNaN((double)s.GetValue(TargetProperty))) return;
            s.SetValue(AtEndProperty, NearEnd(s, s.VerticalOffset));
        };
    }

    private static bool OnBar(DependencyObject? from, ScrollViewer s)
    {
        for (var x = from; x is not null && x != s; x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is System.Windows.Controls.Primitives.ScrollBar b) return b.TemplatedParent == s;
        return false;
    }

    private static bool InnerScrolls(DependencyObject? from, ScrollViewer outer)
    {
        for (var x = from; x is not null && x != outer; x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is ScrollViewer { ScrollableHeight: > 0, ComputedVerticalScrollBarVisibility: Visibility.Visible }) return true;
        return false;
    }
}
