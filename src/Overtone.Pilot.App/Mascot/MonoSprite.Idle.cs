using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Overtone.Pilot.Mascot
{
    public sealed partial class MonoSprite
    {
        // Artwork registration is in the original 1254-square canvas. Each moving
        // part has its own pivot with an overlap behind the adjacent layer.
        private static readonly Rect Sheet = new Rect(0, 0, 1254, 1254);
        private static readonly Geometry Body = MakeClip(
            "M0 688 L352 688 L378 700 L405 674 L770 674 L796 704 L837 682 " +
            "L1254 682 L1254 1254 L0 1254 L0 1060 L57 1035 Q100 950 171 991 L252 960 L252 756 L0 756 Z");
        private static readonly Geometry Head = MakeClip(
            "M0 0 H1254 V679 H882 L800 706 Q695 750 557 736 Q415 732 335 675 L0 684 Z");
        private static readonly Geometry Tip = MakeClip(
            "M0 759 H249 V970 L187 996 Q151 1069 60 1044 L0 1061 Z");
        private static readonly Brush Feather = EyeFeather();
        private BitmapSource seated = null!; // LoadArt
        private readonly BitmapSource[] eyes = new BitmapSource[4];
        private readonly Rect[] eyeRect = new Rect[4];

        private static Geometry MakeClip(string path)
        {
            var geometry = Geometry.Parse(path);
            geometry.Freeze();
            return geometry;
        }
        private static Brush EyeFeather()
        {
            var b = new RadialGradientBrush();
            b.GradientStops.Add(new GradientStop(Colors.White, 0));
            b.GradientStops.Add(new GradientStop(Colors.White, .825));
            b.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            b.Freeze();
            return b;
        }
        private void LoadSeated(string folder)
        {
            seated = ReadPng(Path.Combine(folder, "Mono-Seated.png"), 1254);
            var expressions = ReadPng(Path.Combine(folder, "Mono-Expressions.png"), 1254);
            if (seated.PixelHeight != 1254 || expressions.PixelHeight != 1254)
                throw new InvalidDataException("Expected square Mono idle artwork.");
            // The four expression frames share the nose as their registration point.
            int[] ax = { 333, 936, 334, 936 };
            int[] ay = { 265, 265, 893, 893 };
            double[] scale = { .4715, .467, .4685, .467 };
            for (int k = 0; k < 4; ++k)
            {
                var region = new Int32Rect(ax[k] - 151, ay[k] - 130, 296, 172);
                var cell = new CroppedBitmap(expressions, region);
                cell.Freeze();
                eyes[k] = cell;
                double r = 1.0 / scale[k];
                eyeRect[k] = new Rect(632 - 151*r, 552 - 130*r, region.Width*r, region.Height*r);
            }
        }
        private static double Pulse(double t, double start, double duration)
        {
            double f = (t - start) / duration;
            if (f <= 0 || f >= 1) return 0;
            return .5 - .5 * Math.Cos(2*Math.PI*f);
        }
        private static int Expression(double t)
        {
            // Two transitional cels on each blink. A glance never moves the paws.
            double d = Math.Min(Math.Abs(t - 1.84), Math.Min(Math.Abs(t - 5.65), Math.Abs(t - 10.37)));
            if (d < .066) return 1;
            if (d < .117) return 0;
            if (t > 3.21 && t < 4.19) return 3;
            if (t > 8.05 && t < 8.97) return 2;
            return -1;
        }
        private void Part(DrawingContext dc, Geometry geometry)
        {
            dc.PushClip(geometry);
            dc.DrawImage(seated, Sheet);
            dc.Pop();
        }
        private void DrawSeated(DrawingContext dc, double side, double elapsed)
        {
            double t = elapsed % 12.0;
            double inhale = still ? 0 : .5 - .5*Math.Cos(2*Math.PI*t/4);
            double glance = Pulse(t,3.10,1.55) - Pulse(t,7.94,1.52);
            double tip = still ? 0 : 1.1*Math.Sin(Math.PI*t/3)
                + 7.8*Pulse(t,.35,1.72) - 2.6*Pulse(t,1.92,1.05)
                + 9.3*Pulse(t,6.16,1.92) - 2.7*Pulse(t,7.89,1.20);
            double tilt = still ? 0 : -.38*Math.Sin(Math.PI*t/6) - 1.18*glance;
            double down = 2.0*Pulse(t,1.70,.39) + 2.0*Pulse(t,5.51,.39) + 2.0*Pulse(t,10.23,.39);
            double s = side / 1344.0;
            dc.PushTransform(new TranslateTransform((ActualWidth - side)/2 + 34*s,
                                                     (ActualHeight - side)/2 + 30*s));
            dc.PushTransform(new ScaleTransform(s,s));
            dc.PushTransform(new RotateTransform(tip,117,1013));
            Part(dc,Tip);
            dc.Pop();
            Part(dc,Body);
            dc.PushTransform(new TranslateTransform(0,down-8.5*inhale));
            dc.PushTransform(new RotateTransform(tilt,610,704));
            Part(dc,Head);
            int k = still ? -1 : Expression(t);
            if (k >= 0)
            {
                dc.PushOpacityMask(Feather);
                dc.DrawImage(eyes[k],eyeRect[k]);
                dc.Pop();
            }
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }
}
