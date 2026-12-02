using HAICtor.Core.Activity;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Chat;

/// <summary>Ce que le retour en arrière restaure : la conversation, le code, ou les deux.</summary>
public enum RewindMode
{
    Conversation,
    Code,
    Both,
}

/// <summary>Fin d'un retour en arrière : fait ou non, et la conversation est-elle revenue au message choisi.</summary>
public readonly record struct RewindOutcome(bool Succeeded, bool ConversationRestored);

/// <summary>
/// Retour en arrière piloté au clavier dans le terminal caché, comme /rewind tapé à la main : la liste des messages
/// s'ouvre, la flèche haut remonte jusqu'au message visé, Entrée le choisit, puis l'option demandée est prise sur
/// l'écran de confirmation (<see cref="TerminalKeys"/>). Écran inattendu ou trop long à venir : échec, le menu reste
/// ouvert dans le terminal pour que l'utilisateur finisse lui-même.
/// </summary>
public sealed class MessageRewind : TerminalKeys
{
    /// <summary>Longueur du début d'un message reconnu sur une ligne de la liste (coupée à la largeur du terminal).</summary>
    public const int PrefixLength = 40;

    public const string Command = "/rewind";

    /// <summary>Ctrl+L : vide la saisie de Claude Code, où le retour en arrière remet le message abandonné.</summary>
    public const string ClearInput = "\u000c";

    private enum Stage
    {
        Opening,
        Selecting,
        Confirming,
        Restoring,
    }

    private readonly string _prefix;
    private readonly int _skip;
    private readonly RewindMode _mode;
    private readonly Action<RewindOutcome> _done;
    private Stage _stage;
    private RewindMenu? _actedOn;
    private int _matches;
    private bool _conversation;

    /// <param name="message">Texte du message visé, sur une ligne (<see cref="ChatMessage.SingleLine"/>).</param>
    /// <param name="later">Messages envoyés après lui qui commencent de la même façon (<see cref="Matches"/>) : autant de lignes à passer.</param>
    /// <param name="done">Fin du retour en arrière, sur le fil qui l'a lancé.</param>
    public MessageRewind(ISessionConsole console, TimeProvider clock, string message, int later, RewindMode mode, Action<RewindOutcome> done)
        : base(console, clock)
    {
        _prefix = Prefix(message);
        _skip = later;
        _mode = mode;
        _done = done;
    }

    /// <summary>Début d'un message qui sert à le reconnaître dans la liste.</summary>
    public static string Prefix(string message)
    {
        var single = ChatMessage.SingleLine(message);
        return single.Length <= PrefixLength ? single : single[..PrefixLength];
    }

    /// <summary>Le message <paramref name="other"/> s'affiche-t-il dans la liste comme le message visé par <paramref name="prefix"/> ?</summary>
    public static bool Matches(string other, string prefix) =>
        prefix.Length > 0 && ChatMessage.SingleLine(other).StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>Ouvre la liste des messages (/rewind).</summary>
    public void Start()
    {
        Send(Command, submit: true);
    }

    public override void OnScreen(TerminalScreen screen)
    {
        if (IsFinished)
            return;
        switch (_stage)
        {
            case Stage.Opening or Stage.Selecting when screen.Rewind is { Confirm: false } list && list != _actedOn:
                Select(list);
                break;
            case Stage.Confirming when screen.Rewind is { Confirm: true } confirmation && confirmation != _actedOn:
                Confirm(confirmation);
                break;
            case Stage.Confirming or Stage.Restoring when screen.Rewind is null && screen.InputBox:
                // Sans suivi des fichiers, Entrée sur la liste restaure aussitôt la conversation.
                Finish(_stage == Stage.Confirming || _conversation);
                break;
        }
    }

    private void Select(RewindMenu list)
    {
        _actedOn = list;
        _stage = Stage.Selecting;
        if (list.Empty || list.Focused is not { } focused)
        {
            Fail();
            return;
        }
        if (Matches(focused, _prefix) && ++_matches > _skip)
        {
            _stage = Stage.Confirming;
            Enter();
        }
        else
            Step(Up);
    }

    private void Confirm(RewindMenu confirmation)
    {
        _actedOn = confirmation;
        var options = confirmation.OptionList;
        var wanted = Wanted(options);
        if (!ChatMessage.SingleLine(confirmation.Body).Contains(_prefix, StringComparison.Ordinal) || wanted < 0 || confirmation.FocusedOption < 0)
        {
            Fail();
            return;
        }
        if (confirmation.FocusedOption == wanted)
        {
            _conversation = options[wanted] != ClaudeCodeFormat.Rewind.CodeOption;
            _stage = Stage.Restoring;
            Enter();
        }
        else
            Step(confirmation.FocusedOption < wanted ? Down : Up);
    }

    /// <summary>Option demandée parmi celles proposées ; les deux, sans changement du code depuis le message, se réduisent à la conversation.</summary>
    private int Wanted(IReadOnlyList<string> options)
    {
        string[] labels = _mode switch
        {
            RewindMode.Both => [ClaudeCodeFormat.Rewind.BothOption, ClaudeCodeFormat.Rewind.ConversationOption],
            RewindMode.Code => [ClaudeCodeFormat.Rewind.CodeOption],
            _ => [ClaudeCodeFormat.Rewind.ConversationOption],
        };
        return labels.Select(label => options.ToList().IndexOf(label)).FirstOrDefault(index => index >= 0, -1);
    }

    private void Finish(bool conversation)
    {
        Succeed();
        if (conversation)
            SendNow(ClearInput);
        _done(new RewindOutcome(true, conversation));
    }

    protected override void OnFailed() => _done(new RewindOutcome(false, false));
}
