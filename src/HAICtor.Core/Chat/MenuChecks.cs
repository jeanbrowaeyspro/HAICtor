using HAICtor.Core.Activity;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Chat;

/// <summary>
/// Cases d'un menu à cocher du terminal caché (<see cref="TerminalMenu.IsMultiSelect"/>) mises comme voulu au clavier :
/// flèches jusqu'à la première case à changer, Espace, vérifié à l'écran, puis flèches jusqu'au bouton de validation et
/// Entrée. Autre menu à l'écran avant l'Entrée : échec, le menu reste à répondre dans le terminal.
/// </summary>
public sealed class MenuChecks : TerminalKeys
{
    private const string Space = " ";

    private readonly TerminalMenu _menu;
    private readonly IReadOnlyList<bool> _wanted;
    private readonly Action<bool> _done;
    private TerminalMenu? _actedOn;

    /// <param name="wanted">Case cochée ou non voulue, dans l'ordre des choix.</param>
    /// <param name="done">Fin : cases validées (ou menu refermé d'ailleurs) ou non, sur le fil qui l'a lancé.</param>
    public MenuChecks(ISessionConsole console, TimeProvider clock, TerminalMenu menu, IReadOnlyList<bool> wanted, Action<bool> done)
        : base(console, clock)
    {
        _menu = menu;
        _wanted = wanted;
        _done = done;
    }

    public override void OnScreen(TerminalScreen screen)
    {
        if (IsFinished)
            return;
        if (!screen.Menu)
        {
            Finish();
            return;
        }
        if (screen.Choices is not { } menu || !menu.SameAs(_menu))
        {
            Fail();
            return;
        }
        if (menu == _actedOn)
            return;
        _actedOn = menu;
        var checks = menu.CheckList;
        var target = Enumerable.Range(0, checks.Count).FirstOrDefault(index => checks[index] != _wanted[index], checks.Count);
        if (menu.Focused != target)
            Step(menu.Focused < target ? Down : Up);
        else if (target < checks.Count)
            Press(Space);
        else
        {
            Enter();
            Finish();
        }
    }

    private void Finish()
    {
        Succeed();
        _done(true);
    }

    protected override void OnFailed() => _done(false);
}
