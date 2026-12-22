using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Storage;

namespace HAICtor.Core.ViewModels;

/// <summary>
/// Déplacements de la barre latérale : "Déplacer vers..." d'un groupe, d'un projet ou d'un environnement, "Changer le
/// dossier..." d'un projet, sessions déposées sur un autre environnement. Choix de l'arrivée et confirmations. Ce qui
/// touche aux sessions et à leurs fichiers est demandé par les événements de <paramref name="sidebar"/>.
/// </summary>
internal sealed class SidebarMoves(SidebarViewModel sidebar, WorkspaceStore store, IDialogs dialogs)
{
    private readonly Localizer _text = Localizer.Instance;

    /// <summary>
    /// Emplacements proposés par "Déplacer vers..." pour un groupe ou un projet : son groupe actuel (null : premier
    /// niveau), puis ceux où le glisser-déposer l'accepte en fin de liste. Jamais un groupe dans "Non classées".
    /// </summary>
    public List<Group?> Targets(WorkspaceItem item)
    {
        var current = store.Workspace.ParentGroupOf(item);
        return store.Workspace.AllGroups().Cast<Group?>().Prepend(null)
            .Where(g => g == current || store.CanMove(item, g) && !(item is Group && g is not null && store.IsUnclassified(g)))
            .ToList();
    }

    /// <summary>"Déplacer vers..." d'un groupe ou d'un projet : rangé en fin de liste du groupe choisi, toujours sélectionné.</summary>
    public void MoveTo(WorkspaceItem item)
    {
        var targets = Targets(item);
        var places = targets.Select(g => g is null ? _text["(top level)"] : store.Workspace.PathOf(g)).ToList();
        if (dialogs.ChoosePlace(_text["Move to..."], _text.Format("New location of \"{0}\":", item.Name), places,
                targets.IndexOf(store.Workspace.ParentGroupOf(item))) is not { } index
            || targets[index] == store.Workspace.ParentGroupOf(item))
            return;
        store.Move(item, targets[index]);
        sidebar.Rebuild(item.Id);
    }

    /// <summary>
    /// "Déplacer vers..." d'un environnement : un autre projet, avec ses sessions. Sur un autre dossier, confirmation
    /// qui cite les sessions en cours, déplacées à la pause de Claude.
    /// </summary>
    public void MoveEnvironment(EnvironmentProfile environment)
    {
        var targets = store.EnvironmentTargets(environment);
        if (targets.Count == 0 || store.Workspace.FindEnvironment(environment.Id, out var owner) is null || owner is null
            || dialogs.ChoosePlace(_text["Move to..."], _text.Format("Project that receives the environment \"{0}\":", environment.Name),
                targets.Select(p => store.Workspace.PathOf(p)).ToList(), 0) is not { } index)
            return;
        var target = targets[index];
        if (!FolderPath.AreSame(owner.Folder, target.Folder)
            && !dialogs.Confirm(_text["Move to..."], FolderChangeMessage(
                _text.Format("Move the environment \"{0}\" to the project \"{1}\"?", environment.Name, target.Name),
                owner.Folder, target.Folder, store.SessionsOf(environment).ToList())))
            return;
        if (!sidebar.RequestEnvironmentMove(new EnvironmentMove(environment, target)))
        {
            store.MoveEnvironment(environment, target);
            sidebar.Rebuild(environment.Id);
        }
    }

    /// <summary>
    /// "Changer le dossier..." d'un projet : sélecteur ouvert sur le dossier actuel (ou son parent existant), question
    /// si le dossier est déjà celui d'un autre projet, puis confirmation qui cite les sessions déplacées.
    /// </summary>
    public void ChangeFolder(Project project)
    {
        if (dialogs.ChooseFolder(_text["Project folder"], ExistingFolder(project.Folder)) is not { } folder
            || FolderPath.AreSame(folder, project.Folder))
            return;
        if (store.Workspace.AllProjects().FirstOrDefault(p => p != project && FolderPath.AreSame(p.Folder, folder)) is { } other
            && !dialogs.AskYesNo(_text["Change folder"], _text.Format(
                "The folder {0} is already the one of the project \"{1}\". Also attach \"{2}\" to this folder?", folder, other.Name, project.Name)))
            return;
        if (!dialogs.Confirm(_text["Change folder"], FolderChangeMessage(
                _text.Format("Attach the project \"{0}\" to another folder?", project.Name),
                project.Folder, folder, store.SessionsInside(project))))
            return;
        if (!sidebar.RequestFolderChange(new FolderChange(project, folder)))
        {
            store.ChangeFolder(project, folder);
            sidebar.Rebuild(project.Id);
        }
    }

