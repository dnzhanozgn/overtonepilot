using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overtone.Pilot.Core.Assistant;
using Overtone.Pilot.Core.Audio;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Localization;

namespace Overtone.Pilot.App.ViewModels;

public enum VoiceState { Off, Opening, Listening, Writing }

// Sesle yazma. Mikrofon yalnız kullanıcı düğmeye basınca açılır; söylenen söz, yazılmış ileti gibi aynı yoldan geçer.
public sealed partial class MainViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsListening), nameof(VoiceText), nameof(TalkText))] private VoiceState _voice;
    /// <summary>Düğmenin çevresindeki halkanın büyüklüğü; sesle birlikte açılıp kapanır.</summary>
    [ObservableProperty] private double _voiceRing = 1;
    private CancellationTokenSource? _voiceFinish, _voiceCancel;
    private ChoiceItem? _voiceCard;

    public bool CanTalk => _s.Microphone is not null && _s.Transcriber is not null;
    public bool IsListening => Voice == VoiceState.Listening;
    public string VoiceText => Voice switch { VoiceState.Listening => L.T("voice.listening"), VoiceState.Writing => L.T("voice.writing"), _ => "" };
    public string TalkText => L.T(IsListening ? "voice.done" : "voice.talk");

    /// <summary>İlk basış dinlemeyi başlatır, ikincisi susmayı beklemeden bitirir.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TalkAsync()
    {
        if (IsListening) { _voiceFinish?.Cancel(); return; }
        if (Voice != VoiceState.Off || _s.Microphone is not { } mic || _s.Transcriber is not { } writer) return;
        if (!_s.Listener.HasKey) { AskOnce(L.T("voice.noKey"), L.T("ui.listenAddKey"), () => { OpenLinks(); return _s.Listener.HasKey ? TalkAsync() : Task.CompletedTask; }); return; }
        if (!_s.Settings.VoiceAllowed) { AskOnce(L.T("voice.consent"), L.T("voice.start"), () => { _s.Settings.VoiceAllowed = true; SaveSettings(); return TalkAsync(); }); return; }

        var (finish, cancel) = (new CancellationTokenSource(), CancellationTokenSource.CreateLinkedTokenSource(_life.Token));
        (_voiceFinish, _voiceCancel) = (finish, cancel);
        string text;
        bool whole;
        Voice = VoiceState.Opening;
        try
        {
            var take = await VoiceCapture.ListenAsync(mic, () => _s.Ui(() => { if (Voice == VoiceState.Opening) Voice = VoiceState.Listening; }), x => _s.Ui(() => VoiceRing = 1 + x * 0.45), finish.Token, cancel.Token);
            if (take.End == VoiceEnd.Muted) { Say(TextKind.Note, L.T("voice.muted")); return; }
            if (take.End == VoiceEnd.Nothing) { Say(TextKind.Note, L.T("voice.nothing")); return; }
            if (take.End == VoiceEnd.Lost) { Say(TextKind.Error, L.T("voice.noMic")); return; }
            Voice = VoiceState.Writing;
            text = (await writer.TranscribeAsync(take.Wav, cancel.Token)).Trim();
            cancel.Token.ThrowIfCancellationRequested();
            if (text.Length == 0) { Say(TextKind.Note, L.T("voice.nothing")); return; }
            whole = take.End == VoiceEnd.Finished;
        }
        catch (OperationCanceledException) { return; }
        catch (MicrophoneException e) { Say(TextKind.Error, L.T("voice.noMic")); _s.Log.Write("voice: " + e.Message); return; }
        catch (ModelException e) { Say(TextKind.Error, e.Message); return; }
        finally
        {
            (_voiceFinish, _voiceCancel) = (null, null);
            finish.Dispose();
            cancel.Dispose();
            Voice = VoiceState.Off;
            VoiceRing = 1;
        }
        await SaidAsync(text, whole);
    }

    /// <summary>Mikrofonu kapatır, söyleneni atar.</summary>
    public bool CancelVoice()
    {
        if (Voice == VoiceState.Off) return false;
        _voiceCancel?.Cancel();
        return true;
    }

    private void AskOnce(string question, string answer, Func<Task> then)
    {
        if (_voiceCard is { IsOpen: true } c && Chat.Contains(c)) return;
        Add(_voiceCard = new ChoiceItem(question, [new(answer, "", then)]));
    }

    private async Task SaidAsync(string text, bool whole)
    {
        // Yarım yazılmış bir ileti varsa ya da süre dolduğu için söz yarıda kaldıysa, gönderme kararı kullanıcınındır.
        if (!whole || Draft.Trim().Length > 0) { Draft = (Draft.TrimEnd() + " " + text).Trim(); return; }
        if (!IsBusy && IsPlanMode && Phrases.Is("cmd.apply", text) && Chat.OfType<ProposalItem>().Where(p => p.ShowApply && p.P.CanApply).ToList() is { Count: > 0 } open)
        {
            Say(TextKind.User, text);
            // Sesle onay yalnız tek ve geri alınabilir bir plan açıkken geçer; kalanını kullanıcı kartı görerek onaylar.
            if (open.Count > 1) Say(TextKind.Note, L.T("voice.several"));
            else if (open[0].PermanentText.Length > 0 || !open[0].ApplyCommand.CanExecute(null)) Say(TextKind.Note, L.T("voice.needsCard"));
            else await open[0].ApplyCommand.ExecuteAsync(null);
            return;
        }
        Draft = text;
        await SendAsync();
    }
}
