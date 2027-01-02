using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Overtone.Pilot.App.Services;
using Overtone.Pilot.App.Views;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Tests;

/// <summary>Dil değiştiren testler. Dil süreç genelinde tek olduğu için diğerleriyle aynı anda çalışmaz.</summary>
[CollectionDefinition("Dil", DisableParallelization = true)]
public sealed class LanguageCollection;

[Collection("Dil")]
[Trait("Kategori", "Adaptor")]
public sealed partial class LanguageTests : IDisposable
{
    public void Dispose() => L.Use("tr");
    public static TheoryData<string> Codes => new(L.Languages.Select(l => l.Code));
    private static string Said(string code, string key) => L.All(code)![key];

    [GeneratedRegex(@"\{\d+(?::[^}]*)?\}")] private static partial Regex Slot();

    [Fact]
    public void Varsayilan_ingilizce_ve_on_bir_dil_var()
    {
        Assert.Equal("en", new PilotSettings().UiLanguage);
        Assert.Equal(["de", "en", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "tr", "zh-CN"], L.Languages.Select(l => l.Code).Order(StringComparer.Ordinal));
        Assert.Equal("en", L.Languages[0].Code);
        Assert.Equal(L.Languages.Count, L.Languages.Select(l => l.Name).Distinct().Count());
        L.Use("yok");
        Assert.Equal("en", L.Language);
    }

    [Theory, MemberData(nameof(Codes))]
    public void Her_dilde_ayni_metinler_ve_ayni_yer_tutucular_var(string code)
    {
        var (mine, tr) = (L.All(code)!, L.All("tr")!);
        Assert.Equal(tr.Keys.Order(StringComparer.Ordinal), mine.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(mine.Where(x => string.IsNullOrWhiteSpace(x.Value)).Select(x => x.Key));
        foreach (var k in tr.Keys)
            Assert.True(Slots(tr[k]).SetEquals(Slots(mine[k])), $"{code} {k}: {mine[k]}");
        Assert.NotNull(CultureInfo.GetCultureInfo(mine["lang.culture"], true));
        Assert.Equal(4, mine["ui.audioFilter"].Split('|').Length);
        static HashSet<string> Slots(string s) => [.. Slot().Matches(s).Select(m => m.Value.Split(':')[0].Trim('{', '}'))];
    }

    [Theory, MemberData(nameof(Codes))]
    public void Komutlar_her_dilde_anlasilir(string code)
    {
        L.Use(code);
        foreach (var x in Said(code, "cmd.stop").Split('|')) Assert.Equal(LocalCommand.Stop, PilotAssistant.Command(x + "."));
        foreach (var x in Said(code, "cmd.undo").Split('|')) Assert.Equal(LocalCommand.Undo, PilotAssistant.Command(x));
        foreach (var x in Said(code, "cmd.apply").Split('|')) { Assert.True(Phrases.Is("cmd.apply", x + "."), x); Assert.Equal(LocalCommand.None, PilotAssistant.Command(x)); }
        foreach (var x in Said(code, "cmd.readOnly").Split('|')) Assert.True(PilotAssistant.ForbidsWriting(x), x);
        // Hazır iletiler: aranje ve miks kullanıcının kendi malzemesiyle çalışır, inceleme sohbet açar.
        for (var i = 1; i <= 3; i++) Assert.True(OwnMaterial.Decide(Said(code, "ui.try" + i)) == true, Said(code, "ui.try" + i));
        Assert.True(OwnMaterial.AsksReview(Said(code, "ui.startInspect")));
        Assert.Equal(LocalCommand.None, PilotAssistant.Command(Said(code, "ui.try1")));
        Assert.False(PilotAssistant.ForbidsWriting(Said(code, "ui.try1")));
        // Kullanıcı arayüzden başka bir dilde de yazabilir.
        Assert.Equal(LocalCommand.Undo, PilotAssistant.Command("geri al"));
        Assert.Equal(LocalCommand.Undo, PilotAssistant.Command("undo"));
    }

    [Fact]
    public Task Dil_degisince_acik_ekran_hemen_cevrilir() => Sta.RunAsync(() =>
    {
        Sta.UseAppResources();
        L.Use("tr");
        var t = new TextBlock();
        t.SetBinding(TextBlock.TextProperty, new Binding("[ui.welcome]") { Source = L.Strings });
        Assert.Equal(Said("tr", "ui.welcome"), t.Text);
        foreach (var code in new[] { "de", "ja", "en" })
        {
            L.Use(code);
            Assert.Equal(Said(code, "ui.welcome"), t.Text);
        }
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Codes))]
    public void Karsilama_once_arayuz_dilinde_selamlar(string code)
    {
        for (var seed = -3; seed < 12; seed++)
        {
            var w = Greeting.Pick(code, seed);
            Assert.Equal(code, w[0].Code);
            Assert.Equal(5, w.Select(x => x.Code).Distinct().Count());
        }
    }
}
