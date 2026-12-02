using System.Text.Json.Serialization;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Model;

/// <summary>Élément nommé de l'espace de travail, repéré par un identifiant stable.</summary>
public abstract class WorkspaceItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
}

/// <summary>
/// Dossier de rangement : contient d'autres groupes, des projets, sur autant de niveaux que voulu, et des sessions
/// libres, sans projet.
/// </summary>
public sealed class Group : WorkspaceItem
{
    private Project? _freeSessions;

    public List<Group> Groups { get; set; } = [];
    public List<Project> Projects { get; set; } = [];

    /// <summary>
    /// Projet caché qui porte les sessions libres du groupe : jamais enregistré ni affiché, il a l'identifiant du
    /// groupe, pour lui et pour son environnement unique, si bien qu'une session libre se lance, se reprend et se
    /// déplace comme une session de projet. Son dossier est posé par <see cref="Storage.WorkspaceStore"/>.
    /// </summary>
    [JsonIgnore]
    public Project FreeSessions => _freeSessions ??= new Project
    {
        Id = Id,
        Name = Name,
        FreeSessionsGroup = this,
        Environments = [new EnvironmentProfile { Id = Id, Name = Name }],
    };
}

/// <summary>Dossier de travail réel, avec ses environnements.</summary>
public sealed class Project : WorkspaceItem
{
    public string Folder { get; set; } = "";
    public List<EnvironmentProfile> Environments { get; set; } = [];

    /// <summary>Groupe dont ce projet caché porte les sessions libres (<see cref="Group.FreeSessions"/>), null pour un vrai projet.</summary>
    [JsonIgnore]
    public Group? FreeSessionsGroup { get; internal init; }
}

public enum EnvironmentKind
{
    Local,
}

/// <summary>Réglage d'exécution enregistré, rattaché à un projet : type, variables d'environnement et derniers choix de lancement.</summary>
public sealed class EnvironmentProfile : WorkspaceItem
{
    public EnvironmentKind Kind { get; set; } = EnvironmentKind.Local;
    public Dictionary<string, string> Variables { get; set; } = [];

    /// <summary>
    /// Mode de permission, modèle et effort choisis en dernier pour les sessions de cet environnement ; null tant
    /// qu'aucun choix n'y a été fait : le réglage général des nouvelles sessions s'applique.
    /// </summary>
    public SessionOptions? LaunchOptions { get; set; }
}

/// <summary>Contenu de workspace.json : groupes et projets rangés à la racine.</summary>
public sealed class Workspace
{
    public int Version { get; set; } = 1;
    public List<Group> Groups { get; set; } = [];
    public List<Project> Projects { get; set; } = [];

    /// <summary>Tous les groupes, à toutes les profondeurs.</summary>
    public IEnumerable<Group> AllGroups() => Flatten(Groups);

    /// <summary>Tous les projets, à la racine et dans les groupes.</summary>
    public IEnumerable<Project> AllProjects() => Projects.Concat(AllGroups().SelectMany(g => g.Projects));

    /// <summary>Projets qui portent des sessions : tous les projets, puis les projets cachés des sessions libres des groupes.</summary>
    public IEnumerable<Project> SessionProjects() => AllProjects().Concat(AllGroups().Select(g => g.FreeSessions));

    public Project? FindProject(Guid id) => SessionProjects().FirstOrDefault(p => p.Id == id);

    public EnvironmentProfile? FindEnvironment(Guid id, out Project? project)
    {
        foreach (var candidate in SessionProjects())
        {
            var environment = candidate.Environments.FirstOrDefault(e => e.Id == id);
            if (environment is not null)
            {
                project = candidate;
                return environment;
            }
        }
        project = null;
        return null;
    }

    /// <summary>Groupe qui contient directement l'élément (null : racine ou élément introuvable).</summary>
    public Group? ParentGroupOf(WorkspaceItem item) => item switch
    {
        Group group => AllGroups().FirstOrDefault(g => g.Groups.Contains(group)),
        Project project => AllGroups().FirstOrDefault(g => g.Projects.Contains(project)),
        _ => null,
    };

    /// <summary>Liste qui contient directement le groupe : celle de son groupe parent ou celle de la racine.</summary>
    public List<Group> SiblingsOf(Group group) => ParentGroupOf(group)?.Groups ?? Groups;

    /// <summary>Liste qui contient directement le projet : celle de son groupe ou celle de la racine.</summary>
    public List<Project> SiblingsOf(Project project) => ParentGroupOf(project)?.Projects ?? Projects;

    /// <summary>
    /// Chemin affiché d'un groupe, d'un projet ou d'une session : noms des groupes qui le contiennent, du projet d'une
    /// session, puis le sien, séparés par " / ". Une session libre est rangée sous son groupe.
    /// </summary>
    public string PathOf(WorkspaceItem item, string separator = " / ")
    {
        if (item is Session session && FindProject(session.ProjectId) is { } project)
            return PathOf(project, separator) + separator + session.Name;
        if (item is Project { FreeSessionsGroup: { } group })
            return PathOf(group, separator);
        var names = new List<string> { item.Name };
        for (var parent = ParentGroupOf(item); parent is not null; parent = ParentGroupOf(parent))
            names.Insert(0, parent.Name);
        return string.Join(separator, names);
    }

    /// <summary>Vrai si le groupe candidat est rangé dans l'ancêtre, à n'importe quelle profondeur.</summary>
    public static bool IsInside(Group candidate, Group ancestor) =>
        ancestor.Groups.Contains(candidate) || ancestor.Groups.Any(child => IsInside(candidate, child));

    private static IEnumerable<Group> Flatten(IEnumerable<Group> groups) =>
        groups.SelectMany(g => Flatten(g.Groups).Prepend(g));
}
