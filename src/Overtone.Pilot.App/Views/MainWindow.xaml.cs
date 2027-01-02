using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.App.Views;

public partial class MainWindow : Window
{
    private const double CompactWidth = 820;
    private readonly MainViewModel _vm;
    private readonly PilotSettings _settings;
    private bool _closing;
    private readonly Greeting _greeting = new() { Visibility = Visibility.Collapsed };
    private MonoWindow? _mono;
    internal MonoWindow? Mono => _mono;
    private WindowState _shownAs;

    public MainWindow(MainViewModel vm, PilotSettings settings)
    {
        (_vm, _settings) = (vm, settings);
        DataContext = vm;
        InitializeComponent();
        (Width, Height) = (Math.Max(MinWidth, settings.WindowWidth), Math.Max(MinHeight, settings.WindowHeight));
        LoadBrand();
        vm.PropertyChanged += OnChanged;
        vm.Audio.PropertyChanged += OnChanged;
        vm.Chat.CollectionChanged += (_, e) =>
        {
            foreach (var t in e.NewItems?.OfType<TextItem>() ?? []) t.PropertyChanged += (_, _) => Motion.KeepEnd(ChatScroll);
            Motion.KeepEnd(ChatScroll, e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset || e.NewItems is not null && e.NewItems.OfType<TextItem>().Any(t => t.Kind == TextKind.User));
        };
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => { if (vm.Audio.IsPlaying) vm.Audio.Tick(); }, Dispatcher);
        timer.Start();
        Closing += OnClosing;
        Activated += (_, _) => vm.Prepare();
        // Sohbet camın altından akar; son öğe camın üstünde durur.
        Dock.SizeChanged += (_, e) => { (ChatItems.Margin, Welcome.Margin) = (new(24, 24, 24, e.NewSize.Height + 12), new(24, 24, 24, e.NewSize.Height)); Motion.KeepEnd(ChatScroll); };
        Grid.SetRowSpan(_greeting, 3);
        Root.Children.Add(_greeting);
        // Tuş, karşılamayı geçer ve yazılmaya devam eder.
        PreviewKeyDown += (_, _) => _greeting.Skip();
        Loaded += (_, _) => { Input.Focus(); Greet(); };
        Refresh();
    }

    private void LoadBrand()
    {
        var missing = new List<string>();
        BitmapImage? Load(string file)
        {
            try
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.UriSource = new Uri("pack://application:,,,/OvertonePilot;component/assets/" + file);
                b.CacheOption = BitmapCacheOption.OnLoad;
                if (file.EndsWith(".png")) b.DecodePixelHeight = 120;
                b.EndInit();
                return b;
            }
            catch (IOException) { missing.Add(file); return null; }
        }
        Logo.Source = Load("Overtone-Icon.png");
        if (Load("Overtone-Pilot.ico") is { } icon) Icon = icon;
        if (missing.Count > 0) _vm.AssetNotice = L.F("ui.assetMissing", string.Join(", ", missing));
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.Start) or nameof(MainViewModel.ManualKind) or nameof(AudioViewModel.IsPlaying) or nameof(AudioViewModel.PlaysB) or nameof(MainViewModel.LeftOpen) or nameof(MainViewModel.RightOpen)) { Refresh(); Arrange(); }
        if (e.PropertyName is nameof(MainViewModel.IsBusy) or nameof(AudioViewModel.IsMeasuring)) { ShowWork(_vm.IsBusy || _vm.Audio.IsMeasuring); Motion.KeepEnd(ChatScroll); }
        if (e.PropertyName is nameof(MainViewModel.Section)) SectionBtn.IsChecked = false;
    }

    private void Refresh()
    {
        PlayIcon.Text = _vm.Audio.IsPlaying ? "\uE769" : "\uE768";
        PlayBtn.ToolTip = L.T(_vm.Audio.IsPlaying ? "ui.pause" : "ui.play");
        System.Windows.Automation.AutomationProperties.SetName(PlayBtn, (string)PlayBtn.ToolTip);
        SegA.IsChecked = !_vm.Audio.PlaysB;
        SegB.IsChecked = _vm.Audio.PlaysB;
        SecondWav.Visibility = _vm.Start == StartAction.OpenWav ? Visibility.Collapsed : Visibility.Visible;
        SecondConnect.Visibility = _vm.Start == StartAction.OpenWav ? Visibility.Visible : Visibility.Collapsed;
        DevicePick.Visibility = _vm.ManualKind == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Arrange();

    private readonly HashSet<FrameworkElement> _shown = [];

    // Geniş pencerede sohbet panelin yanına çekilir, darda panel cam olarak sohbetin üstünde kalır.
    private void Arrange()
    {
        var compact = _vm.IsCompact = ActualWidth < CompactWidth;
        if (compact && _vm.LeftOpen && _vm.RightOpen) { _vm.LeftOpen = false; return; }
        NewChatText.Visibility = ActualWidth < 640 ? Visibility.Collapsed : Visibility.Visible;
        LeftPanel.Width = compact ? Math.Clamp(ActualWidth - 48, 0, 320) : 270;
        RightPanel.Width = compact ? Math.Clamp(ActualWidth - 48, 0, 340) : 346;
        ShowPanel(LeftPanel, _vm.LeftOpen, -28);
        ShowPanel(RightPanel, _vm.RightOpen, 28);
        var room = compact ? new Thickness() : new Thickness(_vm.LeftOpen ? 282 : 0, 0, _vm.RightOpen ? 358 : 0, 0);
        Brand.Visibility = ActualWidth < 560 ? Visibility.Collapsed : Visibility.Visible;
        if (room == _room) return;
        _room = room;
        Motion.Margin(Stage, room, 340);
        Motion.Margin(Dock, room, 340);
    }

    private Thickness _room;

    private void ShowPanel(FrameworkElement p, bool on, double from)
    {
        if (on == _shown.Contains(p)) return;
        var move = (TranslateTransform)p.RenderTransform;
        if (on)
        {
            _shown.Add(p);
            if (p.Visibility != Visibility.Visible) p.Opacity = 0;
            p.Visibility = Visibility.Visible;
            Motion.Slide(move, from, 0, 340);
            Motion.Fade(p, 1, 260);
        }
        else
        {
            _shown.Remove(p);
            Motion.Slide(move, 0, from, 260);
            Motion.Fade(p, 0, 200, () => { if (!_shown.Contains(p)) p.Visibility = Visibility.Collapsed; });
        }
    }

    /// <summary>Bağlantı arkada kurulurken selamlar geçer, sonra ana ekran yumuşakça gelir.</summary>
    private void Greet()
    {
        if (!Motion.Enabled) return;
        _greeting.Visibility = Visibility.Visible;
        _greeting.UpdateLayout();
        TopLine.Opacity = 0;
        _ = _greeting.PlayAsync(L.Language, () => { TopLine.Opacity = 1; Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Glow.Opacity, TimeSpan.FromMilliseconds(1500)) { EasingFunction = Motion.Out, FillBehavior = FillBehavior.Stop }); });
    }

    // Süren işlem: çizgiden ışık geçer, cam logo geçişiyle çevrelenir. Yalnız iş sürerken döner.
    private void ShowWork(bool on)
    {
        Motion.Fade(Active, on ? 1 : 0, on ? 300 : 600);
        Motion.Fade(Sweep, on ? 1 : 0, on ? 200 : 400, on ? null : () => SweepMove.BeginAnimation(TranslateTransform.XProperty, null));
        if (!on || !Motion.Enabled) return;
        SweepMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-Sweep.Width, ActualWidth, TimeSpan.FromMilliseconds(1700)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnStateChanged(object? sender, EventArgs e)
    {
        ShowMono(WindowState == WindowState.Minimized && _vm.IsMonoShown);
        // Ekranda yalnız Mono varken mikrofon açık kalmaz.
        if (WindowState == WindowState.Minimized) { _vm.CancelVoice(); return; }
        _shownAs = WindowState;
        var max = WindowState == WindowState.Maximized;
        // Ekranı kaplayan pencere, boyutlandırma payı kadar ekran dışına taşar.
        Root.Margin = max ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4) : new Thickness();
        MaxBtn.Content = max ? "\uE923" : "\uE922";
        var name = L.T(max ? "ui.restore" : "ui.maximize");
        MaxBtn.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(MaxBtn, name);
    }

    /// <summary>Küçülünce ekranda yalnız Mono kalır. Çizimleri yoksa pencere her zamanki gibi görev çubuğuna iner.</summary>
    private void ShowMono(bool on)
    {
        if (!on) { _mono?.Vanish(); return; }
        try { (_mono ??= new(_vm, _settings, () => { WindowState = _shownAs; Activate(); })).Appear(); }
        catch (Exception x) when (x is IOException or InvalidDataException or NotSupportedException or FileFormatException) { _vm.AssetNotice = L.T("mono.missing"); }
    }

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } m } b) return;
        m.DataContext = _vm;
        m.PlacementTarget = b;
        m.Placement = b == AddBtn ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Bottom;
        m.IsOpen = true;
    }

    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); PaintCaption(this); }

    /// <summary>Başlık çubuğu pencereyle aynı gri olur.</summary>
    internal static void PaintCaption(Window w)
    {
        var grey = 0x191919;
        _ = DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(w).Handle, 35, ref grey, 4);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint h, int attribute, ref int value, int size);

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (_vm.SendCommand.CanExecute(null)) _vm.SendCommand.Execute(null);
    }

    /// <summary>Yeni sohbet yazmaya hazır açılır.</summary>
    private void OnNewChat(object sender, RoutedEventArgs e) => Input.Focus();

    private void OnSectionPicked(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: Section s } list) return;
        _vm.PickSectionCommand.Execute(s);
        list.SelectedItem = null;
        SectionBtn.IsChecked = false;
    }

    private void OnDragOver(object sender, DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    private async void OnDrop(object sender, DragEventArgs e) { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await _vm.DropAsync(files); }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        _closing = true;
        if (WindowState == WindowState.Normal) (_settings.WindowWidth, _settings.WindowHeight) = (ActualWidth, ActualHeight);
        _vm.SaveSettings();
        Hide();
        await _vm.DisposeAsync();
        _mono?.CloseForGood();
        await Dispatcher.BeginInvoke(Close);
    }
}
