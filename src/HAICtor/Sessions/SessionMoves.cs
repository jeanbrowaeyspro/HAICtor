using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Déplacements de sessions : vers un autre projet, projet rattaché à un autre dossier, environnement rangé dans un
/// autre projet. L'historique suit hors du fil de l'interface (fenêtre d'attente si cela dure) et aucune autre action
/// n'est faite sur la session pendant ce temps (<see cref="IsMoving"/>) : ni lancement, ni lecture de son historique.
/// </summary>
internal sealed class SessionMoves
{
    private readonly SessionManager _sessions;
    private readonly WorkspaceStore _store;
    private readonly SidebarViewModel _sidebar;
    private readonly IDialogs _dialogs;

    /// <summary>Sessions dont l'historique est en cours de déplacement.</summary>
    private readonly HashSet<Guid> _moving = [];

    /// <summary>Sessions dont le déplacement a échoué pendant cette exécution : pas de nouvel essai avant le prochain démarrage.</summary>
    private readonly HashSet<Guid> _failed = [];

    public SessionMoves(SessionManager sessions, WorkspaceStore store, SidebarViewModel sidebar, IDialogs dialogs)
    {
        _sessions = sessions;
        _store = store;
        _sidebar = sidebar;
        _dialogs = dialogs;
    }

    /// <summary>L'historique de la session est en cours de déplacement : rien d'autre ne doit la toucher.</summary>
    public bool IsMoving(Session session) => _moving.Contains(session.Id);

    /// <summary>
    /// Déplace la session vers un autre projet et un autre environnement : arrêt si elle tourne, déplacement de son
    /// historique dans le dossier de stockage du nouveau dossier de travail, puis reprise. Rien ne change si
    /// l'historique ne peut pas suivre.
    /// </summary>
    public async Task MoveAsync(Session session, Project project, EnvironmentProfile environment)
    {
        if (IsMoving(session))
            return;
        var wasActive = _sessions.Find(session) is not null;
        var source = _store.GetLaunchInfo(session);
        var target = source with
        {
            WorkingDirectory = project.Folder,
            EnvironmentVariables = environment.Variables,
        };
        _sessions.Stop(session);
        string? error;
        _moving.Add(session.Id);
        try
        {
            error = await MoveHistoryAsync(session, source, target) ?? TryUpdate(() => _store.MoveSession(session, project, environment));
        }
        finally
        {
            _moving.Remove(session.Id);
        }
        if (error is not null)
            _dialogs.ShowError(Localizer.Instance["Move session"], Localizer.Instance.Format("The session could not be moved: {0}", error));
        _sidebar.Rebuild(session.Id);
        if (wasActive)
            _sessions.Start(session);
        else
            _sessions.RefreshHistory(session);
    }

    /// <summary>
    /// Projet rattaché à un autre dossier : tout son dossier de stockage de Claude Code suit (historiques, mémoire
    /// automatique), sauf l'historique des sessions en cours, qui suivra à leur pause, et celui des sessions ouvertes
    /// hors de HAICtor. Rien n'est écrasé : ce qui ne peut pas suivre reste dans l'ancien dossier, avec un message.
    /// </summary>
    public async Task ChangeFolderAsync(Project project, string folder)
    {
        var oldFolder = project.Folder;
        var roots = project.Environments.Select(e => _sessions.ProjectsRootOf(e.Variables)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => (Root: root, Kept: KeptSessions(root, oldFolder)))
            .ToList();
        _store.ChangeFolder(project, folder);
        // Sessions dont l'historique attend de suivre : intouchables tant que le dossier de stockage se déplace.
        var waiting = _store.PendingMoves().Select(s => s.Id).Where(_moving.Add).ToList();
        IReadOnlyList<string> left;
        try
        {
            left = await InBackgroundAsync(Localizer.Instance["Change folder"],
                Localizer.Instance.Format("Moving Claude Code's files to {0}...", folder),
                () => roots.SelectMany(r => StorageFolderMover.Move(r.Root, oldFolder, r.Root, folder, r.Kept)).ToList());
        }
        finally
        {
            _moving.ExceptWith(waiting);
        }
        if (left.Count > 0)
            _dialogs.ShowError(Localizer.Instance["Change folder"], Localizer.Instance.Format(
                "These files already exist in the new folder, or are in use: they stay in the old folder.\n{0}",
                string.Join("\n", left)));
        _sidebar.Rebuild(project.Id);
        await ProcessPendingMovesAsync();
    }

