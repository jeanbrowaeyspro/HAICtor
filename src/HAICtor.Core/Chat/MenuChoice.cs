using HAICtor.Core.Activity;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Chat;

/// <summary>
/// Choix d'un menu du terminal caché (<see cref="TerminalMenu"/>) donné au clavier : flèches jusqu'au choix voulu,
/// vérifié à l'écran, puis Entrée. Choix à saisie libre ("Type something.") : texte tapé sur le choix, puis Entrée au
/// prochain écran. Autre menu à l'écran avant l'Entrée : échec, le menu reste à répondre dans le terminal.
/// </summary>
public sealed class MenuChoice : TerminalKeys
{
    private readonly TerminalMenu _menu;
    private readonly int _target;
    private readonly string? _text;
    private readonly Action<bool> _done;
    private TerminalMenu? _actedOn;
    private bool _typed;

    /// <param name="target">Rang du choix voulu, à partir de 0.</param>
    /// <param name="text">Réponse libre à taper sur le choix ; null pour un choix simple.</param>
    /// <param name="done">Fin : choix donné (ou menu refermé d'ailleurs) ou non, sur le fil qui l'a lancé.</param>
    public MenuChoice(ISessionConsole console, TimeProvider clock, TerminalMenu menu, int target, string? text, Action<bool> done)
        : base(console, clock)
    {
        _menu = menu;
        _target = target;
        _text = text;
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
        // Texte tapé : le libellé du choix a changé à l'écran, la réponse part telle quelle.
        if (_typed)
        {
            Enter();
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
        if (menu.Focused != _target)
            Step(menu.Focused < _target ? Down : Up);
        else if (_text is not null)
        {
            _typed = true;
            Press(_text);
        }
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
