using System.Runtime.CompilerServices;

namespace Overtone.Pilot.Tests;

/// <summary>Uygulama sınıfına dokunan testler kullanıcının gerçek veri klasörüne yazmasın.</summary>
internal static class TestData
{
    [ModuleInitializer]
    internal static void Use() => Environment.SetEnvironmentVariable("OVERTONE_PILOT_DATA", Path.Combine(Path.GetTempPath(), "overtone-test-veri"));
}
