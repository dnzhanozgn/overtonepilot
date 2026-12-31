using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Screen;

namespace Overtone.Pilot.App.Views;

public partial class ScreenWindow : Window
{
    private readonly MainViewModel _vm;
    private AttachedFrame? _frame;

    public ScreenWindow(MainViewModel vm) { _vm = vm; InitializeComponent(); OnRefresh(this, new RoutedEventArgs()); }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        List.ItemsSource = _vm.Services.Screen.Windows();
        List.SelectedIndex = -1;
    }

    private async void OnCapture(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not WindowRef w) { Status.Text = L.T("ui.pickWindow"); return; }
        Shot.IsEnabled = false;
        try
        {
            var shot = await Task.Run(() => _vm.Services.Screen.Capture(w));
            _frame = ToFrame(shot);
            Preview.Source = Decode(_frame.Frame.Png);
            Attach.IsEnabled = true;
            Status.Text = L.F("ui.frameSize", _frame.Frame.Width, _frame.Frame.Height);
        }
        catch (Exception x) when (x is InvalidOperationException or Win32Exception) { Status.Text = x.Message; }
        finally { Shot.IsEnabled = true; }
    }

    private void OnAttach(object sender, RoutedEventArgs e) { _vm.Frame = _frame; Close(); }

    public static AttachedFrame ToFrame(CapturedWindow shot)
    {
        var (w, h) = (shot.Bounds.Width, shot.Bounds.Height);
        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, shot.Bgra, w * 4);
        source.Freeze();
        var (fw, fh) = ImageFit.Fit(w, h);
        var small = Render(source, fw, fh, null);
        return new(shot, new ScreenFrame(shot.Window.Title, Encode(small), fw, fh), (x, y) => Encode(Render(source, w, h, new Point(x, y))));
    }

    private static BitmapSource Render(BitmapSource source, int w, int h, Point? mark)
    {
        var v = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
        using (var c = v.RenderOpen())
        {
            c.DrawImage(source, new Rect(0, 0, w, h));
            if (mark is { } p)
            {
                c.DrawEllipse(null, new Pen(Brushes.Black, 7), p, 18, 18);
                c.DrawEllipse(null, new Pen(Brushes.White, 3), p, 18, 18);
            }
        }
        var r = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        r.Render(v);
        r.Freeze();
        return r;
    }

    private static byte[] Encode(BitmapSource s)
    {
        var e = new PngBitmapEncoder();
        e.Frames.Add(BitmapFrame.Create(s));
        using var m = new MemoryStream();
        e.Save(m);
        return m.ToArray();
    }

    private static BitmapImage Decode(byte[] png)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.StreamSource = new MemoryStream(png);
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.EndInit();
        b.Freeze();
        return b;
    }
    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); MainWindow.PaintCaption(this); }
}
