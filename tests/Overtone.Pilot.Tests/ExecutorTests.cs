using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.Tests;

[Trait("Kategori", "Adaptor")]
public sealed class ExecutorTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeLive _live = new();
    private readonly LiveGateway _g;
    private readonly LockBook _locks = new();
    private readonly StopGate _stop = new();
    private readonly Journal _journal;
    private readonly PlanExecutor _x;

    public ExecutorTests()
    {
        _g = new(_live);
        _journal = new(_dir.File("journal.jsonl"));
        _x = new(_g, _g, _journal, _locks, _stop) { ProbeDelay = TimeSpan.Zero };
    }

    public void Dispose() => _dir.Dispose();

    private static DraftStep Pan(int id, double v) => new("track_pan", $"s1:{id}", v, null);
    private static DraftStep Volume(int id, double v) => new("track_volume", $"s1:{id}", v, null);
    private static DraftStep Device(int id, int p, string name, double? v, string? d = null) => new("device_parameter", $"s1:{id}", v, d, null, 0, p, name);

    private async Task<(Proposal P, PlanContext C)> Plan(params DraftStep[] steps)
    {
        var features = FeatureTable.Evaluate(_live, await _g.GetSessionAsync(default));
        var (p, c) = await new PlanBuilder(_g, _locks).BuildAsync(new("Deneme", "hedef", "loop", "dayanak", "user_heard", "etki", "risk", "doğrulama", null, steps, []), true, features, default);
        return (p, c!);
    }

    private async Task<ExecutionReport> Apply((Proposal P, PlanContext C) plan, bool ack = false)
    {
        Assert.True(plan.P.CanApply, string.Join("; ", plan.P.Issues));
        return await _x.ApplyAsync(plan.P.Title, plan.C, plan.P.Steps, ack, null, default);
    }

    // Şartnamedeki sıra: önce tek kanalın pan'i, sonra seviye, sonra cihaz parametresi. Her biri eski değerine döner.
    [Fact]
    public async Task Pan_seviye_ve_cihaz_yazilir_dogrulanir_geri_yuklenir()
    {
        foreach (var (step, read) in new (DraftStep, Func<double>)[]
        {
            (Pan(1, -0.25), () => _live.Tracks[0].Pan),
            (Volume(2, 0.65), () => _live.Tracks[1].Volume),
            (Device(1, 1, "1 Gain A", -2.5), () => _live.Tracks[0].Devices[0].Parameters[1].Value),
        })
        {
            var old = read();
            var report = await Apply(await Plan(step));
            Assert.True(report.Completed);
            Assert.Equal(step.NewValue!.Value, read());
            Assert.Equal(read(), report.Results[0].ReadBack);
            var undo = await _x.UndoAsync([report.Results[0].Step.Id], default);
            Assert.True(undo[0].Restored, undo[0].Message);
            Assert.Equal(old, read());
            Assert.Equal(JournalStatus.Undone, _journal.Entries.Last().Status);
        }
        Assert.All(_live.Writes.Where(w => w.Tool == "set_track_settings"), w => Assert.StartsWith("s1:", (string)w.Args["expected_track_id"]!));
    }

    [Fact]
    public async Task Gorunen_birimle_yazilan_cihaz_degeri_okunup_dogrulanir()
    {
        var r = await Apply(await Plan(Device(1, 2, "1 Frequency A", null, "2.5 kHz")));
        Assert.True(r.Completed);
        Assert.Equal("2.50 kHz", r.Results[0].ReadBackDisplay);
        Assert.Equal(2500, _live.Tracks[0].Devices[0].Parameters[2].Value);
        await _x.UndoAsync([r.Results[0].Step.Id], default);
        Assert.Equal(80, _live.Tracks[0].Devices[0].Parameters[2].Value);
    }

    [Fact]
    public async Task Eski_deger_yuvarlanmadan_ve_yazmadan_once_gunluge_iner()
    {
        var file = "";
        _live.Before = (t, _) => { if (t == "set_track_settings") file = File.ReadAllText(_dir.File("journal.jsonl")); };
        await Apply(await Plan(Volume(1, 0.5)));
        Assert.Contains("0.7123456789", file);
        Assert.Contains("Pending", file);
    }

    [Fact]
    public async Task Yarim_kalan_yazma_yeniden_acilista_belirsiz_gorunur()
    {
        _live.OnWrite = (_, _) => new(true, () => new OperationCanceledException());
        var plan = await Plan(Pan(1, 0.3));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Apply(plan));
        var again = new Journal(_dir.File("journal.jsonl"));
        Assert.Equal(JournalStatus.Unknown, Assert.Single(again.Entries).Status);
        Assert.False(again.Entries[0].CanUndo);
    }

    [Fact]
    public async Task Yinelenen_ad_sira_ve_cihazla_ayrisir_ve_dogru_kanala_yazilir()
    {
        var plan = await Plan(Pan(4, 0.4));
        Assert.Contains("4", plan.P.Steps[0].Target.TrackName);
        Assert.Contains("Chorus", plan.P.Steps[0].Target.TrackName);
        Assert.True((await Apply(plan)).Completed);
        Assert.Equal((0, 0.4), (_live.Tracks[2].Pan, _live.Tracks[3].Pan));
    }

    [Fact]
    public async Task Kilitli_hedef_oneriye_giremez()
    {
        _locks.Set("s1:3", true);
        var (p, _) = await Plan(Pan(3, 0.1));
        Assert.False(p.CanApply);
        Assert.Empty(p.Steps);
        Assert.Single(p.Issues);
    }

    [Fact]
    public async Task Onaydan_sonra_kilitlenen_kanala_yazilmaz()
    {
        var plan = await Plan(Pan(1, 0.1));
        _locks.Set("s1:1", true);
        Assert.Equal(StepOutcome.Blocked, (await Apply(plan)).Results[0].Outcome);
        Assert.Empty(_live.Writes);
    }

    [Fact]
    public async Task Onaydan_sonra_sira_deger_set_veya_ad_degisirse_durur()
    {
        foreach (var change in new Action[]
        {
            () => _live.Tracks.Reverse(), () => _live.Tracks[0].Pan += 0.05, () => _live.Scope = "s2", () => _live.Path = @"C:\Muzik\baska.als", () => _live.Tracks[0].Name = "Kick 2",
            () => _live.Tracks.RemoveAt(4), () => _live.Tracks[0].Frozen = true,
        })
        {
            var fresh = new FakeLive();
            (_live.Tracks, _live.Scope, _live.Path) = (fresh.Tracks, fresh.Scope, fresh.Path);
            var plan = await Plan(Pan(1, 0.1));
            change();
            var r = await Apply(plan);
            Assert.Equal(StepOutcome.Stale, r.Results[0].Outcome);
            Assert.True(r.NeedsReplan);
        }
        Assert.Empty(_live.Writes);
        Assert.Empty(_journal.Entries);
    }

    [Fact]
    public async Task Okuma_ile_yazma_arasinda_tasinan_kanali_kimlik_korur()
    {
        var plan = await Plan(Pan(1, 0.1));
        _live.Before = (t, _) => { if (t == "set_track_settings") _live.Tracks.Reverse(); };
        var r = await Apply(plan);
        Assert.Equal(StepOutcome.Stale, r.Results[0].Outcome);
        Assert.All(_live.Tracks, t => Assert.Equal(0, t.Pan));
        Assert.Equal(JournalStatus.NotApplied, _journal.Entries[0].Status);
    }

    [Fact]
    public async Task Kismi_hatada_kalanlar_calismaz_ve_yalniz_yazilan_geri_alinir()
    {
        _live.OnWrite = (_, a) => a["pan"] is not null ? new(false, () => null, new("AbletonCommandError", "reddedildi", MayHaveApplied: false)) : null;
        var plan = await Plan(Volume(1, 0.5), Pan(2, 0.2), Volume(5, 0.4));
        var r = await Apply(plan);
        Assert.Equal([StepOutcome.Verified, StepOutcome.NotApplied, StepOutcome.NotRun], r.Results.Select(x => x.Outcome));
        Assert.Equal(2, r.Remaining.Count());
        Assert.Equal(0.7123456789, _live.Tracks[4].Volume);
        var undo = await _x.UndoAsync(r.Results.Select(x => x.Step.Id), default);
        Assert.Equal(1, undo.Count(u => u.Restored));
        Assert.Equal(0.7123456789, _live.Tracks[0].Volume);
    }

    [Fact]
    public async Task Zaman_asiminda_uygulanmissa_ikinci_kez_yazilmaz()
    {
        _live.OnWrite = (_, _) => new(true, () => new McpTimeoutException("süre doldu"));
        var r = await Apply(await Plan(Pan(1, 0.2), Pan(2, 0.2)));
        Assert.Equal([StepOutcome.VerifiedAfterUncertainty, StepOutcome.NotRun], r.Results.Select(x => x.Outcome));
        Assert.Single(_live.Writes);
        Assert.Equal(0.2, r.Results[0].ReadBack);
    }

    [Theory]
    [InlineData("queued", StepOutcome.Unknown)]
    [InlineData("running", StepOutcome.Unknown)]
    [InlineData("unknown_or_expired", StepOutcome.Unknown)]
    [InlineData("cancelled_before_start", StepOutcome.NotApplied)]
    [InlineData("failed", StepOutcome.NotApplied)]
    public async Task Zaman_asiminda_makbuz_okunur(string receipt, StepOutcome expected)
    {
        _live.Receipts["op1"] = receipt;
        _live.OnWrite = (_, _) => new(false, () => null, new("AbletonTimeoutError", "süre doldu", "op1", true));
        var r = await Apply(await Plan(Pan(1, 0.2)));
        Assert.Equal(expected, r.Results[0].Outcome);
        Assert.Contains(_live.Calls, c => (string?)c.Args["operation_id"] == "op1");
        Assert.Single(_live.Writes);
    }

    [Fact]
    public async Task Baglanti_koparsa_sonuc_belirsiz_kalir()
    {
        _live.OnWrite = (_, _) => { _live.Reachable = false; return new(false, () => new McpDisconnectedException("koptu")); };
        var r = await Apply(await Plan(Pan(1, 0.2)));
        Assert.Equal(StepOutcome.Unknown, r.Results[0].Outcome);
        Assert.Equal(JournalStatus.Unknown, _journal.Entries[0].Status);
    }

    [Fact]
    public async Task Secici_geri_alma_sonradan_degisene_dokunmaz()
    {
        var r = await Apply(await Plan(Pan(1, 0.2), Pan(2, 0.3)));
        _live.Tracks[0].Pan = 0.9;
        _live.Tracks[2].Volume = 0.11;
        var undo = await _x.UndoAsync(r.Results.Select(x => x.Step.Id), default);
        Assert.Equal([true, false], undo.Select(u => u.Restored));
        Assert.Equal((0.9, 0, 0.11), (_live.Tracks[0].Pan, _live.Tracks[1].Pan, _live.Tracks[2].Volume));
    }

    [Fact]
    public async Task Geri_al_tasinan_kanali_kimligiyle_bulur_baska_sette_calismaz()
    {
        var r = await Apply(await Plan(Pan(1, 0.2)));
        var kick = _live.Tracks[0];
        _live.Tracks.Reverse();
        _live.Path = @"C:\Muzik\farkli-kaydet.als";
        Assert.True((await _x.UndoAsync([r.Results[0].Step.Id], default))[0].Restored);
        Assert.Equal(0, kick.Pan);

        var second = await Apply(await Plan(Pan(1, 0.2)));
        _live.Scope = "s2";
        Assert.False((await _x.UndoAsync([second.Results[0].Step.Id], default))[0].Restored);
        Assert.Equal(0.2, kick.Pan);
    }

    [Fact]
    public async Task Koru_secilince_geri_alma_kapanir()
    {
        var r = await Apply(await Plan(Pan(1, 0.2)));
        _x.Keep([r.Results[0].Step.Id]);
        Assert.False((await _x.UndoAsync([r.Results[0].Step.Id], default))[0].Restored);
        Assert.Equal(0.2, _live.Tracks[0].Pan);
    }

    [Fact]
    public async Task Durdur_sonraki_yazmayi_engeller()
    {
        var plan = await Plan(Pan(1, 0.2), Pan(2, 0.2));
        _live.OnWrite = (_, _) => { _stop.Stop(); return null; };
        var r = await Apply(plan);
        Assert.Equal([StepOutcome.Verified, StepOutcome.Stopped], r.Results.Select(x => x.Outcome));
        Assert.Single(_live.Writes);
    }

    [Fact]
    public async Task Okunamayan_mikser_otomasyonu_onay_ister_otomasyonlu_parametre_reddedilir()
    {
        _live.SavedLanes = null;
        var plan = await Plan(Pan(1, 0.2));
        Assert.Equal(AutomationEvidence.Unverifiable, plan.P.Steps[0].Automation);
        Assert.Equal(StepOutcome.Blocked, (await Apply(plan)).Results[0].Outcome);
        Assert.Empty(_live.Writes);
        Assert.True((await Apply(plan, ack: true)).Completed);

        _live.Tracks[0].Devices[0].Parameters[1].Automation = 1;
        Assert.False((await Plan(Device(1, 1, "1 Gain A", -1))).P.CanApply);
    }

    [Fact]
    public async Task Aralik_disi_dB_ve_bilinmeyen_hedefler_reddedilir()
    {
        DraftStep[] bad =
        [
            Pan(1, 1.5), Volume(1, double.NaN), new("track_volume", "s1:1", null, "-3 dB"), new("track_volume", "s1:1", 0.5, "-3 dB"), new("create_track", "s1:1", 1, null), Pan(99, 0.1),
            Device(1, 1, "Başka ad", 1), Device(1, 1, "1 Gain A", 40), Device(1, 1, "1 Gain A", null, "40 dB"), Device(1, 1, "1 Gain A", null, "2 kHz"), new("device_parameter", "s1:1", 1, null, null, 7, 0, "x"),
            Pan(1, 0), new("track_mute", "s1:1", 0.5, null),
        ];
        foreach (var s in bad) Assert.False((await Plan(s)).P.CanApply, s.ToString());
        Assert.False((await Plan(Pan(1, 0.1), Pan(1, 0.2))).P.CanApply);
        Assert.Empty(_live.Writes);
    }
}
