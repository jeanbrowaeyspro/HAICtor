using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Chat;

/// <summary>
/// Menus du terminal sans carte à eux (confiance du dossier, /model, autorisation posée dans le terminal...) : une carte
/// générique au-dessus de la saisie à la place du bandeau, un clic donne le choix au clavier (<see cref="MenuChoice"/>,
/// <see cref="MenuChecks"/> pour des choix à cocher).
/// Menu illisible ou choix qui échoue : bandeau, ou terminal affiché.
/// </summary>
public sealed partial class ChatViewModel
{
    private ChatMenuItem? _menuCard;
    private TerminalKeys? _menuChoice;

    /// <summary>Carte du menu ouvert dans le terminal ; null sans menu à reprendre dans le chat.</summary>
    public ChatMenuItem? MenuCard
    {
        get => _menuCard;
        private set => SetField(ref _menuCard, value);
    }

    /// <summary>Carte gardée tant que le même menu reste à l'écran (pointeur suivi), remplacée ou retirée sinon.</summary>
    private void UpdateTerminalMenu(TerminalMenu? menu)
    {
        if (menu is not null && MenuCard is { } card && card.Menu.SameAs(menu))
        {
            card.Focus(menu.Focused);
            return;
        }
        _menuChoice?.Cancel();
        _menuChoice = null;
        MenuCard = menu is null ? null : new ChatMenuItem(menu, ChooseInMenu, ValidateInMenu, () => _console.SendTextAsync(Escape, submit: false).Forget(),
            () => IsTerminalShown = true);
    }

    /// <summary>Attente de l'écran ouvert par une commande interactive avant de juger s'il se lit en carte.</summary>
    public static readonly TimeSpan InteractiveScreenDelay = TimeSpan.FromSeconds(2);

    private ITimer? _interactiveScreen;

    /// <summary>
    /// Commande interactive envoyée (/mcp, /config...) : le chat reste affiché si son écran se lit en carte de menu ;
    /// sinon, passé <see cref="InteractiveScreenDelay"/>, le terminal s'affiche, sauf retour à la saisie (commande sans écran).
    /// </summary>
    private void WatchInteractiveScreen()
    {
        StopInteractiveWatch();
        var context = SynchronizationContext.Current;
        _interactiveScreen = _clock.CreateTimer(_ => context.Run(OnInteractiveScreenDue), null, InteractiveScreenDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Nouvel écran : un menu lisible met fin à l'attente, sa carte s'affiche dans le chat.</summary>
    private void OnInteractiveScreen(TerminalScreen screen)
    {
        if (screen.Choices is not null)
            StopInteractiveWatch();
    }

    private void OnInteractiveScreenDue()
    {
        if (_interactiveScreen is null)
            return;
        StopInteractiveWatch();
        if (_activity?.Screen is { InputBox: false, Choices: null })
            IsTerminalShown = true;
    }

    private void StopInteractiveWatch()
    {
        _interactiveScreen?.Dispose();
        _interactiveScreen = null;
    }

    private void ChooseInMenu(int index, string? text) =>
        AnswerMenu((card, done) => new MenuChoice(_console, _clock, card.Menu, index, text, done));

    private void ValidateInMenu(IReadOnlyList<bool> checks) =>
        AnswerMenu((card, done) => new MenuChecks(_console, _clock, card.Menu, checks, done));

    /// <summary>Réponse au menu de la carte donnée au clavier ; échec : terminal affiché.</summary>
    private void AnswerMenu(Func<ChatMenuItem, Action<bool>, TerminalKeys> keys)
    {
        if (MenuCard is not { } card || _activity?.Screen is not { } screen)
            return;
        _menuChoice = keys(card, chosen =>
        {
            if (!chosen && card == MenuCard)
                IsTerminalShown = true;
        });
        _menuChoice.OnScreen(screen);
    }
}
