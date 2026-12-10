namespace HAICtor.Core.Activity;

/// <summary>
/// Filet du démarrage de Claude Code : un écran avec du texte, sans saisie ni menu lisible, resté à l'écran
/// <see cref="Delay"/> après le lancement est une question posée dans le terminal que HAICtor ne sait pas lire
/// (confiance du dossier dans un format nouveau, écran de premier lancement inconnu...). Il compte alors comme
/// écran du premier lancement (<see cref="TerminalScreen.Setup"/>) jusqu'au retour de la saisie : la session attend
/// une réponse au lieu de paraître en cours. Une fois la saisie vue, le filet ne joue plus.
/// </summary>
public sealed class StartupScreen
{
    /// <summary>Durée après le lancement au-delà de laquelle un écran inconnu est pris pour une question.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    private bool _inputSeen;
    private bool _blocked;

    /// <summary>Écran lu, marqué comme question de démarrage tant que le filet a joué et que la saisie n'est pas revenue.</summary>
    public TerminalScreen Apply(TerminalScreen screen)
    {
        if (screen.InputBox)
        {
            _inputSeen = true;
            _blocked = false;
        }
        return _blocked && !screen.Setup ? screen with { Setup = true } : screen;
    }

    /// <summary>
    /// Délai écoulé sur l'écran <paramref name="current"/> : vrai si c'est un écran inconnu avec du texte
    /// (<paramref name="hasText"/>), qui compte désormais comme question ; faux s'il se lit déjà (saisie, menu,
    /// premier lancement, retour en arrière), s'il est encore vide ou si la saisie a déjà été vue.
    /// </summary>
    public bool Expire(TerminalScreen current, bool hasText)
    {
        if (_inputSeen || !hasText || current.InputBox || current.Menu || current.Setup || current.Rewind is not null)
            return false;
        _blocked = true;
        return true;
    }
}
