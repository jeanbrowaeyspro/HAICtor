namespace HAICtor.Core.Chat.Input;

/// <summary>Nature d'une proposition de la liste de la saisie.</summary>
public enum CompletionKind
{
    /// <summary>Commande intégrée de Claude Code ou commande personnalisée (.claude/commands).</summary>
    Command,

    /// <summary>Skill de l'utilisateur, du projet ou d'un plugin.</summary>
    Skill,

    File,

    Folder,

    /// <summary>Message déjà envoyé dans la session (recherche Ctrl+R).</summary>
    History,
}

/// <summary>
/// Proposition de la liste de la saisie : nom affiché ("/model", "src/App.cs", message), description, et valeur
/// reprise par le choix (chemin relatif d'un fichier, message entier de l'historique).
/// </summary>
public sealed record CompletionItem(string Name, string Description, CompletionKind Kind, string? Value = null)
{
    public string Value { get; init; } = Value ?? Name;

    public bool HasDescription => Description.Length > 0;

    /// <summary>
    /// Partie du nom comparée en priorité au texte tapé : nom du fichier ou du dossier, nom de la commande sans son
    /// plugin.
    /// </summary>
    internal string ShortName
    {
        get
        {
            var name = Name.TrimStart('/').TrimEnd('/');
            return name[(name.LastIndexOfAny(['/', ':']) + 1)..];
        }
    }
}
