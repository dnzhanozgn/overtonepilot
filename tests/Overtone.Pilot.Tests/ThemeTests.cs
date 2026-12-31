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
            _ = Application.Current ?? new Application();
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

internal static class Sta
{
    public static void Run(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
    }
}
