using System.Windows;
using HAICtor.Audio;
using HAICtor.Core.Chat;
using HAICtor.Core.Speech;
using HAICtor.Core.Supervision;

namespace HAICtor;

/// <summary>Réveil de la dictée par mot clé : ce que l'écoute lit de la fenêtre et ce qu'elle lui demande.</summary>
public partial class MainWindow : IWakeWordHost
{
    /// <summary>Écoute du mot clé et icône du micro de la barre de menus.</summary>
    internal WakeWordService WakeWord { get; }

    private Chat.ChatView? ShownChatView => (SessionHost.Content as Chat.SessionView)?.ShownChat;

    private ChatViewModel? ShownChatModel => ShownChatView?.DataContext as ChatViewModel;

    private void OnWakeWordClick(object sender, RoutedEventArgs e) => WakeWord.Toggle();

    bool IWakeWordHost.IsSpeaking => Notifications.Announcer.IsSpeaking;

    bool IWakeWordHost.MicrophoneBusy => SystemAttention.MicrophoneBusy();

    ChatDictation? IWakeWordHost.Dictation => ShownChatModel?.Dictation;

    IWakeWordSupervisor? IWakeWordHost.Supervisor => Supervisor;

    ChatConversation? IWakeWordHost.Conversation => ShownChatModel?.Conversation;

    void IWakeWordHost.BringToFront() => this.BringToFront();

    void IWakeWordHost.StartDictation() => ShownChatView?.StartDictation();

    bool IWakeWordHost.Relaunch() => ShownChatModel?.Relaunch() == true;

    void IWakeWordHost.RemoveCommandWords(IReadOnlyList<string> words)
    {
        if (ShownChatModel is { } chat)
            chat.Draft = WakeWords.RemoveCommandWords(chat.Draft, words);
    }

    void IWakeWordHost.Send()
    {
        if (ShownChatModel?.SendCommand is { } send && send.CanExecute(null))
            send.Execute(null);
        else
            Core.Diagnostics.Log.Info("Mot clé : rien à envoyer dans la session affichée.");
    }

    void IWakeWordHost.PlayFailed() => _dictationSounds.Play(DictationCue.Failed);
}
