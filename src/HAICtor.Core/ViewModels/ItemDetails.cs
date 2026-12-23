using System.Globalization;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Diff;
using HAICtor.Core.Localization;
using HAICtor.Core.Memory;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Ligne de la fiche : libellé et valeur, déjà traduits. La valeur peut être suivie de liens (fichiers à ouvrir,
/// session à sélectionner) ou remplacée par une liste de choix modifiable.
/// </summary>
public sealed record DetailField(string Label, string Value)
{
    public IReadOnlyList<MenuAction> Links { get; init; } = [];

    public DetailChoice? Choice { get; init; }
}

/// <summary>Liste déroulante de la fiche : le choix est appliqué dès qu'il change.</summary>
public sealed class DetailChoice(IReadOnlyList<string> options, Func<int> current, Action<int> choose) : ObservableObject
{
    public IReadOnlyList<string> Options => options;

    public int SelectedIndex
    {
        get => current();
        set
        {
            if (value < 0 || value == current())
                return;
            choose(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Relit le choix affiché après un changement fait par une autre liste.</summary>
    internal void Refresh() => OnPropertyChanged(nameof(SelectedIndex));
}

/// <summary>Rubrique de la fiche : titre, lignes et actions propres à la rubrique (environnement d'un projet).</summary>
public sealed record DetailSection(string Title, IReadOnlyList<DetailField> Fields, IReadOnlyList<MenuAction> Actions);

/// <summary>
/// Fiche d'un groupe, d'un projet ou d'un environnement, affichée dans la zone centrale à la place du terminal quand
/// l'élément est sélectionné. Données lues dans l'espace de travail et sur le disque, sans analyse coûteuse.
/// </summary>
public sealed class ItemDetails
{
    private const string InstructionFileName = "CLAUDE.md";

    private static Localizer Text => Localizer.Instance;

    private ItemDetails(TreeNode node, string path, string? folder, IReadOnlyList<DetailSection> sections)
    {
        Kind = node.Kind;
        Title = node.Name;
        Path = path;
        Folder = folder;
        FolderExists = folder is not null && Directory.Exists(folder);
        Sections = sections;
        Actions = node.MainActions;
        RenameAction = node.RenameAction;
        MoveToAction = node.MoveToAction;
        ChangeFolderAction = node.OwningProject?.ChangeFolderAction;
    }

    public NodeKind Kind { get; }

    public string Title { get; }

    /// <summary>Chemin dans l'arborescence : groupes puis élément, séparés par " / ".</summary>
    public string Path { get; }

    /// <summary>Dossier du projet (null pour un groupe), ouvrable dans l'explorateur s'il existe.</summary>
    public string? Folder { get; }

    public bool FolderExists { get; }

    public IReadOnlyList<DetailSection> Sections { get; }

    /// <summary>Actions principales de l'élément, les mêmes que celles de son menu dans l'arborescence.</summary>
    public IReadOnlyList<MenuAction> Actions { get; }

    /// <summary>Crayon du titre (et F2) ; null pour "Non classées".</summary>
    public MenuAction? RenameAction { get; }

    /// <summary>"Déplacer vers..." sous le chemin ; null quand l'élément ne peut aller nulle part.</summary>
    public MenuAction? MoveToAction { get; }

    /// <summary>"Changer le dossier..." à côté de "Ouvrir le dossier" : celui du projet de l'élément.</summary>
    public MenuAction? ChangeFolderAction { get; }

    /// <summary>Fiche du noeud sélectionné ; null pour une session (la zone centrale affiche son terminal).</summary>
    internal static ItemDetails? For(TreeNode? node, WorkspaceStore store, SidebarViewModel sidebar) => node switch
    {
        GroupNode group => ForGroup(group, store),
        ProjectNode project => ForProject(project, store, sidebar),
        EnvironmentNode environment => ForEnvironment(environment, store, sidebar),
        _ => null,
    };

    private static ItemDetails ForGroup(GroupNode node, WorkspaceStore store)
    {
        var group = node.Group;
        var contents = group.Groups.Select(g => new DetailField(Text["Folder"], g.Name))
            .Concat(group.Projects.Select(p => new DetailField(p.Name, p.Folder)))
            .Append(new DetailField(Text["Sessions"], SessionCountText(store.SessionsShownInside(group))))
            .ToList();
        return new ItemDetails(node, store.Workspace.PathOf(group), null, [new DetailSection(Text["Contents"], contents, [])]);
    }

    /// <summary>
    /// Projet : sa rubrique, puis une rubrique par environnement. Un environnement unique n'a pas de noeud : ses
    /// actions sont celles du projet. Sinon chaque rubrique porte les actions de son noeud.
    /// </summary>
    private static ItemDetails ForProject(ProjectNode node, WorkspaceStore store, SidebarViewModel sidebar)
    {
        var project = node.Project;
        var sections = new List<DetailSection> { ProjectSection(project, store, sidebar) };
        if (node.SingleEnvironment is { } single)
            sections.Add(EnvironmentSection(single, store, sidebar, []));
        else
            sections.AddRange(node.Children.OfType<EnvironmentNode>()
                .Select(e => EnvironmentSection(e.Environment, store, sidebar, e.MainActions)));
        return new ItemDetails(node, store.Workspace.PathOf(project), project.Folder, sections);
    }

    private static ItemDetails ForEnvironment(EnvironmentNode node, WorkspaceStore store, SidebarViewModel sidebar)
    {
        var project = node.Project;
        return new ItemDetails(node, $"{store.Workspace.PathOf(project)} / {node.Name}", project.Folder,
            [EnvironmentSection(node.Environment, store, sidebar, []), ProjectSection(project, store, sidebar)]);
    }

    private static DetailSection ProjectSection(Project project, WorkspaceStore store, SidebarViewModel sidebar)
    {
        var files = MemoryScope.ForProject(project.Folder, TranscriptLocator.ProjectsRoot()).ListFiles();
        return new DetailSection(Text.Format("Project: {0}", project.Name),
        [
            new(Text["Project folder"], Directory.Exists(project.Folder)
                ? project.Folder
                : Text.Format("{0} (folder not found)", project.Folder)),
            InstructionFiles(project, files, sidebar),
            PermissionsField(project, sidebar),
            new(Text["Git branch"], GitBranchReader.Read(project.Folder) ?? Text["No Git repository"]),
            .. SessionFields(store.SessionsShownInside(project), sidebar),
        ], []);
    }

    /// <summary>Nombre de règles des trois fichiers de réglages, lien vers l'éditeur des permissions.</summary>
    private static DetailField PermissionsField(Project project, SidebarViewModel sidebar)
    {
        var lists = ClaudeSettings.Files(TranscriptLocator.ConfigDirectory(), project.Folder).Select(PermissionLists.Read).ToList();
        int Count(int index) => lists.Sum(list => list[index].Count);
        return new(Text["Claude Code permissions"], Text.Format("{0} allowed, {1} asked, {2} denied", Count(0), Count(1), Count(2)))
        {
            Links = [new MenuAction(Text["Edit"], () => sidebar.EditPermissions(project.Folder))],
        };
    }

    /// <summary>
    /// Fichiers d'instructions, chacun ouvert dans l'éditeur par son lien. Aucun : lien "Créer CLAUDE.md", qui crée
    /// le fichier vide dans le dossier du projet (s'il existe) et l'ouvre.
    /// </summary>
    private static DetailField InstructionFiles(Project project, IReadOnlyList<MemoryFile> files, SidebarViewModel sidebar)
    {
        if (files.Count > 0)
            return new(Text["Instruction files"], "")
            {
                Links = files.Select(f => new MenuAction(f.Label, () => sidebar.RequestOpen(f.Path))).ToList(),
            };
        return new(Text["Instruction files"], Text["No file"])
        {
            Links = Directory.Exists(project.Folder)
                ? [new MenuAction(Text.Format("Create {0}", InstructionFileName), () =>
                {
                    var file = System.IO.Path.Combine(project.Folder, InstructionFileName);
                    if (!File.Exists(file))
                        File.WriteAllText(file, "");
                    sidebar.RequestOpen(file);
                    sidebar.RefreshDetails();
                })]
                : [],
        };
    }

    private static DetailSection EnvironmentSection(EnvironmentProfile environment, WorkspaceStore store,
        SidebarViewModel sidebar, IReadOnlyList<MenuAction> actions)
    {
        var choices = new List<DetailChoice>();
        DetailField Choice<T>(string label, IReadOnlyList<SessionChoice<T>> list, Func<SessionOptions, T> get,
            Func<SessionOptions, T, SessionOptions> set)
        {
            var choice = LaunchChoice(environment, store, list, get, set, () => choices.ForEach(c => c.Refresh()));
            choices.Add(choice);
            return new(label, "") { Choice = choice };
        }

        return new DetailSection(Text.Format("Environment: {0}", environment.Name),
        [
            new(Text["Type"], Text[environment.Kind.ToString()]),
            Choice(Text["Permission mode"], SessionCommands.PermissionModes, o => o.PermissionMode, (o, v) => o with { PermissionMode = v }),
            Choice(Text["Model"], ModelCatalog.SettingChoices(store.LaunchOptionsOf(environment).Model), o => o.Model, (o, v) => o with { Model = v }),
            Choice(Text["Effort"], SessionCommands.Efforts, o => o.Effort, (o, v) => o with { Effort = v }),
            new(Text["Variables"], environment.Variables.Count == 0
                ? Text["No variable"]
                : EnvironmentVariablesText.Format(environment.Variables)),
            .. SessionFields(store.SessionsOf(environment).ToList(), sidebar),
        ], actions);
    }

    /// <summary>
    /// Réglage de lancement de l'environnement : "Réglage général" en tête (remet tous ses réglages à ceux des
    /// Paramètres), puis les choix connus. Un choix concret part des réglages actuels de l'environnement, ou du
    /// réglage général s'il n'en a pas. Valeur inconnue de la liste : ajoutée telle quelle à la fin.
    /// </summary>
    private static DetailChoice LaunchChoice<T>(EnvironmentProfile environment, WorkspaceStore store,
        IReadOnlyList<SessionChoice<T>> list, Func<SessionOptions, T> get, Func<SessionOptions, T, SessionOptions> set,
        Action refreshAll)
    {
        var values = list.Select(c => c.Value).ToList();
        var options = list.Select(c => Text[c.Label]).ToList();
        if (environment.LaunchOptions is { } own && !values.Contains(get(own)))
        {
            values.Add(get(own));
            options.Add(get(own)?.ToString() ?? "");
        }
        options.Insert(0, Text.Format("General setting ({0})", Label(list, get(store.DefaultLaunchOptions()))));
        return new DetailChoice(options,
            () => environment.LaunchOptions is { } current ? values.IndexOf(get(current)) + 1 : 0,
            index =>
            {
                store.SetEnvironmentOptions(environment, index == 0
                    ? null
                    : set(store.LaunchOptionsOf(environment), values[index - 1]));
                refreshAll();
            });
    }

    /// <summary>Nombre de sessions (dont en cours) et la dernière active, lien qui la sélectionne.</summary>
    private static IEnumerable<DetailField> SessionFields(IReadOnlyCollection<Session> sessions, SidebarViewModel sidebar)
    {
        yield return new(Text["Sessions"], SessionCountText(sessions));
        if (sessions.MaxBy(s => s.LastActiveAt) is { } latest)
            yield return new(Text["Latest session"], "")
            {
                Links =
                [
                    new MenuAction(
                        $"{latest.Name} · {latest.LastActiveAt.ToString("g", CultureInfo.CurrentCulture)} · {SessionNode.StateText(latest.State)}",
                        () => sidebar.Select(latest.Id)),
                ],
            };
    }

    private static string SessionCountText(IReadOnlyCollection<Session> sessions)
    {
        if (sessions.Count == 0)
            return Text["No session"];
        var running = sessions.Count(s => s.State != SessionState.Ended);
        return running == 0
            ? sessions.Count.ToString(CultureInfo.CurrentCulture)
            : Text.Format("{0} ({1} running)", sessions.Count, running);
    }

    /// <summary>Libellé traduit d'un choix de lancement ; valeur inconnue de la liste : affichée telle quelle.</summary>
    private static string Label<T>(IReadOnlyList<SessionChoice<T>> choices, T value) =>
        choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value)) is { } choice
            ? Text[choice.Label]
            : value?.ToString() ?? "";
}
