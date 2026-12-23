namespace HAICtor.Core.Supervision;

/// <summary>Ce que le superviseur vocal peut faire sur demande orale ; contrôlé par HAICtor avant chaque action.</summary>
public enum SupervisorActionLevel
{
    /// <summary>Répondre et préparer une consigne dans la saisie, que l'utilisateur envoie à l'écran.</summary>
    Inform,

    /// <summary>Envoyer une consigne et ouvrir une session ; les autorisations restent à l'écran.</summary>
    Transmit,

    /// <summary>Répondre aussi aux autorisations, après relecture de l'action et confirmation orale.</summary>
    Pilot,
}

/// <summary>Quand le superviseur vocal prend la parole de lui-même. Un suivi demandé est toujours dit.</summary>
public enum SupervisorInterruptLevel
{
    OnRequest,

    /// <summary>Attentes, blocages et conflits probables ; le reste attend le bilan.</summary>
    Important,

    /// <summary>Aussi chaque fin de tâche.</summary>
    All,
}
