using HAICtor.Core.Model;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Un prérequis décrit dans le fichier de configuration prerequisites.json : nom affiché,
/// identifiant winget, commande de détection de version, emplacements connus et rôle.
/// </summary>
public sealed class PrerequisiteDefinition
{
    public string Name { get; set; } = "";

    public string WingetId { get; set; } = "";

    /// <summary>Commande qui affiche la version, ex. "git --version". Le programme est cherché dans le PATH.</summary>
    public string? VersionCommand { get; set; }

    /// <summary>Emplacements du programme essayés s'il n'est pas dans le PATH (variables %...% admises).</summary>
    public List<string> Locations { get; set; } = [];

    /// <summary>
    /// Autres programmes de l'outil : si l'un d'eux existe alors que le sien est introuvable, l'installation est
    /// incomplète (ex. mise à jour interrompue) et non absente.
    /// </summary>
    public List<string> Traces { get; set; } = [];

    /// <summary>Agent dont c'est le programme : ses sessions sont arrêtées avant son installation ou sa mise à jour.</summary>
    public SessionProvider? UsedBySessionsOf { get; set; }

    /// <summary>
    /// Adresse qui renvoie la dernière version, pour un outil installé hors winget (ex. Claude Code par le
    /// script d'Anthropic). Sans elle, la dernière version est celle du paquet winget.
    /// </summary>
    public string? LatestVersionUrl { get; set; }

    /// <summary>
    /// Chemin de la version dans la réponse JSON de <see cref="LatestVersionUrl"/>, propriétés séparées par des points
    /// (ex. "info.version" pour PyPI). Sans lui, la réponse est lue comme du texte.
    /// </summary>
    public string? LatestVersionJsonPath { get; set; }

    /// <summary>
    /// Commande d'installation propre à l'outil, à la place de winget (ex. "uv tool install mistral-vibe"). Avec elle,
    /// l'identifiant winget est facultatif.
    /// </summary>
    public string? InstallCommand { get; set; }

    /// <summary>
    /// Commande de mise à jour propre à l'outil, utilisée quand winget ne le gère pas et que son programme est
    /// trouvé (ex. "claude update", ou le gestionnaire d'installation de Python par son chemin complet).
    /// </summary>
    public string? UpdateCommand { get; set; }

    /// <summary>Facultatif (ex. Mistral Vibe) : absent, il n'est ni coché d'office ni signalé au premier lancement.</summary>
    public bool Optional { get; set; }

    /// <summary>Agent que HAICtor pilote : un seul suffit, son absence ne compte pas si un autre est installé.</summary>
    public bool Agent { get; set; }

    public string RoleEn { get; set; } = "";

    public string RoleFr { get; set; } = "";

    public string Role(bool french) => french && RoleFr.Length > 0 ? RoleFr : RoleEn;
}

/// <summary>Contenu du fichier prerequisites.json.</summary>
public sealed class PrerequisiteCatalog
{
    public const string FileName = "prerequisites.json";

    public List<PrerequisiteDefinition> Prerequisites { get; set; } = [];

    /// <summary>Emplacement livré avec l'application : Ressources\prerequisites.json à côté de l'exe.</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "Ressources", FileName);

    /// <summary>
    /// Lit la liste. Fichier absent ou illisible : liste vide (l'écran l'indique). Les entrées sans nom,
    /// sans identifiant winget ou sans moyen de détection sont ignorées.
    /// </summary>
    public static IReadOnlyList<PrerequisiteDefinition> Load(string path)
    {
        PrerequisiteCatalog? catalog;
        try
        {
            using var stream = File.OpenRead(path);
            catalog = System.Text.Json.JsonSerializer.Deserialize<PrerequisiteCatalog>(stream, JsonFile.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or System.Text.Json.JsonException or NotSupportedException)
        {
            return [];
        }
        return catalog?.Prerequisites
            .Where(p => p.Name.Trim().Length > 0
                        && (WingetCommand.IsValidId(p.WingetId) || (p.WingetId.Length == 0 && !string.IsNullOrWhiteSpace(p.InstallCommand)))
                        && (!string.IsNullOrWhiteSpace(p.VersionCommand) || p.Locations.Count > 0))
            .ToList() ?? [];
    }
}
