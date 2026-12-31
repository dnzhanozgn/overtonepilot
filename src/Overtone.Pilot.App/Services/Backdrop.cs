using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Overtone.Pilot.App.Services;

/// <summary>
/// Buzlu cam: Source'un bu öğenin altında kalan parçasını bulanık çizer. Source bu öğeyi içermemelidir.
/// Yalnız arkadaki görüntü değişince yeniden çizilir.
/// </summary>
public sealed class Backdrop : Grid
{
    private const double Blur = 28;
    private readonly VisualBrush _brush = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private readonly Rectangle _image;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(FrameworkElement), typeof(Backdrop), new(null, (o, e) => ((Backdrop)o)._brush.Visual = (Visual?)e.NewValue));
    public FrameworkElement? Source { get => (FrameworkElement?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public double Round { get; set; } = 20;

    public Backdrop()
    {
        IsHitTestVisible = false;
        // Kenarda bulanıklık solmasın diye görüntü taşar, sonra köşeli kırpılır.
        _image = new Rectangle { Fill = _brush, Margin = new Thickness(-Blur), Effect = new BlurEffect { Radius = Blur, RenderingBias = RenderingBias.Performance } };
        Children.Add(_image);
        LayoutUpdated += (_, _) => Follow();
    }

    protected override Size ArrangeOverride(Size size)
    {
        Clip = new RectangleGeometry(new Rect(size), Round, Round);
        return base.ArrangeOverride(size);
    }

    private void Follow()
    {
        if (!IsVisible || Source is not { } s || ActualWidth <= 0 || PresentationSource.FromVisual(this) is null) return;
        var r = TransformToVisual(s).TransformBounds(new Rect(RenderSize));
        r.Inflate(Blur, Blur);
        if (r != _brush.Viewbox) _brush.Viewbox = r;
    }
}
