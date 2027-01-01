using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Overtone.Pilot.App.Services;

namespace Overtone.Pilot.App.Views;

/// <summary>
/// Açılış karşılaması: selamlar sırayla yazılır, birbirinin içinde erir; altlarındaki ince çizgi yukarı çıkıp başlığın çizgisi olur.
/// Yazı tipleri Windows'la gelir. Tıklama ya da tuş hemen geçer; Windows'ta animasyon kapalıysa hiç görünmez.
/// </summary>
public sealed class Greeting : Grid
{
    private const string Pen = "Gabriola, Segoe Script, Segoe UI";

    /// <summary>Dil kodu, selam, yazı tipi, boy. Gabriola'nın harfleri küçük durduğu için boyu büyüktür.</summary>
    public static readonly IReadOnlyList<(string Code, string Text, string Font, double Size)> Words =
    [
        ("en", "Hello", Pen, 132), ("tr", "Merhaba", Pen, 132), ("es", "Hola", Pen, 132), ("ja", "こんにちは", "Yu Gothic UI Light, Yu Gothic Light, Yu Gothic UI", 74),
        ("fr", "Bonjour", Pen, 132), ("ko", "안녕하세요", "Malgun Gothic Semilight, Malgun Gothic", 70), ("it", "Ciao", Pen, 132), ("ru", "Привет", Pen, 132),
        ("de", "Hallo", Pen, 132), ("zh-CN", "你好", "Microsoft YaHei UI Light, Microsoft YaHei Light, Microsoft YaHei UI", 80), ("pt-BR", "Olá", Pen, 132),
    ];

    private readonly Grid _stage = new() { Height = 260, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = false };
    private readonly Rectangle _line = new() { Height = 2, Width = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly TranslateTransform _lineAt = new();
    private Action? _done;
    private bool _leaving;

    public Greeting()
    {
        Background = (Brush)Application.Current.FindResource("Bg");
        _line.Fill = (Brush)Application.Current.FindResource("Overtone");
        _line.RenderTransform = _lineAt;
        Children.Add(_stage);
        Children.Add(_line);
        MouseDown += (_, _) => Skip();
    }

    public bool IsRunning { get; private set; }

    /// <summary>Önce arayüzün dili, sonra listeden sırayla dört selam daha. Başlangıç yeri her açılışta değişir.</summary>
    public static IReadOnlyList<(string Code, string Text, string Font, double Size)> Pick(string language, int seed, int count = 5)
    {
        var first = Words.FirstOrDefault(w => w.Code == language) is { Text: not null } own ? own : Words[0];
        var rest = Words.Where(w => w.Code != first.Code).ToList();
        return [first, .. Enumerable.Range(0, count - 1).Select(i => rest[(int)((uint)(seed + i) % rest.Count)])];
    }

    public async Task PlayAsync(string language, Action done)
    {
        _done = done;
        if (!Motion.Enabled) { Leave(); return; }
        IsRunning = true;
        _lineAt.Y = ActualHeight / 2 + 128;
        _line.BeginAnimation(WidthProperty, new DoubleAnimation(0, 150, Ms(1500)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        await Task.Delay(150);
        foreach (var (word, last) in Pick(language, Environment.TickCount) is var p ? p.Select((w, i) => (w, i == p.Count - 1)) : [])
        {
            if (_leaving) return;
            var t = Write(word);
            await Task.Delay(last ? 1000 : 760);
            if (_leaving) return;
            if (!last) Motion.Fade(t, 0, 380, () => _stage.Children.Remove(t));
            await Task.Delay(last ? 0 : 90);
        }
        Skip();
    }

    /// <summary>Selam soldan sağa, yumuşak kenarlı bir perde açılarak yazılır.</summary>
    internal UIElement Write((string Code, string Text, string Font, double Size) w)
    {
        var text = new TextBlock { Text = w.Text, FontFamily = new(w.Font), FontSize = w.Size, Foreground = Brushes.White, Margin = new(70, 0, 70, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (w.Font == Pen) Typography.SetStylisticSet6(text, true);
        var box = new Viewbox { Child = text, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (Motion.Enabled)
        {
            var (lit, dark) = (new GradientStop(Colors.Black, -0.35), new GradientStop(Colors.Transparent, 0));
            box.OpacityMask = new LinearGradientBrush([lit, dark], new Point(0, 0), new Point(1, 0));
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            lit.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(-0.35, 1, Ms(820)) { EasingFunction = ease });
            dark.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0, 1.35, Ms(820)) { EasingFunction = ease });
        }
        _stage.Children.Add(box);
        return box;
    }

    /// <summary>Kalan selamları beklemeden ana ekrana geçer.</summary>
    public void Skip()
    {
        if (_leaving || !IsRunning) return;
        _leaving = true;
        var ease = new QuinticEase { EasingMode = EasingMode.EaseInOut };
        Motion.Fade(_stage, 0, 420);
        _line.BeginAnimation(WidthProperty, new DoubleAnimation(ActualWidth, Ms(720)) { EasingFunction = ease });
        _lineAt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(52, Ms(720)) { EasingFunction = ease });
        // Zemin çizgi yerine varırken açılır; ana ekran altından gelir.
        var open = new DoubleAnimation(1, 0, Ms(560)) { BeginTime = TimeSpan.FromMilliseconds(420), EasingFunction = Motion.Out };
        open.Completed += (_, _) => Leave();
        BeginAnimation(OpacityProperty, open);
    }

    private void Leave()
    {
        IsRunning = false;
        _leaving = true;
        Visibility = Visibility.Collapsed;
        _stage.Children.Clear();
        _done?.Invoke();
        _done = null;
    }

    private static Duration Ms(double ms) => TimeSpan.FromMilliseconds(ms);
}
