using System.Text.Json.Serialization;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Model;

public enum SessionState
{
    /// <summary>
    /// Claude Code travaille : tour en cours, démarrage avec un message à envoyer, message envoyé pas encore pris en
    /// compte, ou sous-agents et commandes de fond encore en route.
    /// </summary>
    Running,

    /// <summary>Claude Code attend la réponse de l'utilisateur à une question ou à une demande d'autorisation.</summary>
    WaitingForInput,

    /// <summary>Processus arrêté : la session reste reprenable par son identifiant.</summary>
    Ended,

    /// <summary>Claude Code a fini sa réponse et l'utilisateur ne l'a pas encore vue.</summary>
    Finished,

    /// <summary>Claude Code tourne sans rien en cours ni rien de nouveau à voir (lancée sans message, réponse déjà vue).</summary>
    Idle,
}

/// <summary>Partie d'une conversation : agent et identifiant de sa session (Claude Code ou Vibe).</summary>
public sealed record SessionPart(SessionProvider Provider, string Id);

/// <summary>Agent de code qui mène une session.</summary>
public enum SessionProvider
{
    /// <summary>Claude Code, dans un terminal piloté par HAICtor.</summary>
    Claude,

    /// <summary>Mistral Vibe, piloté par le protocole ACP (vibe-acp), sans terminal.</summary>
    Mistral,

    /// <summary>Codex (compte ChatGPT), piloté par son serveur d'application (codex app-server), sans terminal.</summary>
    Codex,
}

/// <summary>Conversation avec Claude Code, toujours rattachée à un projet et à un environnement.</summary>
public sealed class Session : WorkspaceItem
{
    /// <summary>
    /// Nom choisi par l'utilisateur dans HAICtor : le titre que Claude donne à la session ne le remplace pas. Faux pour un
    /// nom donné par HAICtor ("Session du ...") ou repris de Claude.
    /// </summary>
    public bool NameChosen { get; set; }

    /// <summary>Identifiant de session de Claude Code (--session-id au lancement, --resume à la reprise).</summary>
    public Guid ClaudeSessionId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Identifiants Claude Code des conversations d'avant les compactages en arrière-plan de la session, la plus
    /// ancienne en premier : leur fil reste affiché au-dessus de la conversation en cours. Vidée par un /clear.
    /// </summary>
    public List<Guid> EarlierClaudeSessionIds { get; set; } = [];

    public Guid ProjectId { get; set; }
    public Guid EnvironmentId { get; set; }
    public SessionState State { get; set; } = SessionState.Ended;

    /// <summary>
    /// Réponse à lire que l'activité de Claude Code ne donne pas : session arrêtée (mise en veille, arrêt) sur une
    /// réponse finie non vue, ou marquée non vue par l'utilisateur. Effacé quand la session est affichée ou qu'un
    /// message lui est envoyé.
    /// </summary>
    public bool Unread { get; set; }

    /// <summary>État montré à l'utilisateur : une session arrêtée avec une réponse à lire compte comme réponse finie.</summary>
    public SessionState ShownState() => Unread && State == SessionState.Ended ? SessionState.Finished : State;

