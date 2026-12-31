using System.Windows;
using Overtone.Pilot.App.ViewModels;

namespace Overtone.Pilot.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    public SettingsWindow(SettingsViewModel vm) { _vm = vm; DataContext = vm; InitializeComponent(); }
    private void OnSaveKey(object sender, RoutedEventArgs e) { if (_vm.SaveKey(Key.Password)) Key.Clear(); }
    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); MainWindow.PaintCaption(this); }
}