    /// <summary>
    /// Environnement rangé dans un autre projet avec ses sessions. Sur un autre dossier, seuls les historiques de ses
    /// sessions suivent (à la pause de Claude pour celles en cours), pas la mémoire du projet d'origine.
    /// </summary>
    public async Task MoveEnvironmentAsync(EnvironmentProfile environment, Project target)
    {
        _store.MoveEnvironment(environment, target);
        _sidebar.Rebuild(environment.Id);
        await ProcessPendingMovesAsync();
    }

    /// <summary>
    /// Historiques à laisser dans l'ancien dossier de stockage : sessions de HAICtor qui tournent (déplacées à leur pause),
    /// et toute session ouverte ailleurs (processus de Claude Code, ou fichier écrit à l'instant hors de HAICtor).
    /// </summary>
    private IReadOnlyList<Guid> KeptSessions(string root, string folder)
    {
        var storage = TranscriptLocator.StorageFolder(root, folder);
        if (!Directory.Exists(storage))
            return [];
        var known = _store.Sessions.ToDictionary(s => s.ClaudeSessionId);
        return Directory.EnumerateFiles(storage, "*.jsonl")
            .Select(file => (File: file, Id: Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id) ? id : Guid.Empty))
            .Where(entry => entry.Id != Guid.Empty)
            .Where(entry => known.TryGetValue(entry.Id, out var session)
                ? _sessions.Find(session) is not null || _sessions.ExternalSessions.IsRunningElsewhere(entry.Id, entry.File, session.LastActiveAt)
                : _sessions.ExternalSessions.IsRunningElsewhere(entry.Id, entry.File, DateTime.MinValue))
            .Select(entry => entry.Id)
            .ToList();
    }

    /// <summary>
    /// Déplacements en attente (projet passé sur un autre dossier) : sessions arrêtées déplacées tout de suite,
    /// sessions en cours dès que Claude fait une pause, les autres prévenues par le bandeau. Au démarrage, avant
    /// toute reprise, puis après chaque changement.
    /// </summary>
    public async Task ProcessPendingMovesAsync()
    {
        foreach (var session in _store.PendingMoves())
        {
            if (_sessions.Find(session) is not { } active)
                await CompletePendingMoveAsync(session, null);
            else if (IsPaused(active))
                await CompletePendingMoveAsync(session, active);
            else
                ShowPendingMove(active);
        }
    }

    /// <summary>Pause de Claude : réponse finie, session inactive, ou question en attente ; jamais pendant qu'il travaille.</summary>
    private static bool IsPaused(ActiveSession active) =>
        !active.Chat.IsStarting
        && active.Activity.StateAt(DateTimeOffset.Now) is SessionState.Finished or SessionState.Idle or SessionState.WaitingForInput;

    /// <summary>Bandeau de la session en cours : dossier où elle sera déplacée à la prochaine pause.</summary>
    public void ShowPendingMove(ActiveSession active) => active.Controls.PendingMoveTo = TargetFolderOf(active.Session);

    /// <summary>
    /// État de la session relu : son déplacement en attente se fait à la pause de Claude, après la mise à jour en
    /// cours (arrêt puis reprise).
    /// </summary>
    public void OnStateRefreshed(ActiveSession active)
    {
        if (active.Session.PendingMoveFrom is not null && !_failed.Contains(active.Session.Id) && IsPaused(active))
            _sessions.Dispatcher.BeginInvoke(() => CompleteAtPause(active));
    }

    private async void CompleteAtPause(ActiveSession active)
    {
        if (_sessions.Find(active.Session) == active && IsPaused(active))
            await CompletePendingMoveAsync(active.Session, active);
    }

    /// <summary>"Déplacer maintenant" : arrêt immédiat après confirmation, travail en cours interrompu.</summary>
    public async Task MoveNowAsync(ActiveSession active)
    {
        var session = active.Session;
        if (_sessions.Find(session) != active || session.PendingMoveFrom is null
            || !_dialogs.Confirm(Localizer.Instance["Move now"], Localizer.Instance.Format(
                "Stop \"{0}\" now and move it to {1}? Claude's current work will be interrupted.", session.Name, TargetFolderOf(session) ?? "")))
            return;
        _failed.Remove(session.Id);
        await CompletePendingMoveAsync(session, active);
    }

    private string? TargetFolderOf(Session session) =>
        _store.Workspace.FindEnvironment(session.EnvironmentId, out var project) is not null ? project?.Folder : null;

    /// <summary>
    /// Déplace l'historique de la session vers le dossier de stockage du nouveau dossier de son projet. Session en
    /// cours : arrêtée puis reprise dans le nouveau dossier, avec ses messages en file, ou un message qui demande à
    /// Claude de reposer sa question. Échec : message, la session reste reprenable dans l'ancien dossier.
    /// </summary>
    private async Task CompletePendingMoveAsync(Session session, ActiveSession? active)
    {
        if (session.PendingMoveFrom is null || _failed.Contains(session.Id) || IsMoving(session)
            || _sessions.TryGetLaunchInfo(session) is not { } source || TargetFolderOf(session) is not { } folder)
            return;
        var target = source with { WorkingDirectory = folder };
        var askedQuestion = active?.Activity.StateAt(DateTimeOffset.Now) == SessionState.WaitingForInput;
        var unsent = active?.Chat.UnsentMessages;
        if (active is not null)
            _sessions.End(active);
        string? error;
        _moving.Add(session.Id);
        try
        {
            error = active is null && _sessions.ExternalSessions.IsRunningElsewhere(source.ClaudeSessionId, _sessions.TranscriptPath(source), session.LastActiveAt)
                ? Localizer.Instance["it is open in the Claude app or in another terminal: its history stays in the old folder"]
                : await MoveHistoryAsync(session, source, target) ?? TryUpdate(() => _store.CompleteMove(session));
        }
        finally
        {
            _moving.Remove(session.Id);
        }
        if (error is not null)
        {
            _failed.Add(session.Id);
            _dialogs.ShowError(Localizer.Instance["Move session"],
                Localizer.Instance.Format("\"{0}\" could not be moved to {1}: {2}", session.Name, folder, error));
        }
        _sidebar.Rebuild(session.Id);
        if (active is not null)
        {
            // Question perdue à l'arrêt : Claude est invité à la reposer. Sinon, rien à lui dire, il était à l'arrêt.
            var prompt = !askedQuestion ? unsent
                : error is null ? Localizer.Instance.Format(MovedQuestionPrompt, folder)
                : Localizer.Instance[RestartedQuestionPrompt];
            _sessions.Start(session, prompt);
        }
        else
            _sessions.RefreshHistory(session);
    }

    /// <summary>Message envoyé à la reprise d'une session arrêtée sur une question ou une demande d'autorisation.</summary>
    internal const string MovedQuestionPrompt =
        "This session has just been moved to {0}. Please ask your last question again, or restart the interrupted action.";

    /// <summary>Même cas quand le déplacement a échoué : la session a seulement été relancée dans l'ancien dossier.</summary>
    internal const string RestartedQuestionPrompt =
        "This session has just been restarted. Please ask your last question again, or restart the interrupted action.";

    /// <summary>
    /// Déplacement de l'historique hors du fil de l'interface (essais espacés si un fichier est encore ouvert, copie
    /// d'un disque à l'autre), fenêtre d'attente s'il dure : null s'il a réussi, sinon la raison.
    /// </summary>
    private Task<string?> MoveHistoryAsync(Session session, SessionLaunchInfo source, SessionLaunchInfo target) =>
        InBackgroundAsync(Localizer.Instance["Move session"], Localizer.Instance.Format("Moving the history of \"{0}\"...", session.Name),
            () => TryUpdate(() => _sessions.Mover.Move(source.ClaudeSessionId, _sessions.ProjectsRootOf(source.EnvironmentVariables),
                source.WorkingDirectory, _sessions.ProjectsRootOf(target.EnvironmentVariables), target.WorkingDirectory)));

    /// <summary>Travail sur les fichiers hors du fil de l'interface, avec la fenêtre d'attente s'il dure.</summary>
    private async Task<T> InBackgroundAsync<T>(string title, string message, Func<T> work)
    {
        var result = default(T)!;
        await _sessions.RunWithProgress(title, message, () => Task.Run(() => result = work()));
        return result;
    }

    /// <summary>Opération sur les fichiers : null si elle a réussi, sinon la raison (fichier verrouillé, accès refusé).</summary>
    private static string? TryUpdate(Action update)
    {
        try
        {
            update();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception.Message;
        }
    }
}
