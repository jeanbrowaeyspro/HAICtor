using HAICtor.Core.Providers;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Chat;

/// <summary>Chat d'un agent sans terminal : jetons et tâches de son fil, réponse affichée pendant qu'il l'écrit.</summary>
public sealed partial class ChatViewModel
{
    private ChatReplyItem? _liveReply;

    /// <summary>Fil de l'agent, pour la ligne d'activité ; null pour Claude Code, lu dans son .jsonl.</summary>
    public AgentTranscript? AgentThread { get; init; }

    /// <summary>
    /// Réponse en cours d'écriture : ajoutée au fil puis complétée sur place, jusqu'à son texte complet donné par
    /// <see cref="Apply(IReadOnlyList{TranscriptEntry}, bool)"/>. Null : plus de réponse en cours.
    /// </summary>
    public void ShowLiveReply(TranscriptEntry? reply)
    {
        if (reply is null)
        {
            if (_liveReply is not null)
                Items.Remove(_liveReply);
            _liveReply = null;
        }
        else if (_liveReply is not null)
            _liveReply.Markdown = reply.Text;
        else if (reply.Text.Length > 0)
            AddItem(_liveReply = new ChatReplyItem(reply.Time, reply.Text));
    }

    /// <summary>Texte complet de l'agent : celui en cours d'écriture le prend, sinon il s'ajoute au fil.</summary>
    private void CompleteReply(TranscriptEntry entry)
    {
        if (_liveReply is null)
            AddItem(new ChatReplyItem(entry.Time, entry.Text));
        else
            _liveReply.Markdown = entry.Text;
        _liveReply = null;
    }
}
