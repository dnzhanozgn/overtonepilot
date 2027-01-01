using System.Runtime.CompilerServices;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.Tests;

/// <summary>Beklenen metinler Türkçe yazıldı; arayüzün varsayılanı İngilizce olduğu için dil burada seçilir.</summary>
internal static class TestLanguage
{
    [ModuleInitializer]
    internal static void Turkish() => L.Use("tr");
}
