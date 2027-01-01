using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.ViewModels;

namespace Overtone.Pilot.App.Views;

/// <summary>Kedinin yanındaki balon: son yanıt ve tek satır mesaj. Taslak, sohbet ve komutlar ana pencereyle aynıdır.</summary>
public partial class MonoBubble : Window
{
    private readonly MainViewModel _vm;
    private readonly Action _expand;
    private nint _before;

    public MonoBubble(MainViewModel vm, Action expand)
    {
        (_vm, _expand) = (vm, expand);
        DataContext = vm;
        InitializeComponent();
        Input.IsKeyboardFocusedChanged += (_, _) => Typing?.Invoke();
        Motion.SetSmooth(Scroll, true);
    }

    public event Action? Typing;
    public bool IsTyping => IsVisible && Input.IsKeyboardFocused;
    internal bool MayClose { get; set; }

    /// <summary>Kullanıcı kediye tıkladı; yazmaya hazır açılır. Önceki pencere kapanınca odağını geri alır.</summary>
    public void Open(bool focus)
    {
        _before = GetForegroundWindow();
        Opacity = 0;
        ShowActivated = focus;
        Show();
        if (focus) { Activate(); Input.Focus(); }
        Input.CaretIndex = Input.Text.Length;
        Scroll.ScrollToHome();
        Motion.Fade(this, 1, 160);
    }

    /// <summary>Balonu kapatır, odağı açılmadan önceki pencereye (genelde Live) verir.</summary>
    public void Leave()
    {
        var mine = IsActive;
        Hide();
        if (mine && _before != 0) SetForegroundWindow(_before);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Leave(); }
        else if (e.Key == Key.Enter && Input.IsKeyboardFocused) { e.Handled = true; if (_vm.SendCommand.CanExecute(null)) _vm.SendCommand.Execute(null); }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Leave();
    private void OnExpand(object sender, RoutedEventArgs e) => _expand();
    protected override void OnClosing(CancelEventArgs e) { if (!MayClose) { e.Cancel = true; Leave(); } base.OnClosing(e); }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        SetWindowLongPtr(h, -20, GetWindowLongPtr(h, -20) | 0x80);
    }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] private static extern nint GetWindowLongPtr(nint h, int i);
    [DllImport("user32")] private static extern nint SetWindowLongPtr(nint h, int i, nint v);
}
