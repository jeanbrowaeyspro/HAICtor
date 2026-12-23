using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>Dépôt GitHub de plugins : nom de sa marketplace, "propriétaire/nom", et plugins installés.</summary>
public sealed class PluginSource
{
    public string Name { get; set; } = "";

    public string Repository { get; set; } = "";

    /// <summary>Tous les plugins du dépôt, ceux ajoutés plus tard compris. Sinon, seulement <see cref="Installed"/>.</summary>
    public bool All { get; set; }

    public List<string> Installed { get; set; } = [];
}

/// <summary>
/// Choix de l'utilisateur, synchronisés entre ses postes (.haictor\plugins.json) : dépôts, plugins actifs par défaut et
/// par projet. Un plugin est désigné par son nom, unique d'un dépôt à l'autre.
/// </summary>
public sealed class PluginChoices
{
    public List<PluginSource> Sources { get; set; } = [];

    /// <summary>Plugins désactivés par défaut : un plugin ajouté à un dépôt est actif sans rien faire.</summary>
    public List<string> DisabledByDefault { get; set; } = [];

    /// <summary>Dossier du projet ("~/..." sous le profil) vers les plugins actifs. Projet absent : liste par défaut.</summary>
    public Dictionary<string, List<string>> Projects { get; set; } = [];

    public static PluginChoices Load(string file) => JsonFile.Load(file, () => new PluginChoices());

    /// <summary>Écrit comme les autres fichiers synchronisés (UTF-8, fins de ligne LF).</summary>
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, JsonFile.SyncBytes(this));
    }

    public bool IsActiveByDefault(string plugin) => !DisabledByDefault.Contains(plugin, StringComparer.OrdinalIgnoreCase);

    /// <param name="project">Clé du projet dans <see cref="Projects"/>, null pour la liste par défaut.</param>
    public bool IsActive(string plugin, string? project) => project is not null && Projects.GetValueOrDefault(project) is { } own
        ? own.Contains(plugin, StringComparer.OrdinalIgnoreCase)
        : IsActiveByDefault(plugin);
}
