using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Sessions;

/// <summary>
/// Session affichée sans que Claude Code tourne dans HAICtor (terminée, jamais lancée, ou venue de l'application
/// Claude) : son historique lu dans le fichier .jsonl, suivi tant qu'il est affiché, dans le même chat qu'une
/// session active. Le message saisi relance la session (<see cref="ChatViewModel.End"/>).
/// </summary>
internal sealed class SessionHistory : ISessionConsole, IPermissionResponder, IDisposable
{
    /// <param name="relaunch">Lance la session avec le message saisi ; vrai si le message est pris en charge.</param>
    /// <param name="decisions">Réponses données dans le chat aux demandes d'autorisation, montrées dans le fil.</param>
    public SessionHistory(Session session, Func<string, bool> relaunch, PastedImageFolder? pastedImages = null,
        PermissionDecisionLog? decisions = null)
    {
        Session = session;
        Chat = new ChatViewModel(this, this, pastedImages, decisions: decisions);
        Chat.End(relaunch);
        View = new SessionView(Chat, null);
    }

    public Session Session { get; }

    public ChatViewModel Chat { get; }

    public SessionView View { get; }

    /// <summary>Suivi du fichier .jsonl, arrêté avec l'historique.</summary>
    public TranscriptMonitor? Transcript { get; private set; }

    public void WatchTranscript(TranscriptMonitor monitor)
    {
        Transcript = monitor;
        monitor.Start();
    }

    /// <summary>Rien ne tourne : aucun texte ne part (la saisie passe par la relance).</summary>
    public Task SendTextAsync(string text, bool submit) => Task.CompletedTask;

    public void Answer(RelayPermission request, PermissionAnswer answer)
    {
    }

    public void Release(RelayPermission request)
    {
    }

    public void Pause(bool requested)
    {
    }

    public void Dispose()
    {
        Chat.Dispose();
        Transcript?.Dispose();
    }
}
