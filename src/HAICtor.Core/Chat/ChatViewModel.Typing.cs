using HAICtor.Core.Activity;
using HAICtor.Core.Model;

namespace HAICtor.Core.Chat;

/// <summary>
/// Saisie en cours, qui retient une mise à jour en attente (<see cref="IsTyping"/>), et texte non envoyé remis après le
/// redémarrage de la mise à jour (<see cref="RestoreUnsent"/>).
/// </summary>
public sealed partial class ChatViewModel
{
    /// <summary>Délai sans modification après lequel un texte non envoyé ne compte plus comme une saisie en cours.</summary>
    public static readonly TimeSpan TypingIdleDelay = TimeSpan.FromMinutes(1);

    private DateTimeOffset _draftTypedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _answerTypedAt = DateTimeOffset.MinValue;

    /// <summary>Texte remis par le programme (et non tapé) : il ne date pas la saisie.</summary>
    private bool _replacingText;

    /// <summary>Réponse libre d'avant le redémarrage, en attente de la question reposée ; null sans réponse à remettre.</summary>
    private string? _answerToRestore;

    /// <summary>Claude a travaillé depuis la remise : une fin de tour sans question rend la réponse à la saisie.</summary>
    private bool _restoreSawWork;

    /// <summary>Saisie remplacée par le programme (texte remis) : la vue place le curseur à la fin.</summary>
    public event EventHandler? DraftReplaced;

    /// <summary>
    /// Saisie en cours : dictée, ou texte non envoyé (saisie, réponse libre de la question en attente) modifié depuis
    /// moins de <see cref="TypingIdleDelay"/>. Un texte envoyé ou effacé ne compte plus.
    /// </summary>
    public bool IsTyping
    {
        get
        {
            var since = _clock.GetUtcNow() - TypingIdleDelay;
            return Dictation.IsActive
                || (Draft.Trim().Length > 0 && _draftTypedAt > since)
                || (UnsentAnswer is not null && _answerTypedAt > since);
        }
    }

    /// <summary>Réponses libres écrites dans la question en attente, pas encore envoyées, une par ligne ; null sans texte.</summary>
    public string? UnsentAnswer =>
        _question is { IsSending: false } card && card.Questions.Where(question => question.HasOtherText).Select(question => question.OtherText.Trim()).ToList() is { Count: > 0 } texts
            ? string.Join(Environment.NewLine, texts)
            : null;

    /// <summary>
    /// Texte non envoyé avant le redémarrage d'une mise à jour : la saisie est remise tout de suite, la réponse libre
    /// dans la question si Claude la repose, sinon dans la saisie à la fin de son tour. Rien n'est envoyé.
    /// </summary>
    public void RestoreUnsent(string? draft, string? answer)
    {
        if (draft is not null)
            SetDraft(draft);
        if (answer is null)
            return;
        _answerToRestore = answer;
        _restoreSawWork = false;
        if (_question is { IsSending: false } card)
            RestoreAnswerInto(card);
    }

    private void OnTyped(ref DateTimeOffset typedAt)
    {
        if (!_replacingText)
            typedAt = _clock.GetUtcNow();
    }

    /// <summary>Saisie remplacée par le programme, sans la dater, curseur à la fin.</summary>
    private void ReplaceDraftText(string text)
    {
        ReplaceText(() => Draft = text);
        DraftReplaced?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Question reposée : la réponse libre d'avant le redémarrage reprend sa place.</summary>
    private void RestoreAnswerInto(ChatQuestionItem card)
    {
        if (_answerToRestore is not { } answer || card.Questions.Count == 0)
            return;
        _answerToRestore = null;
        ReplaceText(() => card.Questions[0].OtherText = answer);
    }

    /// <summary>Texte remis par le programme, sans dater la saisie.</summary>
    private void ReplaceText(Action replace)
    {
        _replacingText = true;
        try
        {
            replace();
        }
        finally
        {
            _replacingText = false;
        }
    }

    /// <summary>Tour fini sans que Claude repose sa question : la réponse libre passe dans la saisie.</summary>
    private void RestoreAnswerAfterTurn(SessionActivity activity)
    {
        if (_answerToRestore is null)
            return;
        var state = activity.StateAt(_clock.GetUtcNow());
        if (state == SessionState.Running)
            _restoreSawWork = true;
        else if (_restoreSawWork && state is SessionState.Finished or SessionState.Idle)
            RestoreAnswerInDraft();
    }

    /// <summary>Réponse libre en attente ajoutée à la saisie, à la suite du texte déjà là.</summary>
    private void RestoreAnswerInDraft()
    {
        if (_answerToRestore is not { } answer)
            return;
        _answerToRestore = null;
        ReplaceDraftText(Draft.Trim().Length == 0 ? answer : Draft.TrimEnd() + Environment.NewLine + answer);
    }
}
