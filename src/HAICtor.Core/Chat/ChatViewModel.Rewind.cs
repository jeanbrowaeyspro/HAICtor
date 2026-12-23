using HAICtor.Core.Diagnostics;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Chat;

/// <summary>
/// Retour en arrière du chat (/rewind) : depuis le menu d'une bulle (revenir avant le message, ou le modifier), ou par
/// Échap Échap dans la saisie vide. Le fil suit l'état réel de Claude Code : un retour fait dans le terminal se voit
/// dans le .jsonl au message suivant, qui reprend la ligne d'avant le message abandonné (<see cref="AddPrompt"/>).
/// </summary>
public sealed partial class ChatViewModel
{
    /// <summary>Indications de la saisie pendant un retour en arrière (<see cref="RewindNotice"/>).</summary>
    public const string RewindingNotice = "Going back in the conversation...";
    public const string RewindBusyNotice = "The agent is working: interrupt it before going back.";

    /// <summary>Délai entre deux Échap de la saisie vide qui ouvrent le retour en arrière.</summary>
    public static readonly TimeSpan DoubleEscapeDelay = TimeSpan.FromMilliseconds(800);

    /// <summary>Premier message lu après chaque ligne (parentUuid ; "" au début) : un autre message après la même ligne marque un retour en arrière.</summary>
    private readonly Dictionary<string, (string Uuid, ChatPromptItem Item)> _branches = [];

    private MessageRewind? _rewind;
    private string? _rewindNotice;

    /// <summary>Entrée pendant un retour en arrière : la saisie part dès qu'il est fini.</summary>
    private bool _sendAfterRewind;

    private DateTimeOffset? _lastEscape;

    /// <summary>Indication (clé anglaise) au-dessus de la saisie pendant un retour en arrière ; null : rien.</summary>
    public string? RewindNotice
    {
        get => _rewindNotice;
        private set => SetField(ref _rewindNotice, value);
    }

    /// <summary>
    /// Message lu dans le .jsonl. Un message qui suit la même ligne qu'un message déjà lu, sous un autre identifiant,
    /// remplace ce dernier : Claude Code est revenu avant lui, qui quitte le fil avec tout ce qui le suit.
    /// </summary>
    private void AddPrompt(TranscriptEntry entry)
    {
        var prompt = new ChatPromptItem(entry.Time, entry.Text);
        if (entry.Uuid is { } uuid)
        {
            var parent = entry.ParentUuid ?? "";
            if (_branches.TryGetValue(parent, out var earlier) && earlier.Uuid != uuid)
                RemoveFrom(earlier.Item);
            if (!_branches.TryGetValue(parent, out var known) || known.Uuid != uuid)
                _branches[parent] = (uuid, prompt);
            prompt.EnableRewind(uuid, Rewind, DuplicateAt);
        }
        else if (entry.MessageId is { } id && !HasTerminal)
            prompt.EnableDuplicate(() => Duplicate?.Invoke(id));
        AddItem(prompt);
    }

    /// <summary>
    /// Nouvelle session qui reprend la conversation jusqu'à la réponse au message de la bulle : reçoit la ligne du
    /// message lu suivant (où couper la copie du .jsonl), null s'il n'y en a pas (copie entière). Pour un agent sans
    /// .jsonl : l'identifiant du message lui-même.
    /// </summary>
    public Action<string?>? Duplicate { get; set; }

    private void DuplicateAt(ChatPromptItem item)
    {
        if (Duplicate is null || Items.IndexOf(item) is not (var index and >= 0) || index >= ReadCount)
            return;
        Duplicate(Items.Skip(index + 1).Take(ReadCount - index - 1).OfType<ChatPromptItem>().FirstOrDefault(next => next.Uuid is not null)?.Uuid);
    }

    /// <summary>Retire du fil l'élément lu et tous ceux lus après lui, avec leurs appels d'outil ; les bulles provisoires restent.</summary>
    private void RemoveFrom(ChatItem item)
    {
        if (Items.IndexOf(item) is not (var index and >= 0) || index >= ReadCount)
            return;
        while (ReadCount > index)
            Items.RemoveAt(index);
        while (Commands.Count > item.CommandsBefore)
        {
            if (Commands[^1].ToolUseId is { } id)
                _tools.Remove(id);
            Commands.RemoveAt(Commands.Count - 1);
        }
    }

    /// <summary>
    /// Revient avant le message de la bulle dans Claude Code (<see cref="MessageRewind"/>) ; <paramref name="edit"/> :
    /// le message revient aussitôt dans la saisie, pour partir modifié (Entrée pendant le retour attend sa fin).
    /// Rien pendant que l'agent travaille : la liste de /rewind ne s'ouvre qu'à l'arrêt.
    /// </summary>
    public void Rewind(ChatPromptItem item, RewindMode mode, bool edit = false)
    {
        if (_rewind is not null || IsEnded || !_acceptsInput || Items.IndexOf(item) is not (var index and >= 0) || index >= ReadCount)
            return;
        if (IsRunning)
        {
            RewindNotice = RewindBusyNotice;
            return;
        }
        if (edit)
            RestoreDraft(item.Message);
        var prefix = MessageRewind.Prefix(item.Message);
        var later = Items.Skip(index + 1).Take(ReadCount - index - 1).OfType<ChatPromptItem>()
            .Count(other => MessageRewind.Matches(other.Message, prefix));
        RewindNotice = RewindingNotice;
        _sendAfterRewind = false;
        _rewind = new MessageRewind(_console, _clock, item.Message, later, mode, outcome => OnRewound(item, outcome));
        UpdateTerminalQuestion();
        RefreshDictation();
        _rewind.Start();
    }

    /// <summary>
    /// Fin du retour en arrière. Fait : la conversation revenue avant le message le retire du fil, avec la suite, et
    /// le remet dans une saisie vide (comme Claude Code). Échec : le terminal s'affiche sur le menu, à finir à la main.
    /// </summary>
    private void OnRewound(ChatPromptItem item, RewindOutcome outcome)
    {
        _rewind = null;
        RefreshDictation();
        RewindNotice = null;
        var send = _sendAfterRewind;
        _sendAfterRewind = false;
        if (!outcome.Succeeded)
        {
            IsTerminalShown = true;
            return;
        }
        if (outcome.ConversationRestored)
        {
            RemoveFrom(item);
            if (Draft.Length == 0 && Attachments.Count == 0)
                RestoreDraft(item.Message);
        }
        UpdateTerminalQuestion();
        if (send)
            SendAsync().Forget();
    }

    private void CancelRewind()
    {
        _rewind?.Cancel();
        _rewind = null;
        _sendAfterRewind = false;
        RewindNotice = null;
    }

    /// <summary>
    /// Échap dans la saisie : le second, dans la saisie vide et peu après le premier, ouvre le retour en arrière de
    /// Claude Code dans le terminal (comme Échap Échap dans sa saisie). Vrai si la touche a servi.
    /// </summary>
    public bool PressEscape()
    {
        var now = _clock.GetUtcNow();
        if (Draft.Length > 0 || IsEnded || _rewind is not null)
        {
            _lastEscape = null;
            return false;
        }
        if (_lastEscape is { } last && now - last <= DoubleEscapeDelay)
        {
            _lastEscape = null;
            SubmitAsync(MessageRewind.Command, null).Forget();
            return true;
        }
        _lastEscape = now;
        return false;
    }
}
