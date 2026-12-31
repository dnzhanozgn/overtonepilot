using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Infrastructure;
using Overtone.Pilot.Core.Live;
using Xunit.Abstractions;

namespace Overtone.Pilot.Tests;

/// <summary>Kurulu sunucu ve açık Live ile salt okunur denetim. Yalnız OVERTONE_LIVE=1 iken çalışır; yazma ve kayıt içermez.</summary>
[Trait("Kategori", "GercekLive")]
public sealed class RealLiveTests(ITestOutputHelper output)
{


    [LiveFact]
    public async Task Kurulu_sunucu_acik_seti_okur()
    {
        var script = LiveInstallation.InspectRemoteScript();
        output.WriteLine($"Remote Script: bulundu={script.Found} sürüm={script.Version} protokol={script.Protocol}");
        Assert.Equal((LiveInstallation.ExpectedVersion, LiveInstallation.ExpectedProtocol), (script.Version, script.Protocol ?? 0));

        await using var c = new LiveConnection(async (p, ct) => await McpProcessHost.StartAsync(p, new PilotLog(null), ct), () => LiveInstallation.FindServer(null), new PilotLog(null));
        Assert.True(await c.RefreshAsync(default), c.Status.ToString());
        output.WriteLine(c.Status.ToString());
        var s = c.Session!;
        var n = c.Snapshot!;
        output.WriteLine($"{s.SetName} {s.Tempo} BPM {s.Numerator}/{s.Denominator} loop {s.LoopStart}+{s.LoopLength} locator {s.Locators.Count}");
        foreach (var t in n.Tracks) output.WriteLine($"{t.Index} {t.Id} {n.DisplayName(t)} {t.Type} arm={t.Armed} session={t.SessionClips} [{string.Join(", ", t.Devices)}]");
        foreach (var f in c.Features) output.WriteLine($"{f.Feature}: {f.Enabled} {f.Reason}");
        Assert.StartsWith("11.", s.LiveVersion);
        Assert.NotEmpty(n.Tracks);
        Assert.False(c.Features.Single(f => f.Feature == Feature.InsertDevice).Enabled);

        var clips = 0;
        foreach (var t in n.Tracks.Take(6))
        {
            var d = await c.Gateway!.GetTrackAsync(t.Index, default);
            var a = await c.Gateway.GetArrangementAsync(t.Index, default);
            clips += a.Count;
            output.WriteLine($"{t.Index} fader={d.Volume:R} pan={d.Pan:R} arrangement={a.Count} kayıtlı otomasyon={(s.FilePath is null ? null : await c.Gateway.GetSavedAutomationLanesAsync(s.FilePath, t.Index, d.Name, default))}");
            if (d.Devices.Count > 0)
            {
                var p = await c.Gateway.GetDeviceParametersAsync(t.Index, 0, null, default);
                output.WriteLine($"   {p.Device}: {p.Parameters.Count} parametre, ilki {p.Parameters[0]}");
            }
        }
        // Açık set boş olabilir; klip sayısı rapora yazılır, koşul değildir.
        output.WriteLine($"Arrangement klibi toplamı: {clips}");
        var plan = await new RecordingService(c.Gateway!).PrepareAsync(Section.FromLoop(s), c.Features, default);
        output.WriteLine("Kayıt engelleri: " + string.Join(" | ", plan.Blockers));
    }
}
