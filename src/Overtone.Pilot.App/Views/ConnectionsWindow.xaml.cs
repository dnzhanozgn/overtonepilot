using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Overtone.Pilot.App.ViewModels;

namespace Overtone.Pilot.App.Views;

public partial class ConnectionsWindow : Window
{
    private readonly ConnectionsViewModel _vm;
    public ConnectionsWindow(ConnectionsViewModel vm) { _vm = vm; DataContext = vm; InitializeComponent(); }
    private void OnSaveKey(object sender, RoutedEventArgs e) => Save((PasswordBox)((Button)sender).Tag);
    private void OnKeyDown(object sender, KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Save((PasswordBox)sender); } }
    private static void Save(PasswordBox box) { if (((LinkRow)box.DataContext).Save(box.Password)) box.Clear(); }
    protected override void OnContentRendered(EventArgs e) { base.OnContentRendered(e); _ = _vm.CheckSunoAsync(); }
    protected override void OnClosed(EventArgs e) { _vm.Dispose(); base.OnClosed(e); }
    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); MainWindow.PaintCaption(this); }
}
