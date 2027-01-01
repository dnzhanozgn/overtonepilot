using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Mascot;

namespace Overtone.Pilot.App.Views;

/// <summary>
/// Pilot küçültülünce kalan tek şey: saydam pencerede stüdyo kedisi. Aynı görünüm modelini kullanır; ikinci sohbet, sunucu veya ana pencere açmaz.
/// Odağı hiç almaz, yalnız balondaki mesaj alanı tıklamayla alır. Ana pencere görev çubuğunda durduğu için dönüş her zaman açıktır.
/// </summary>
public sealed class MonoWindow : Window
{
    public const double Side = 112;
    private readonly MainViewModel _vm;
    private readonly PilotSettings _settings;
    private readonly Action _restore;
    private readonly MonoSprite _mono;
    private readonly MonoBubble _bubble;
    private readonly BeatClock _clock = new(() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
    private readonly DispatcherTimer _frames, _pulse, _click, _wave;
    private readonly int _doubleClick = (int)GetDoubleClickTime();
    private (int X, int Y) _grab;
    private PixelRect _from;
    private bool _dragging, _asking, _closing, _hover;
    // Dururken fareyle gelinince dansın temposu: Live'daki proje, o bilinmiyorsa 112.
    private double _tempo = 112;
    private long _since = Stopwatch.GetTimestamp();
    private int _replies;

    public MonoWindow(MainViewModel vm, PilotSettings settings, Action restore, string? art = null)
    {
        (_vm, _settings, _restore) = (vm, settings, restore);
        (WindowStyle, AllowsTransparency, Background, ResizeMode, ShowInTaskbar, ShowActivated, SizeToContent) = (WindowStyle.None, true, Brushes.Transparent, ResizeMode.NoResize, false, false, SizeToContent.Manual);
        (Width, Height, WindowStartupLocation, Title, Cursor) = (Side, Side, WindowStartupLocation.Manual, "Mono", Cursors.Hand);
        // Kullanıcının kararı: kedi tam ekran Live'ın arkasında kaybolmasın diye hep üstte durur. "Üstte tut" yalnız ana pencereyi ilgilendirir.
        Topmost = true;
        _mono = new() { Width = Side, Height = Side };
        // Çizim eksikse burada hata çıkar; çağıran pencereyi her zamanki gibi küçültür.
        _mono.LoadArt(art ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Mono"));
        Content = _mono;
        AutomationProperties.SetName(this, L.T("mono.name"));
        _bubble = new(vm, Restore);
        _bubble.SizeChanged += (_, _) => PlaceBubble();
        _bubble.Typing += Mood;
        _frames = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _frames.Tick += (_, _) => Frame();
        _pulse = new() { Interval = TimeSpan.FromSeconds(1) };
        _pulse.Tick += (_, _) => _ = PulseAsync();
        _click = new() { Interval = TimeSpan.FromMilliseconds(Math.Min(260, _doubleClick)) };
        _click.Tick += (_, _) => { _click.Stop(); ToggleBubble(true); };
        _wave = new() { Interval = TimeSpan.FromSeconds(1) };
        _wave.Tick += (_, _) => { _wave.Stop(); Mood(); };
        _replies = vm.Replies;
        IsVisibleChanged += (_, _) => { if (IsVisible) Wake(); else Sleep(); };
    }

    public MonoPose Pose { get; private set; } = MonoPose.Idle;
    public MonoBubble Bubble => _bubble;
    /// <summary>Testler pencereyi görünen ekranın dışında tutar.</summary>
    internal PixelRect? Area { get; init; }
    /// <summary>İmlecin ekrandaki yeri. Testler kullanıcının faresine dokunmadan kendi yerini verir.</summary>
    internal Func<(int X, int Y)> CursorAt { get; init; } = () => { GetCursorPos(out var p); return (p.X, p.Y); };
    internal bool Animating => _frames.IsEnabled;

    /// <summary>Kedi, öndeki pencerenin odağına dokunmadan görünür.</summary>
    public void Appear()
    {
        var h = new WindowInteropHelper(this).EnsureHandle();
        var area = WorkArea(Application.Current?.MainWindow is { } m && m != this ? new WindowInteropHelper(m).Handle : h);
        var size = Pixels(Side, h);
        var at = _settings is { MonoX: { } x, MonoY: { } y } ? new PixelRect(x, y, x + size, y + size) : new(area.Right - size - 24, area.Bottom - size - 24, area.Right - 24, area.Bottom - 24);
        Put(h, at.MoveInto(AreaOf(at)));
        Show();
        // Diğer üstte duran pencerelerin de önüne gelir; odağı almaz.
        SetWindowPos(h, -1, 0, 0, 0, 0, 0x13);
        Settle();
    }

    public void Vanish() { _click.Stop(); _bubble.Hide(); Hide(); }

    /// <summary>Uygulama kapanırken çağrılır.</summary>
    public void CloseForGood() { _closing = _bubble.MayClose = true; _bubble.Close(); Close(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Kedi kapatılırsa Pilot kaybolmaz; ana pencere görev çubuğunda durur.
        if (!_closing) { e.Cancel = true; Vanish(); }
        base.OnClosing(e);
    }

    private void Restore() { Vanish(); _restore(); }

    // ---- Fare üstünde ----

    /// <summary>Fare üstündeyken dans eder. Kedi kımıldadıkça kenarı imlecin altından kaçar; bu yüzden ayrılma, çizime değil pencerenin alanına göre anlaşılır.</summary>
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (Still) return;
        _hover = true;
        Mood();
    }

    private bool Over()
    {
        var (x, y) = CursorAt();
        var r = Bounds();
        return x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
    }

    // ---- Tıklama ve sürükleme ----

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount >= 2) { Restore(); return; }
        (_grab, _from, _dragging) = (CursorAt(), Bounds(), false);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var (x, y) = CursorAt();
        DragBy(x - _grab.X, y - _grab.Y);
    }

