namespace HAICtor.Core.Providers.Common;

/// <summary>État du renvoi d'un agent vers la source commune.</summary>
public enum LinkState
{
    /// <summary>Le renvoi est complet, tel que HAICtor l'écrit.</summary>
    InPlace,

    /// <summary>Aucune partie du renvoi.</summary>
    Absent,

    /// <summary>Une partie du renvoi manque ou a été modifiée à la main.</summary>
    Modified,
}

/// <summary>Un fichier d'un agent ne peut pas recevoir le renvoi (message déjà traduit) : rien n'est écrit.</summary>
public sealed class CommonSourceException(string message) : Exception(message);

/// <summary>
/// Renvoi d'un agent vers la source commune : fichiers de l'agent concernés, contenu à écrire et contrôle. Ne modifie
/// rien : les écritures, les sauvegardes et le retour en arrière sont faits par <see cref="CommonSourceManager"/>.
/// </summary>
public abstract class AgentLink(CommonSource source, string configDirectory)
{
    /// <summary>Nom du dossier de l'agent dans les propositions et les sauvegardes.</summary>
    public abstract string Id { get; }

    public abstract string Name { get; }

    public string ConfigDirectory { get; } = configDirectory;

    protected CommonSource Source { get; } = source;

    /// <summary>Agent présent sur ce poste : son dossier de config existe.</summary>
    public bool IsPresent => Directory.Exists(ConfigDirectory);

    /// <summary>Dossier de l'agent (chemin relatif) où un lien vers un plugin de la source suffit pour qu'il le lise.</summary>
    public abstract string PluginDirectory { get; }

    /// <summary>
    /// L'agent sait désactiver un plugin présent, par projet compris : il reçoit tous les plugins. Sinon il ne reçoit que
    /// ceux de la liste par défaut.
    /// </summary>
    public virtual bool TogglesPlugins => false;

    /// <summary>Fichiers de consignes et de hooks de l'agent (chemins relatifs, barres obliques), présents ou non.</summary>
    public abstract IReadOnlyList<string> Files();

    /// <summary>Le fichier contient des consignes, comparées ligne à ligne à la reprise (sinon : configuration de hooks).</summary>
    public static bool HoldsInstructions(string relative) => relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>Une proposition de découpage peut contenir ce fichier.</summary>
    public virtual bool Accepts(string relative) => Files().Contains(relative, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pose le renvoi dans <paramref name="files"/> (textes par chemin relatif, avant puis après). Lève
    /// <see cref="CommonSourceException"/> si un fichier n'est pas lisible.
    /// </summary>
    public abstract void Link(IDictionary<string, string> files);

    /// <summary>Parties du renvoi trouvées dans les fichiers actuels.</summary>
    protected abstract IEnumerable<LinkState> Parts();

    public LinkState Check()
    {
        var parts = Parts().Distinct().ToList();
        return parts.Count == 1 ? parts[0] : LinkState.Modified;
    }

    public string PathOf(string relative) => Path.Combine(ConfigDirectory, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Texte actuel d'un fichier de l'agent, null s'il n'existe pas.</summary>
    protected string? Read(string relative) => File.Exists(PathOf(relative)) ? File.ReadAllText(PathOf(relative)) : null;

    /// <summary>Ligne ajoutée en tête du fichier si elle n'y est pas déjà, fins de ligne du fichier gardées.</summary>
    protected static void AddFirstLine(IDictionary<string, string> files, string relative, string line)
    {
        var text = files.TryGetValue(relative, out var current) ? current : "";
        if (HasLine(text, line))
            return;
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        files[relative] = line + newLine + (text.Length == 0 ? "" : newLine + text);
    }

    protected static bool HasLine(string text, string line) => text.Split('\n').Any(l => l.Trim() == line);

    protected static LinkState PartOf(bool present) => present ? LinkState.InPlace : LinkState.Absent;
}

/// <summary>Agent sans import de fichier : un hook de début de session lui donne la source par le script de HAICtor.</summary>
public abstract class HookedAgentLink(CommonSource source, string configDirectory) : AgentLink(source, configDirectory)
{
    protected const string InstructionsFile = "AGENTS.md";

    /// <summary>
    /// Commande du hook, comprise telle quelle par PowerShell, cmd et Git Bash : programme sans guillemets, chemin à
    /// barres obliques entre guillemets.
    /// </summary>
    public string Command =>
        $"powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Source.ScriptFile.Replace('\\', '/')}\" {Id}";

    /// <summary>Texte présent dans toute version de la commande, pour retrouver un hook modifié à la main.</summary>
    protected static bool IsOurs(string text) => text.Contains(".haictor/hooks/context.ps1", StringComparison.OrdinalIgnoreCase);

}
