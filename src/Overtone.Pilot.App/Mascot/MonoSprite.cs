using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
using System.Windows.Threading;

namespace Overtone.Pilot.Mascot
{
    public enum MonoPose { Idle, Listening, Thinking, Reply, Dance }

    // Use on the WPF UI thread. The host owns playback time and interaction.
    public sealed partial class MonoSprite : FrameworkElement
    {
        private readonly BitmapSource[] frames = new BitmapSource[7];
        // The 512-unit square is registered at the feet, allowing for head movement.
        private static readonly int[] Left = { 0, 27, 24, 5, 17, 24, 32 };
        private static readonly int[] Top = { 7, 12, 7, 0, -2, -2, 3 };
        private static readonly int[] Step = { 1, 0, 1, 2 };
        private int frame = 3;
        private int lift;
        private int shift;
        private readonly Stopwatch idleTime = new Stopwatch();
        private readonly DispatcherTimer idleTimer;
        private bool still;
        private double seconds;

        public MonoSprite()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            idleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            idleTimer.Interval = TimeSpan.FromMilliseconds(1000.0 / 24);
            idleTimer.Tick += delegate { SetIdleTime(idleTime.Elapsed.TotalSeconds); };
            IsVisibleChanged += delegate { UpdateTimer(); };
            Loaded += delegate { UpdateTimer(); };
            Unloaded += delegate { idleTimer.Stop(); idleTime.Stop(); };
        }

        private void UpdateTimer()
        {
            bool active = IsLoaded && IsVisible && frame == 3 && !still && seated != null;
            if (active && !idleTimer.IsEnabled) { idleTime.Start(); idleTimer.Start(); }
            if (!active && idleTimer.IsEnabled) { idleTimer.Stop(); idleTime.Stop(); }
        }

        // This clock is also used by the offscreen preview.
        internal void SetIdleTime(double value)
        {
            seconds = value;
            if (frame == 3 && !still) InvalidateVisual();
        }

        private static BitmapSource ReadPng(string path, int width)
        {
            var image = new BitmapImage();
            using (var stream = File.OpenRead(path))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.DecodePixelWidth = width;
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        // Call once per instance, e.g. LoadArt(Path.Combine(AppContext.BaseDirectory, "Assets", "Mono")).
        public void LoadArt(string folder)
        {
            VerifyAccess();
            var atlas = ReadPng(Path.Combine(folder, "Mono-Poses.png"), 1536);
            var listen = ReadPng(Path.Combine(folder, "Mono-Listen.png"), 512);
            if (atlas.PixelHeight != 1024 || listen.PixelHeight != 512)
                throw new InvalidDataException("Unexpected Mono artwork size.");
            for (int i = 0; i < 6; ++i)
            {
                var cell = new CroppedBitmap(atlas, new Int32Rect(i % 3 * 512, i / 3 * 512, 512, 512));
                cell.Freeze();
                frames[i] = cell;
            }
            frames[6] = listen;
            LoadSeated(folder);
            UpdateTimer();
            InvalidateVisual();
        }

        // beats = current position in quarter notes, including the fractional part.
        // Idle has its own visible-only clock. Dance uses the host transport.
        public void ShowPose(MonoPose pose, double beats = 0, bool reduceMotion = false)
        {
            VerifyAccess();
            int next = 3, y = 0, x = 0;
            switch (pose)
            {
                case MonoPose.Listening: next = 6; break;
                case MonoPose.Thinking: next = 4; break;
                case MonoPose.Reply: next = 5; break;
                case MonoPose.Dance:
                    if (reduceMotion || double.IsNaN(beats) || double.IsInfinity(beats)) { next = 6; break; }
                    double cycle = ((beats % 2) + 2) % 2;
                    next = Step[(int)Math.Floor((cycle + 0.25) * 2) % 4];
                    double swing = Math.Sin(cycle * Math.PI);
                    y = (int)Math.Round(11 * swing * swing);
                    x = (int)Math.Round(-6 * swing);
                    break;
            }
            if (next == frame && lift == y && shift == x && still == reduceMotion) return;
            if (next != frame || still != reduceMotion) { idleTime.Reset(); seconds = 0; }
            still = reduceMotion;
            frame = next;
            lift = y;
            shift = x;
            UpdateTimer();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double side = Math.Min(112, Math.Min(availableSize.Width, availableSize.Height));
            return new Size(side, side);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (frames[frame] == null) return;
            double side = Math.Min(ActualWidth, ActualHeight);
            if (side <= 0) return;
            if (frame == 3)
            {
                DrawSeated(dc, side, still ? 0 : seconds);
                return;
            }
            // A small inset keeps the ears and scarf inside the element at every beat.
            double unit = side / 536.0;
            double size = (frame == 6 ? 492 : 512) * unit;
            double x = (ActualWidth - side) / 2 + (12 + Left[frame] + shift) * unit;
            double y = (ActualHeight - side) / 2 + (12 + Top[frame] - lift) * unit;
            dc.DrawImage(frames[frame], new Rect(x, y, size, size));
        }
    }
}