    /// <summary>Lancer la session avec Remote Control (pilotage depuis l'application mobile).</summary>
    public bool RemoteControl { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime LastActiveAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Heure du dernier échange avec Claude (message envoyé, travail de Claude, fin de réponse), sans les
    /// démarrages ni les commandes locales ; null tant qu'elle n'est pas connue.
    /// </summary>
    public DateTimeOffset? LastExchangeAt { get; set; }

    /// <summary>Retient l'heure d'un échange si elle est plus récente que la dernière connue ; vrai si elle change.</summary>
    public bool NoteExchange(DateTimeOffset? at)
    {
        if (at is null || at <= LastExchangeAt)
            return false;
        LastExchangeAt = at;
        return true;
    }

    /// <summary>Vrai tant que Claude Code n'a jamais été lancé pour cette session.</summary>
    public bool NeverStarted { get; set; } = true;

    /// <summary>Identifiant de la session dans l'application Claude (local_...), quand elle y est inscrite ou en vient.</summary>
    public string? AppSessionId { get; set; }

    /// <summary>Agent qui mène la conversation : celui du modèle choisi, changé par une bascule vers l'autre fournisseur.</summary>
    public SessionProvider Provider { get; set; } = SessionProvider.Claude;

    /// <summary>
    /// Identifiant de la session dans Mistral Vibe (session/new, puis session/load à la reprise), null avant son premier
    /// lancement et après une bascule vers Claude (le retour vers Mistral ouvre une nouvelle session Vibe).
    /// </summary>
    public string? VibeSessionId { get; set; }

    /// <summary>
    /// Identifiant du fil dans Codex (thread/start, puis thread/resume à la reprise), null avant son premier lancement et
    /// après une bascule vers un autre agent.
    /// </summary>
    public string? CodexThreadId { get; set; }

    /// <summary>
    /// Identifiant de la conversation en cours chez un agent sans terminal (<see cref="VibeSessionId"/> ou
    /// <see cref="CodexThreadId"/> selon <see cref="Provider"/>), null pour Claude.
    /// </summary>
    [JsonIgnore]
    public string? AgentSessionId
    {
        get => Provider switch
        {
            SessionProvider.Mistral => VibeSessionId,
            SessionProvider.Codex => CodexThreadId,
            _ => null,
        };
        set
        {
            if (Provider == SessionProvider.Mistral)
                VibeSessionId = value;
            else if (Provider == SessionProvider.Codex)
                CodexThreadId = value;
        }
    }

    /// <summary>
    /// Parties de la conversation menées par un autre agent que l'actuel, la plus ancienne en premier : affichées
    /// au-dessus du fil en cours. La conversation Claude, reprise sous le même identifiant, n'y figure qu'une fois.
    /// </summary>
    public List<SessionPart> Parts { get; set; } = [];

    /// <summary>Fils de Codex qui portent la conversation : celui en cours et ceux d'avant une bascule vers un autre agent.</summary>
    public IEnumerable<string> CodexThreads() => Parts.Where(part => part.Provider == SessionProvider.Codex).Select(part => part.Id)
        .Concat(CodexThreadId is { } id ? [id] : []).Distinct();

    /// <summary>
    /// Session rangée dans la rubrique "Archivées" de la barre latérale : retirée de l'arbre sans être perdue,
    /// restaurable à sa place.
    /// </summary>
    public bool IsArchived { get; set; }

    /// <summary>
    /// Mode de permission, modèle et effort de la session (au lancement, puis dernier choix), repris à la reprise ;
    /// null tant que HAICtor ne les connaît pas.
    /// </summary>
    public SessionOptions? LaunchOptions { get; set; }

    /// <summary>
    /// Ancien dossier de travail d'une session dont le projet a changé de dossier (ou dont l'environnement a changé de
    /// projet) : son historique y est encore, elle s'y reprend tant que le déplacement n'est pas fait (à la pause de
    /// Claude, ou au démarrage suivant). Null sans déplacement en attente.
    /// </summary>
    public string? PendingMoveFrom { get; set; }

    /// <summary>
    /// Session arrêtée par le redémarrage d'une mise à jour pendant qu'elle attendait une réponse (question,
    /// autorisation) : relancée au démarrage suivant de HAICtor, Claude y est invité à reposer sa question.
    /// </summary>
    public bool AskAgainAtStartup { get; set; }

    /// <summary>
    /// Saisie du chat non envoyée à la fermeture pour une mise à jour (pièces jointes en mentions @"chemin"), remise
    /// au démarrage suivant ; null sans texte.
    /// </summary>
    public string? UnsentDraft { get; set; }

    /// <summary>
    /// Réponse libre d'une question non envoyée à la fermeture pour une mise à jour, remise dans la question reposée ou
    /// dans la saisie ; null sans texte.
    /// </summary>
    public string? UnsentAnswer { get; set; }

    /// <summary>Résumé "Fait / Reste" du dernier tour, repris par le tableau de bord ; null sans résumé.</summary>
    public TurnSummary? Summary { get; set; }
}

/// <summary>Contenu de sessions.json.</summary>
public sealed class SessionCatalog
{
    /// <summary>Version actuelle du fichier ; 2 : <see cref="Session.NameChosen"/>.</summary>
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;
    public List<Session> Sessions { get; set; } = [];

    /// <summary>Sessions de l'application Claude supprimées dans HAICtor : elles ne sont plus reprises.</summary>
    public List<string> IgnoredAppSessions { get; set; } = [];

    /// <summary>Fils de Codex dont la session a été supprimée dans HAICtor : ils ne sont plus repris.</summary>
    public List<string> IgnoredCodexThreads { get; set; } = [];

    /// <summary>Groupe qui reçoit les sessions de l'application Claude sans projet du même dossier.</summary>
    public Guid? UnclassifiedGroupId { get; set; }

    /// <summary>Sous-groupes de "Non classées" qui rangent les projets de l'application Claude par sorte de dossier.</summary>
    public Dictionary<UnclassifiedKind, Guid> UnclassifiedSubgroupIds { get; set; } = [];
}

/// <summary>Sorte de dossier d'une session de l'application Claude rangée dans un sous-groupe de "Non classées".</summary>
public enum UnclassifiedKind
{
    /// <summary>Worktree de Claude Code (dossier ...\.claude\worktrees\...).</summary>
    Worktree,

    /// <summary>Dossier de travail créé par l'application pour une session lancée sans dossier (scratch-workspaces).</summary>
    NoFolder,
}

/// <summary>Session renommée : <paramref name="Chosen"/> vrai pour un nom choisi par l'utilisateur, faux pour le titre de Claude.</summary>
public sealed record SessionRename(Session Session, string OldName, bool Chosen);

/// <summary>
/// Ce qu'il faut pour lancer Claude Code pour une session : dossier, variables, identifiant,
/// nouvelle session ou reprise, Remote Control, mode de permission, modèle et effort.
/// </summary>
public sealed record SessionLaunchInfo(
    Guid SessionId,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    Guid ClaudeSessionId,
    bool Resume,
    bool RemoteControl,
    SessionOptions? Options = null);
