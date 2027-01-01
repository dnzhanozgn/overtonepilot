using System.Windows;
using System.Windows.Media;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

public sealed class ThemeTests(ITestOutputHelper output)
{
    [Fact]
    public void Temada_mavi_firca_kalmaz()
    {
        var blue = new List<string>();
        Sta.Run(() =>
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var fluent = (ResourceDictionary)Application.LoadComponent(new Uri("/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml", UriKind.Relative));
            var ours = (ResourceDictionary)Application.LoadComponent(new Uri("/OvertonePilot;component/Themes/Dark.xaml", UriKind.Relative));
            foreach (var key in fluent.Keys.Cast<object>().Concat(ours.Keys.Cast<object>()).Distinct())
            {
                object? v;
                try { v = ours.Contains(key) ? ours[key] : fluent[key]; } catch (Exception) { continue; }
                if (v is SolidColorBrush b && IsBlue(b.Color)) blue.Add($"{key} {b.Color}");
                if (v is Color c && IsBlue(c)) blue.Add($"{key} {c}");
            }
        });
        foreach (var x in blue.Order()) output.WriteLine(x);
        Assert.Empty(blue);
    }

    private static bool IsBlue(Color c) => c.A > 0 && c.B > c.R + 24 && c.G >= c.R && c.B > c.G;
}

/// <summary>WPF testleri için tek arayüz iş parçacığı; Application süreçte bir tane olabildiğinden paylaşılır.</summary>
internal static class Sta
{
    private static readonly Lazy<System.Windows.Threading.Dispatcher> Ui = new(() =>
    {
        var ready = new TaskCompletionSource<System.Windows.Threading.Dispatcher>();
        var t = new Thread(() => { ready.SetResult(System.Windows.Threading.Dispatcher.CurrentDispatcher); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    });

    public static void Run(Action a) => Ui.Value.Invoke(a);
    public static Task RunAsync(Func<Task> a) => Ui.Value.InvokeAsync(a).Task.Unwrap();

    /// <summary>App.xaml'daki kaynaklar, uygulamanın açılış koduna girmeden.</summary>
    public static void UseAppResources()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.Contains("Vis")) return;
        foreach (var x in new[] { "/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml", "/OvertonePilot;component/Themes/Dark.xaml" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,," + x) });
        app.Resources["Vis"] = new App.Services.Vis();
        app.Resources["Hid"] = new App.Services.Vis { Invert = true };
    }
}
