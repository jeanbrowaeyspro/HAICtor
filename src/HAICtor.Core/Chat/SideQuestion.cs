using System.Windows.Input;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Question rapide (équivalent de /btw) : un Claude Code invisible reprend la session sous un autre identifiant
/// (--fork-session), sans outils et sans rien enregistrer (--no-session-persistence) ; la session d'origine, son
/// historique et son contexte ne sont pas touchés, même pendant que Claude y travaille.
/// </summary>
public sealed class SideQuestions(IBackgroundClaude claude, Func<CompactionSource?> source)
{
    /// <summary>Délai maximal d'une réponse.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(3);

    /// <summary>Commande de Claude Code reprise dans la saisie : "/btw question".</summary>
    public const string Command = "/btw";

    /// <summary>Consigne glissée avant la question, comme Claude Code le fait pour /btw.</summary>
    public const string Reminder =
        "<system-reminder>This is a side question asked in passing, outside the main task. Answer it directly and briefly " +
        "from what you already know of this conversation, without tools and without starting any work. The main task " +
        "continues afterwards.</system-reminder>";

    /// <summary>Réponse en Markdown ; l'échec lève <see cref="SideQuestionException"/> avec un message lisible.</summary>
    public async Task<string> AskAsync(string question, CancellationToken token)
    {
        if (source() is not { } session)
            throw new SideQuestionException(Localizer.Instance["The conversation of this session cannot be read yet."]);
        var result = await claude.RunAsync(BackgroundClaudeRequest.Fork(session, session.Model, Reminder + "\n\n" + question, RunTimeout), token);
        if (result.ExitCode == 0 && result.Output.Trim() is { Length: > 0 } answer)
            return answer;
        if (result.TimedOut)
            throw new SideQuestionException(Localizer.Instance["Claude Code took too long to answer."]);
        throw new SideQuestionException(result.FirstErrorLine ?? Localizer.Instance["Claude Code did not answer."]);
    }

    /// <summary>Question de la saisie "/btw question" ; null pour tout autre message.</summary>
    public static string? QuestionOf(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith(Command, StringComparison.Ordinal))
            return null;
        var rest = trimmed[Command.Length..];
        return rest.Length > 0 && char.IsWhiteSpace(rest[0]) && rest.Trim() is { Length: > 0 } question ? question : null;
    }
}

public sealed class SideQuestionException(string message) : Exception(message);

/// <summary>
/// Carte d'une question rapide, au-dessus de la saisie et hors du fil : question, puis réponse ou erreur ; la croix
/// la ferme (et abandonne la réponse attendue).
/// </summary>
public sealed class SideQuestionCard : ObservableObject
{
    private readonly CancellationTokenSource _cancel = new();
    private string? _answer;
    private string? _error;

    internal SideQuestionCard(string question, Action<SideQuestionCard> close)
    {
        Question = question;
        CloseCommand = new RelayCommand(() =>
        {
            _cancel.Cancel();
            close(this);
        });
    }

    public string Question { get; }

    /// <summary>Réponse en Markdown, null tant qu'elle n'est pas arrivée.</summary>
    public string? Answer
    {
        get => _answer;
        private set
        {
            if (SetField(ref _answer, value))
                OnPropertyChanged(nameof(IsBusy));
        }
    }

    /// <summary>Message d'échec, null sans échec.</summary>
    public string? Error
    {
        get => _error;
        private set
        {
            if (SetField(ref _error, value))
                OnPropertyChanged(nameof(IsBusy));
        }
    }

    public bool IsBusy => _answer is null && _error is null;

    public ICommand CloseCommand { get; }

    internal async Task AskAsync(SideQuestions questions)
    {
        try
        {
            var answer = await questions.AskAsync(Question, _cancel.Token);
            if (!_cancel.IsCancellationRequested)
                Answer = answer;
        }
        catch (OperationCanceledException)
        {
            // Carte fermée : la réponse ne sert plus.
        }
        catch (SideQuestionException exception)
        {
            if (!_cancel.IsCancellationRequested)
                Error = exception.Message;
        }
    }
}
