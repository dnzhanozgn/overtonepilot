using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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

    public MainWindow(MainViewModel vm, PilotSettings settings)
    {
        (_vm, _settings) = (vm, settings);
        DataContext = vm;
        InitializeComponent();
        (Width, Height) = (Math.Max(MinWidth, settings.WindowWidth), Math.Max(MinHeight, settings.WindowHeight));
        LoadBrand();
        vm.PropertyChanged += OnChanged;
        vm.Audio.PropertyChanged += OnChanged;
        vm.Chat.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(ChatScroll.ScrollToEnd, DispatcherPriority.Background);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => { if (vm.Audio.IsPlaying) vm.Audio.Tick(); }, Dispatcher);
        timer.Start();
        Closing += OnClosing;
        Loaded += (_, _) => Input.Focus();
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
        if (e.PropertyName is nameof(MainViewModel.Section)) SectionBtn.IsChecked = false;
    }

    private void Refresh()
    {
        PlayBtn.Content = L.T(_vm.Audio.IsPlaying ? "ui.pause" : "ui.play");
        SegA.IsChecked = !_vm.Audio.PlaysB;
        SegB.IsChecked = _vm.Audio.PlaysB;
        SecondWav.Visibility = _vm.Start == StartAction.OpenWav ? Visibility.Collapsed : Visibility.Visible;
        SecondConnect.Visibility = _vm.Start == StartAction.OpenWav ? Visibility.Visible : Visibility.Collapsed;
        DevicePick.Visibility = _vm.ManualKind == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Arrange();

    // Dar görünümde panel sohbetin üstünde açılır, genişte yanına yerleşir.
    private void Arrange()
    {
        var compact = _vm.IsCompact = ActualWidth < CompactWidth;
        if (compact && _vm.LeftOpen && _vm.RightOpen) { _vm.LeftOpen = false; return; }
        LeftCol.Width = new GridLength(!compact && _vm.LeftOpen ? 270 : 0);
        RightCol.Width = new GridLength(!compact && _vm.RightOpen ? 340 : 0);
        Grid.SetColumn(LeftPanel, compact ? 1 : 0);
        Grid.SetColumn(RightPanel, compact ? 1 : 2);
        LeftPanel.Width = RightPanel.Width = compact ? Math.Min(340, Math.Max(280, ActualWidth - 60)) : double.NaN;
        LeftPanel.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        RightPanel.HorizontalAlignment = compact ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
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
        await Dispatcher.BeginInvoke(Close);
    }
}
