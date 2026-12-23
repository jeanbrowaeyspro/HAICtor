using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Chat;

/// <summary>
/// Questions de Claude Code (AskUserQuestion) et plan à valider (ExitPlanMode) répondus dans le fil : HAICtor.Relay fait
/// attendre leur demande d'autorisation, la carte y répond (réponses ou mode de permission rendus par le hook, sans
/// passer par le terminal). Terminal affiché, question illisible ou "Répondre dans le terminal" : demande rendue au
/// terminal, où Claude Code pose sa question, et bandeau vers lui.
/// </summary>
public sealed partial class ChatViewModel
{
    private ChatQuestionItem? _question;

    /// <summary>Question répondue dans HAICtor que les hooks donnent encore pour ouverte (jusqu'au résultat de l'outil) : pas de bandeau.</summary>
    private bool _questionAnswered;

    private bool QuestionInChat => _question is not null || _questionAnswered;

    /// <summary>Question ou plan en attente de réponse dans le fil, null sans question ; repris par le tableau de bord.</summary>
    public ChatQuestionItem? PendingQuestion => _question;

    /// <summary>Nouvelle demande de question ou de plan : carte, sinon renvoi au terminal.</summary>
    private void ShowQuestion(RelayPermission request)
    {
        RemoveQuestion();
        _questionAnswered = false;
        if (!IsTerminalShown && QuestionRequest.Read(request.Tool, request.InputJson) is { } question)
        {
            var card = new ChatQuestionItem(_clock.GetUtcNow(), request, question, AnswerQuestion, CancelQuestion, AnswerQuestionInTerminal);
            card.OtherTextChanged += (_, _) => OnTyped(ref _answerTypedAt);
            RestoreAnswerInto(card);
            Items.Insert(ReadCount, card);
            _question = card;
            OnPropertyChanged(nameof(PendingQuestion));
        }
        else
            ReleaseRequest(request);
    }

    private void RemoveQuestion()
    {
        if (_question is null)
            return;
        Items.Remove(_question);
        _question = null;
        OnPropertyChanged(nameof(PendingQuestion));
    }

    /// <summary>Réponse donnée par la carte : rendue par le relais, la carte part.</summary>
    private void AnswerQuestion(ChatQuestionItem card) => CloseQuestion(card, card.Answer);

    /// <summary>Annuler : refus qui arrête le tour, comme Échap dans le terminal.</summary>
    private void CancelQuestion(ChatQuestionItem card) => CloseQuestion(card, ChatQuestionItem.Declined);

    /// <summary>
    /// Message envoyé pendant la question : Claude Code, bloqué sur la demande, ne lirait pas la saisie du terminal.
    /// Le message part comme réponse à la carte, qui reste figée jusqu'à sa bulle lue dans le .jsonl.
    /// </summary>
    private void ReplyToQuestion(ChatQuestionItem card, string message)
    {
        card.IsSending = true;
        CloseQuestion(card, card.Reply(message));
    }

    /// <summary>Réponse en texte à la question <paramref name="requestId"/> ; faux si elle n'est plus en attente dans le fil.</summary>
    public bool TryReply(string requestId, string message)
    {
        if (_question is not { IsSending: false } card || card.Request.Id != requestId)
            return false;
        ReplyToQuestion(card, message);
        return true;
    }

    /// <summary>
    /// Réponse rendue au relais. Réponse donnée : la carte reste, figée, jusqu'à la bulle de réponse lue dans le
    /// .jsonl (<see cref="OnQuestionResult"/>) ; annulation : la carte part.
    /// </summary>
    private void CloseQuestion(ChatQuestionItem card, PermissionAnswer answer)
    {
        if (card != _question)
            return;
        _handledRequests.Add(card.Request.Id);
        _responder.Answer(card.Request, answer);
        if (answer == ChatQuestionItem.Declined)
            RemoveQuestion();
        else
            card.IsSending = true;
        _questionAnswered = true;
        UpdateTerminalQuestion();
    }

    /// <summary>Résultat d'une question ou d'un plan lu dans le .jsonl : la carte envoyée part, la bulle de réponse arrive.</summary>
    private void OnQuestionResult(TranscriptEntry result, string tool)
    {
        RemoveSentQuestion();
        if (ChatAnswerItem.From(result, tool) is { } answer)
            AddItem(answer);
    }

    /// <summary>Carte dont la réponse est partie retirée (résultat lu, ou question refermée selon les hooks).</summary>
    private void RemoveSentQuestion()
    {
        if (_question is { IsSending: true })
            RemoveQuestion();
    }

    private void AnswerQuestionInTerminal(ChatQuestionItem card)
    {
        ReleaseQuestion();
        IsTerminalShown = true;
    }

    /// <summary>Carte retirée et demande rendue au terminal.</summary>
    private void ReleaseQuestion()
    {
        if (_question is not { } card)
            return;
        RemoveQuestion();
        ReleaseRequest(card.Request);
        UpdateTerminalQuestion();
    }

    /// <summary>Session arrêtée : plus de question.</summary>
    private void EndQuestion()
    {
        RemoveQuestion();
        _questionAnswered = false;
    }
}
