using System.Windows.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Question rapide (/btw) : posée depuis la saisie (bouton, ou "/btw question"), répondue dans une carte à part qui
/// ne rejoint jamais le fil ni l'historique de la session.
/// </summary>
public sealed partial class ChatViewModel
{
    private SideQuestions? _sideQuestions;
    private SideQuestionCard? _sideQuestion;
    private RelayCommand? _askSideQuestionCommand;

    /// <summary>Claude Code invisible qui répond aux questions rapides ; null : pas de question rapide (session non lancée).</summary>
    public SideQuestions? SideQuestions
    {
        get => _sideQuestions;
        set
        {
            if (SetField(ref _sideQuestions, value))
                OnPropertyChanged(nameof(CanAskSideQuestion));
        }
    }

    public bool CanAskSideQuestion => _sideQuestions is not null;

    /// <summary>Carte de la dernière question rapide, null une fois fermée.</summary>
    public SideQuestionCard? SideQuestion
    {
        get => _sideQuestion;
        private set => SetField(ref _sideQuestion, value);
    }

    /// <summary>Pose le texte de la saisie en question rapide.</summary>
    public ICommand AskSideQuestionCommand => _askSideQuestionCommand ??= new RelayCommand(() =>
    {
        if (Draft.Trim() is { Length: > 0 } question)
            AskSideQuestion(question);
    });

    /// <summary>Saisie "/btw question" : question rapide plutôt que message. Vrai si la saisie a servi.</summary>
    private bool AskTypedSideQuestion(string text) =>
        Attachments.Count == 0 && SideQuestions.QuestionOf(text) is { } question && AskSideQuestion(question);

    private bool AskSideQuestion(string question)
    {
        if (_sideQuestions is not { } questions)
            return false;
        SideQuestion?.CloseCommand.Execute(null);
        Draft = "";
        var card = new SideQuestionCard(question, closed =>
        {
            if (SideQuestion == closed)
                SideQuestion = null;
        });
        SideQuestion = card;
        card.AskAsync(questions).Forget();
        return true;
    }
}
