namespace HAICtor.Core.ViewModels;

/// <summary>
/// Dialogues demandés par les modèles de vue. Implémentés par l'application (dialogue unique qui suit
/// le thème) et remplacés par des réponses préparées dans les tests.
/// </summary>
public interface IDialogs
{
    bool Confirm(string title, string message);

    /// <summary>Question Oui / Non, Non par défaut (Entrée et Échap répondent Non). Vrai seulement pour Oui.</summary>
    bool AskYesNo(string title, string message);

    void ShowError(string title, string message);

    /// <summary>
    /// Question à plusieurs réponses (clés de traduction <paramref name="choices"/>, la première par défaut), suivies
    /// d'Annuler. Rang de la réponse, null si l'utilisateur annule.
    /// </summary>
    int? Choose(string title, string message, IReadOnlyList<string> choices);

    /// <summary>Saisie d'un texte non vide. Null si l'utilisateur annule.</summary>
    string? AskText(string title, string label, string initialValue);

    /// <summary>
    /// Saisie d'un nom non vide et choix d'un emplacement dans la liste, <paramref name="selected"/> choisi d'avance.
    /// Null si l'utilisateur annule.
    /// </summary>
    (string Name, int Place)? AskNameAndPlace(string title, string label, string placeLabel, IReadOnlyList<string> places, int selected);

    /// <summary>Choix d'un emplacement dans la liste, <paramref name="selected"/> choisi d'avance. Null si l'utilisateur annule.</summary>
    int? ChoosePlace(string title, string label, IReadOnlyList<string> places, int selected);

    /// <summary>Nom et variables (texte NOM=valeur) d'un environnement. Null si l'utilisateur annule.</summary>
    (string Name, string Variables)? EditEnvironment(string title, string name, string variables);

    /// <summary>Modification des permissions de Claude Code dans l'éditeur. Faux si l'utilisateur annule.</summary>
    bool EditPermissions(string title, ClaudeCode.PermissionsEditor editor);
    /// <summary>Choix d'un dossier. Null si l'utilisateur annule.</summary>
    string? ChooseFolder(string title, string? initialFolder);
}
