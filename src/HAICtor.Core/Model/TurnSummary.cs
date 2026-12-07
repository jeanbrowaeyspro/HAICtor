using System.Text.Json.Serialization;

namespace HAICtor.Core.Model;

/// <summary>Résumé du dernier tour d'une session : ce qu'il a fait et ce qui reste à faire ou attend l'utilisateur.</summary>
public sealed record TurnSummary(string Done, string Left)
{
    /// <summary>
    /// Phrase à dire à voix haute pour une question ou une autorisation, sans le nom de la session ; null sans phrase.
    /// Sert à l'annonce du moment seulement : pas gardée dans sessions.json.
    /// </summary>
    [JsonIgnore]
    public string? Say { get; init; }

    /// <summary>Niveau de risque de l'autorisation demandée, classé par le modèle ; null sans classement.</summary>
    public PermissionRisk? Risk { get; init; }

    /// <summary>Réponse suggérée à la question posée (libellé d'une option ou réponse libre courte) ; null sans suggestion.</summary>
    public string? Suggestion { get; init; }

    /// <summary>Résumé gardé pour le tableau de bord, sans ce qui ne vaut que pour l'attente qui l'a produit.</summary>
    public TurnSummary WithoutWaitDetails() => this with { Say = null, Risk = null, Suggestion = null };
}

/// <summary>Niveau de risque d'une autorisation, en information sur la carte "À toi" et dans l'annonce vocale.</summary>
public enum PermissionRisk
{
    /// <summary>Lecture seule : lire, chercher, lister, consulter une page.</summary>
    Read,

    /// <summary>Création ou modification de fichiers, commande qui change quelque chose.</summary>
    Write,

    /// <summary>Suppression, écrasement, réécriture de l'historique git, envoi vers l'extérieur (push, mail, publication).</summary>
    Delete,
}
