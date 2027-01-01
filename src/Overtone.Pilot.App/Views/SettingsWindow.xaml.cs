using System.Windows;
using Overtone.Pilot.App.ViewModels;

namespace Overtone.Pilot.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel vm) { DataContext = vm; InitializeComponent(); }
    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); MainWindow.PaintCaption(this); }
}