    internal void DragBy(int dx, int dy)
    {
        if (_from.Width == 0) _from = Bounds();
        if (!_dragging && Math.Abs(dx) < Pixels(SystemParameters.MinimumHorizontalDragDistance + 1) && Math.Abs(dy) < Pixels(SystemParameters.MinimumVerticalDragDistance + 1)) return;
        _dragging = true;
        Put(Handle, new(_from.Left + dx, _from.Top + dy, _from.Right + dx, _from.Bottom + dy));
        PlaceBubble();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        // Bırakma, OnLostMouseCapture'da taşımayı bitirmeden önce tıklamayı ayırır.
        var click = !_dragging;
        ReleaseMouseCapture();
        if (click) Release();
    }

    /// <summary>Fareyi başka bir pencere alırsa da taşıma biter; kedi olduğu yerde kalır.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_dragging) Release(); else _from = default;
        base.OnLostMouseCapture(e);
    }

    internal void Release()
    {
        _from = default;
        if (!_dragging) { _click.Stop(); _click.Start(); return; }
        _dragging = false;
        Settle();
        var r = Bounds();
        (_settings.MonoX, _settings.MonoY) = (r.Left, r.Top);
        _vm.SaveSettings();
    }

    internal void ToggleBubble(bool focus)
    {
        if (_bubble.IsVisible) { _bubble.Leave(); return; }
        _bubble.Open(focus);
        PlaceBubble();
    }

    // ---- Yer ----

    private nint Handle => new WindowInteropHelper(this).Handle;
    internal PixelRect Bounds() { GetWindowRect(Handle, out var r); return r; }
    private int Pixels(double dip, nint h = 0) => (int)Math.Round(dip * GetDpiForWindow(h == 0 ? Handle : h) / 96.0);

    /// <summary>Monitör, çalışma alanı veya DPI değişince kedi görünen alana döner.</summary>
    private void Settle()
    {
        if (Handle == 0 || _dragging) return;
        var r = Bounds();
        Put(Handle, r.MoveInto(AreaOf(r)));
        PlaceBubble();
    }

    private void PlaceBubble()
    {
        if (!_bubble.IsVisible) return;
        var h = new WindowInteropHelper(_bubble).Handle;
        GetWindowRect(h, out var b);
        var me = Bounds();
        Put(h, me.Beside(b.Width, b.Height, AreaOf(me), Pixels(4)));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // WS_EX_NOACTIVATE ve WS_EX_TOOLWINDOW: tıklamak DAW'ın odağını almaz, kedi Alt+Tab'da görünmez.
        SetWindowLongPtr(Handle, -20, GetWindowLongPtr(Handle, -20) | 0x08000000 | 0x80);
        HwndSource.FromHwnd(Handle)!.AddHook((nint _, int msg, nint _, nint _, ref bool _) =>
        {
            // WM_SETTINGCHANGE, WM_DISPLAYCHANGE, WM_DPICHANGED
            if (msg is 0x1A or 0x7E or 0x2E0) Dispatcher.BeginInvoke(Settle, DispatcherPriority.Background);
            return 0;
        });
    }

    // ---- Duruş ve ritim ----

    private void Wake()
    {
        _replies = _vm.Replies;
        _vm.PropertyChanged += OnVm;
        _vm.Audio.PropertyChanged += OnVm;
        _pulse.Start();
        _ = PulseAsync();
        Mood();
    }

    private void Sleep()
    {
        _vm.PropertyChanged -= OnVm;
        _vm.Audio.PropertyChanged -= OnVm;
        foreach (var t in new[] { _pulse, _frames, _wave, _click }) t.Stop();
        _hover = false;
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsBusy) && !_vm.IsBusy && _vm.Replies != _replies) { _replies = _vm.Replies; _wave.Stop(); _wave.Start(); }
        if (e.PropertyName is nameof(MainViewModel.IsBusy) or nameof(AudioViewModel.IsPlaying)) { if (sender == _vm.Audio) _ = PulseAsync(); Mood(); }
    }

    /// <summary>Saniyede bir okunur. Live'ın yalnız oturum bilgisi istenir; ses hiç alınmaz.</summary>
    internal async Task PulseAsync()
    {
        if (_vm.Audio.IsPlaying) { FromPlayer(); Mood(); return; }
        if (_asking || _vm.IsBusy) return;
        _asking = true;
        try
        {
            var t = Stopwatch.GetTimestamp();
            var s = await _vm.PlaybackAsync();
            if (!IsVisible || _vm.Audio.IsPlaying) return;
            if (s?.Tempo is >= 40 and <= 240) _tempo = s.Tempo;
            _clock.Set(s?.IsPlaying == true, s?.SongTime, s?.Tempo ?? 0, s is { LoopEnabled: true } ? (s.LoopStart, s.LoopLength) : null, Stopwatch.GetElapsedTime(t).TotalSeconds / 2);
        }
        finally { _asking = false; }
        Mood();
    }

    private void FromPlayer() => _clock.Set(true, _vm.Audio.Beat, _vm.Audio.BeatTempo, slack: 0.25);

    private static bool Still => !SystemParameters.ClientAreaAnimation;

    private void Mood()
    {
        var pose = MonoMood.Decide(_vm.IsBusy, _wave.IsEnabled, _bubble.IsTyping, _clock.Playing, _clock.HasBeat);
        if (_hover && (pose == MonoPose.Idle || pose == MonoPose.Listening && !_bubble.IsTyping)) pose = MonoPose.Dance;
        if (pose != Pose) (Pose, _since) = (pose, Stopwatch.GetTimestamp());
        // Bu zamanlayıcı yalnız dans içindir; oturan kedinin kendi saati MonoSprite'tadır ve gizlenince durur.
        var move = IsVisible && pose == MonoPose.Dance && !Still;
        if (move != _frames.IsEnabled) { if (move) _frames.Start(); else _frames.Stop(); }
        Draw();
    }

    private void Frame()
    {
        if (_hover && !_dragging && !Over()) { _hover = false; Mood(); return; }
        if (_vm.Audio.IsPlaying) FromPlayer();
        Draw();
    }

    private void Draw() => _mono.ShowPose(Pose, Pose != MonoPose.Dance ? 0 : _clock.HasBeat ? _clock.Now() : Stopwatch.GetElapsedTime(_since).TotalMinutes * _tempo, Still);

    // ---- Windows ----

    private static void Put(nint h, PixelRect r) => SetWindowPos(h, 0, r.Left, r.Top, 0, 0, 0x15);
    private PixelRect AreaOf(PixelRect r) => Area ?? Info(MonitorFromRect(ref r, 2));
    private PixelRect WorkArea(nint h) => Area ?? Info(MonitorFromWindow(h, 2));
    private static PixelRect Info(nint monitor) { var i = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; GetMonitorInfo(monitor, ref i); return i.Work; }

    [StructLayout(LayoutKind.Sequential)] private struct Dot { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public PixelRect Monitor, Work; public int Flags; }
    [DllImport("user32")] private static extern bool GetCursorPos(out Dot p);
    [DllImport("user32")] private static extern bool GetWindowRect(nint h, out PixelRect r);
    [DllImport("user32")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int t, uint flags);
    [DllImport("user32")] private static extern nint MonitorFromRect(ref PixelRect r, uint flags);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint m, ref MonitorInfo i);
    [DllImport("user32")] private static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] private static extern uint GetDoubleClickTime();
    [DllImport("user32")] private static extern nint GetWindowLongPtr(nint h, int i);
    [DllImport("user32")] private static extern nint SetWindowLongPtr(nint h, int i, nint v);
}
