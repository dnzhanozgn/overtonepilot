using System.IO;
using System.Runtime.InteropServices;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;
using Overtone.Pilot.Core.Suno;

namespace Overtone.Pilot.App.ViewModels;

/// <summary>Suno'dan ses: öner, üret, dinlet, projeye koy. Her adımı kullanıcı düğmeyle başlatır.</summary>
public sealed partial class MainViewModel
{
    private void OfferSound(SoundDraft draft)
    {
        foreach (var old in Chat.OfType<SoundItem>().Where(x => x.IsOpen)) old.IsOpen = false;
        var card = new SoundItem(this, draft, _s.Connection.Session);
        Add(card);
        _ = PriceAsync(card);
    }

    private async Task PriceAsync(SoundItem card)
    {
        try { if (await _s.Sounds.PriceAsync(_life.Token) is { } p) card.Price = L.F("sound.cost", p); }
        catch (Exception e) when (e is OperationCanceledException or SunoException) { }
    }

    /// <summary>Hesabın planı yetmiyorsa iş yarıda kalmaz: Pilot aynı parçayı MIDI planı olarak hazırlar, kullanıcı yine onaylar.</summary>
    public async Task MakeSoundAsync(SoundItem card)
    {
        var could = CanUseSuno;
        await GenerateAsync(card);
        if (!could || CanUseSuno) return;
        card.IsOpen = false;
        if (HasModel) await AskModelAsync(L.F("ui.midiAsk", card.Title), true);
    }

    private Task GenerateAsync(SoundItem card) => RunAsync(L.T("sound.making"), async ct =>
    {
        if (!card.IsOpen) return;
        card.Message = "";
        Think(L.T("sound.making"));
        try
        {
            if (card.Ids.Count == 0) card.Ids = await _s.Sounds.CreateAsync(card.Draft, card.Tempo, ct);
            // Kredi artık harcandı: yarıda kalırsa düğme yeniden üretmez, aynı seslere bakar.
            card.MakeText = L.T("sound.resume");
            card.Price = "";
            var ready = await _s.Sounds.WaitAsync(card.Ids, ct);
            card.Takes.Clear();
            foreach (var (id, page) in ready) card.Takes.Add(new(card, card.Takes.Count + 1, id, page) { File = await _s.Sounds.FetchAsync(id, card.Title, false, ct) });
            card.IsOpen = false;
            card.Message = L.T(card.Takes.Any(t => t.File!.NeedsCredit) ? "sound.readyCredit" : "sound.ready");
        }
        catch (SunoException e)
        {
            card.Message = e.Message;
            if (e.Data["code"] is "plan_required" or "feature_not_on_plan" or "trial_restricted") SunoPlan(true);
            _s.Log.Write("sound: " + e.Data["code"]);
        }
        finally { StopThinking(); }
    });

    public void PlaySound(SoundTake take)
    {
        if (take.File?.Path is not { } path) { if (take.Page is { } page) _s.Dialogs.OpenBrowser(page); return; }
        var stop = take.IsPlaying && Audio.IsPlaying;
        SilenceTakes();
        if (stop) { Audio.StopPlayback(); return; }
        Audio.Selected = Audio.Items.FirstOrDefault(i => i.Path == path) ?? Audio.Add(new(path, AudioRole.File, take.Name));
        Audio.PlaySelectedCommand.Execute(null);
        take.IsPlaying = Audio.IsPlaying;
    }

    private void SilenceTakes() { foreach (var t in Chat.OfType<SoundItem>().SelectMany(c => c.Takes)) t.IsPlaying = false; }

    /// <summary>Düğme hem indirmenin hem yerleştirmenin onayıdır. Yerleştirme sıradan bir plan kartı olarak görünür ve oradan geri alınır.</summary>
    public async Task PlaceSoundAsync(SoundItem card, SoundTake take)
    {
        ProposalItem? plan = null;
        await RunAsync(L.T("ui.applying"), async ct =>
        {
            card.Message = "";
            Audio.StopPlayback();
            SilenceTakes();
            if (!await _s.Connection.RefreshAsync(ct) || _s.Connection is not { Session: { } s, Gateway: { } g }) { card.Message = L.T("feature.noLive"); return; }
            try
            {
                if (take.File is not { Path: not null }) take.File = await _s.Sounds.FetchAsync(take.Id, card.Title, true, ct);
                if (take.File.Path is not { } path) { card.Message = L.T("suno.noSound"); return; }
                var d = card.Draft;
                var ready = await Task.Run(() => SoundFit.Prepare(path, d.Loop, d.Beat, d.AtEnd, d.Until, s.Tempo, s.BeatsPerBar), ct);
                if (d is { Loop: true, Until: not null } && !ready.Looped) card.Message = L.T("sound.loopOff");
                ShowProposals([await _assistant.PlaceAsync(g, _s.Connection.Features, card.Title, ready, IsPlanMode, ct)], []);
                plan = Chat.OfType<ProposalItem>().Last();
            }
            catch (SunoException e) { card.Message = e.Message; }
            catch (Exception e) when (e is InvalidDataException or FormatException or COMException or UnauthorizedAccessException) { card.Message = L.T("suno.noSound"); _s.Log.Write("sound: " + e.GetType().Name); }
        });
        if (plan is not null) await ApplyAsync(plan);
    }
}
