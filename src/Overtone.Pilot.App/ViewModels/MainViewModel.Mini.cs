using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Overtone.Pilot.Core.Execution;
using Overtone.Pilot.Core.Live;
using Overtone.Pilot.Core.Localization;
using Overtone.Pilot.Core.Mcp;

namespace Overtone.Pilot.App.ViewModels;

// Küçültülmüş görünümün okudukları. Hepsi aynı sohbetten türer; ayrı bir oturum yoktur.
public sealed partial class MainViewModel
{
    /// <summary>Son yanıt.</summary>
    [ObservableProperty] private string _lastReply = L.T("mono.empty");
    /// <summary>Şu an yapılan iş; boşsa Pilot beklemiyor.</summary>
    [ObservableProperty] private string _activity = "";
    /// <summary>Onay, seçim veya kart yalnız ana pencerede yanıtlanır.</summary>
    [ObservableProperty] private bool _needsMain;
    /// <summary>Gelen yanıt sayısı; kedi yalnız yeni yanıtta el sallar.</summary>
    public int Replies { get; private set; }

    private void WatchChat()
    {
        Chat.CollectionChanged += (_, e) =>
        {
            foreach (var x in e.NewItems?.OfType<ChatItem>() ?? []) { x.PropertyChanged += OnChatItem; if (x is TextItem { Kind: TextKind.Pilot or TextKind.Error } or ProposalItem) Replies++; }
            foreach (var x in e.OldItems?.OfType<ChatItem>() ?? []) x.PropertyChanged -= OnChatItem;
            ShowMini();
        };
    }

    private void OnChatItem(object? sender, PropertyChangedEventArgs e) => ShowMini();
    partial void OnBusyTextChanged(string value) => ShowMini();

    private void ShowMini()
    {
        LastReply = Chat.OfType<TextItem>().LastOrDefault(t => t.Kind != TextKind.User)?.Text ?? L.T("mono.empty");
        Activity = _think?.Text ?? BusyText;
        NeedsMain = Chat.Any(x => x is ProposalItem { State: ProposalState.Open } or ChoiceItem { IsOpen: true } or PayloadItem { IsOpen: true } or RecordItem { IsOpen: true } or ScreenActionItem { IsOpen: true } or ListenItem { IsOpen: true } or SoundItem { IsOpen: true });
    }

    /// <summary>Live'ın çalma konumu. Yalnız okur; Live kapalıysa ya da iş sürüyorsa sormaz.</summary>
    public async Task<SessionInfo?> PlaybackAsync()
    {
        if (IsBusy || _recording is not null || _s.Connection is not { Status.Live: LiveState.Connected, Gateway: { } g } || !BridgeListening()) return null;
        try { return await g.GetSessionAsync(_life.Token); }
        catch (Exception e) when (e is LiveToolException or McpException or OperationCanceledException) { return null; }
    }
}