    /// <summary>Dossier lui-même, ou son parent existant le plus proche ; null si aucun n'existe.</summary>
    private static string? ExistingFolder(string folder)
    {
        for (var current = folder; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if (Directory.Exists(current))
                return current;
        }
        return null;
    }

    /// <summary>Confirmation d'un changement de dossier : ancien et nouveau dossier, sessions déplacées, sessions en cours.</summary>
    private string FolderChangeMessage(string question, string oldFolder, string newFolder, IReadOnlyCollection<Session> sessions)
    {
        var lines = new List<string>
        {
            question,
            _text.Format("Old folder: {0}", oldFolder),
            _text.Format("New folder: {0}", newFolder),
            _text.Format("{0} session(s) will be moved.", sessions.Count),
        };
        var running = sessions.Where(SidebarViewModel.IsOpen).ToList();
        if (running.Count > 0)
        {
            lines.Add(_text["Running sessions:"]);
            lines.AddRange(sidebar.SessionLines(running));
            lines.Add(_text["Running sessions will be moved as soon as the agent pauses: they will stop, then resume in the new folder."]);
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Projet et environnement d'arrivée d'une session. Sur un projet : l'environnement de même nom que l'actuel, sinon le
    /// premier. Sur un groupe : ses sessions libres. Null si la cible n'en donne aucun, si c'est l'environnement actuel, ou
    /// si l'historique de la session n'est pas un .jsonl de Claude Code, seul à pouvoir suivre.
    /// </summary>
    public static (Project Project, EnvironmentProfile Environment)? SessionDestination(SessionNode session, TreeNode? target)
    {
        if (session.Session.Provider != SessionProvider.Claude)
            return null;
        var current = session.Environment;
        var destination = target switch
        {
            EnvironmentNode environment => (environment.Project, environment.Environment),
            SessionNode other => (other.Project, other.Environment),
            GroupNode group => SidebarViewModel.FreeSessionsOf(group.Group),
            ProjectNode project => project.Project.Environments
                .OrderByDescending(e => string.Equals(e.Name, current.Name, StringComparison.CurrentCultureIgnoreCase))
                .Select(e => (project.Project, e))
                .FirstOrDefault(),
            _ => default,
        };
        return destination.Item2 is null || destination.Item2 == current ? null : destination;
    }

    /// <summary>
    /// Déplace une session, ou les sessions de la sélection multiple (<paramref name="grouped"/>, citées dans la
    /// question, sélection vidée ensuite), après une seule confirmation.
    /// </summary>
    public void MoveSessions(List<(Session Session, (Project Project, EnvironmentProfile Environment) Destination)> moves, bool grouped)
    {
        var (session, (project, environment)) = moves[0];
        var lines = new List<string>
        {
            project.FreeSessionsGroup is { } group
                ? grouped
                    ? _text.Format("Move {0} sessions to the folder \"{1}\"?", moves.Count, group.Name)
                    : _text.Format("Move the session \"{0}\" to the folder \"{1}\"?", session.Name, group.Name)
                : !grouped
                    ? _text.Format("Move the session \"{0}\" to the project \"{1}\", environment \"{2}\"?",
                        session.Name, project.Name, environment.Name)
                    : moves.All(m => m.Destination.Environment == environment)
                        ? _text.Format("Move {0} sessions to the project \"{1}\", environment \"{2}\"?",
                            moves.Count, project.Name, environment.Name)
                        : _text.Format("Move {0} sessions to the project \"{1}\"?", moves.Count, project.Name),
        };
        if (grouped)
            lines.AddRange(sidebar.SessionLines(moves.Select(m => m.Session).ToList()));
        if (moves.Any(m => SidebarViewModel.IsOpen(m.Session)))
            lines.Add(_text[grouped
                ? "Running sessions will be stopped, then resumed in the new working folder and environment."
                : "The session will be stopped, then resumed in the new working folder and environment."]);
        lines.Add(_text[grouped
            ? "Their history (.jsonl files) is moved to the storage folder of the new project."
            : "Its history (.jsonl file) is moved to the storage folder of the new project."]);
        if (!dialogs.Confirm(_text[grouped ? "Move sessions" : "Move session"], string.Join(Environment.NewLine, lines)))
            return;
        if (grouped)
            sidebar.ClearMarks();
        foreach (var (moved, destination) in moves)
            sidebar.RequestSessionMove(new SessionMove(moved, destination.Project, destination.Environment));
    }
}
