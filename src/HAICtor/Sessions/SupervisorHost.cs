using System.Globalization;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Relay;
using HAICtor.Core.Requests;
using HAICtor.Core.Stats;
using HAICtor.Core.Storage;
using HAICtor.Core.Supervision;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Sessions de HAICtor vues et commandées par le superviseur vocal, par les mêmes chemins que l'interface et les demandes
/// des autres logiciels. Relit chaque session dont l'activité change pour la surveillance locale. Fil de l'interface.
/// </summary>
internal sealed class SupervisorHost(WorkspaceStore store, SidebarViewModel sidebar, SessionManager sessions, StatsDatabase statistics,
    Func<SessionOpenRequest, OpenedSession> open, Action bringToFront) : ISupervisorHost
{
    /// <summary>Attente d'une session relancée pour lui parler.</summary>
    private static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(60);

    /// <summary>Derniers appels d'outils relus pour les blocages et les conflits.</summary>
    private const int InspectedSteps = 20;

    private const int UsageRows = 10;

    private static readonly HashSet<string> WritingTools = ["Edit", "MultiEdit", "NotebookEdit", "Write"];

    public IReadOnlyList<SupervisedSession> Sessions() => [.. store.Sessions.Select(View)];

    public IReadOnlyList<SupervisedProject> Projects() =>
        [.. store.Workspace.AllProjects().Select(project => new SupervisedProject(project.Name, project.Folder))];

    /// <summary>Session telle que le superviseur la voit.</summary>
    public SupervisedSession View(Session session)
    {
        var chat = sessions.FindRunning(session)?.Chat;
        var state = session.ShownState();
        var card = sidebar.Dashboard.Waiting.Concat(sidebar.Dashboard.Running).Concat(sidebar.Dashboard.Finished)
            .FirstOrDefault(card => card.Session.Id == session.Id);
        return new SupervisedSession(session.Id, session.Name, store.Workspace.FindProject(session.ProjectId)?.Name ?? "",
            session.Provider.ToString(), state, card?.Since,
            chat?.Commands.LastOrDefault() is { HasResult: false } tool ? $"{tool.Tool} {tool.Summary}".Trim() : null,
            session.Summary, state == SessionState.WaitingForInput ? Pending(chat) : null, session.IsArchived,
            chat is null ? session.Provider == SessionProvider.Codex : chat.Conversation is not null);
    }

    /// <summary>Demande en attente ; null une fois sa réponse partie.</summary>
    private static PendingRequest? Pending(ChatViewModel? chat)
    {
        if (chat?.Permissions.FirstOrDefault() is { } permission)
            return new PendingRequest(permission.Request.Id, PendingKind.Permission, $"{permission.Tool} {permission.Summary}".Trim(), permission.Parameters);
        if (chat?.PendingQuestion is not { } card)
            return new PendingRequest("", PendingKind.Terminal, "", "");
        if (card.IsSending)
            return null;
        if (card.IsPlan)
            return new PendingRequest(card.Request.Id, PendingKind.Question, "Plan to approve",
                "The plan is approved on screen only. A text answer asks the agent to change it.\n" + card.Plan);
        return new PendingRequest(card.Request.Id, PendingKind.Question, string.Join(" / ", card.Questions.Select(question => question.Text)),
            string.Join('\n', card.Questions.Select(question => question.Text + "\n" +
                string.Join('\n', question.Options.Select(option => $"  - {option.Label}: {option.Description}")))));
    }

    /// <summary>Derniers appels d'outils finis d'une session.</summary>
    public IReadOnlyList<SupervisedStep> Steps(Session session)
    {
        if (sessions.FindRunning(session)?.Chat is not { } chat)
            return [];
        var folder = store.Workspace.FindProject(session.ProjectId)?.Folder ?? "";
        return [.. chat.Commands.TakeLast(InspectedSteps).Where(tool => tool.HasResult).Select(tool => new SupervisedStep(tool.ToolUseId ?? "",
            tool.Time, tool.Tool, tool.Summary, WritingTools.Contains(tool.Tool) ? FullPath(folder, tool.Summary) : null,
            tool.IsError ? Start(tool.Result ?? "") : null))];
    }

    private static string? FullPath(string folder, string path)
    {
        // Chemin raccourci pour l'affichage : il ne désigne plus un fichier.
        if (path.Length == 0 || path.EndsWith("...", StringComparison.Ordinal))
            return null;
        try
        {
            return folder.Length == 0 ? Path.GetFullPath(path) : Path.GetFullPath(path, Path.GetFullPath(folder));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string Start(string text) => text.Length > 200 ? text[..200] : text;

    public Task<IReadOnlyList<TranscriptEntry>> ReadAsync(Guid session)
    {
        var read = sessions.CurrentEntries(Find(session));
        return Task.Run(read);
    }

    public async Task<IReadOnlyList<SupervisorHit>> SearchAsync(string text)
    {
        var hits = await Task.Run(() => statistics.SearchTexts(text));
        var owners = Owners();
        var found = new List<SupervisorHit>();
        foreach (var hit in hits)
            if (Owner(owners, hit.SessionId) is { } session)
                found.Add(new SupervisorHit(session.Id, session.Name, store.Workspace.FindProject(session.ProjectId)?.Name ?? "", hit.At, hit.Excerpt));
        return found;
    }

    /// <summary>Session HAICtor de chaque identifiant d'agent, ceux d'avant un /clear ou un compactage compris.</summary>
    private Dictionary<Guid, Session> Owners()
    {
        var owners = new Dictionary<Guid, Session>();
        foreach (var session in store.Sessions)
            foreach (var id in session.EarlierClaudeSessionIds.Append(session.ClaudeSessionId))
                owners[id] = session;
        return owners;
    }

    private static Session? Owner(Dictionary<Guid, Session> owners, string agentSession) =>
        Guid.TryParse(agentSession, out var id) ? owners.GetValueOrDefault(id) : null;

    public async Task<string> UsageAsync()
    {
        var today = new DateTimeOffset(DateTime.Today);
        var rows = await Task.Run(() => statistics.Totals(UsageGrouping.Session, today));
        var owners = Owners();
        var lines = rows.GroupBy(row => row.Key).OrderByDescending(group => group.Sum(row => row.Tokens.Total)).Take(UsageRows)
            .Select(group => $"- {(Owner(owners, group.Key)?.Name ?? "session outside HAICtor")}: " +
                string.Join(", ", group.Select(row => $"{row.Model} {Thousands(row.Tokens.Total)} tokens")));
        var claude = sessions.Usage.Current(DateTimeOffset.UtcNow);
        var chatGpt = sessions.CodexPlan.Current;
        return $"""
            Tokens since midnight per session (cache included, Codex sessions are not counted, a sum of tokens is not a share of the subscription limit):
            {string.Join('\n', lines.DefaultIfEmpty("none"))}
            Subscription gauges, used part: Claude 5 h {Gauge(claude?.FiveHour?.Percent, claude?.FiveHour?.ResetsAt)}, Claude week {Gauge(claude?.SevenDay?.Percent, claude?.SevenDay?.ResetsAt)}, ChatGPT 5 h {Gauge(chatGpt?.FiveHours)}, ChatGPT week {Gauge(chatGpt?.Week)}.
            """;
    }

    private static string Thousands(long tokens) => string.Create(CultureInfo.InvariantCulture, $"{tokens / 1000.0:0.#}k");

    private static string Gauge(CodexGauge? gauge) => Gauge(gauge?.UsedPercent, gauge?.ResetsAt);

    private static string Gauge(double? percent, DateTimeOffset? resetsAt) => percent is not { } used ? "unknown"
        : string.Create(CultureInfo.InvariantCulture, $"{used:0} %") + (resetsAt is { } at ? $" (resets {at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)})" : "");

    public bool Send(Guid session, string text) => sessions.Relaunch(Find(session), text, fromInput: false);

    public bool Reply(Guid session, string requestId, string text) =>
        sessions.FindRunning(Find(session))?.Chat.TryReply(requestId, text) == true;

    public bool Prepare(Guid session, string text)
    {
        if (sessions.FindRunning(Find(session))?.Chat is not { DraftMessage: null } chat)
            return false;
        chat.SetDraft(text);
        return true;
    }

    public Guid Open(string folder, string title, string prompt, string model) =>
        open(new SessionOpenRequest(folder, title, "HAICtor", "", prompt, model)).Id;

    public bool AnswerPermission(Guid session, string requestId, bool allow)
    {
        if (sessions.FindRunning(Find(session))?.Chat.Permissions.FirstOrDefault(card => card.Request.Id == requestId) is not { } card)
            return false;
        card.Answer(allow ? PermissionChoice.Allow : PermissionChoice.Deny);
        return true;
    }

    public void Talk(Guid session) => TalkAsync(Find(session)).Forget();

    private async Task TalkAsync(Session session)
    {
        sidebar.Select(session.Id);
        bringToFront();
        if (sessions.FindRunning(session) is null && !sessions.Relaunch(session, "", fromInput: false))
            return;
        for (var waited = TimeSpan.Zero; waited < LaunchLimit; waited += TimeSpan.FromMilliseconds(250))
        {
            if (sessions.FindRunning(session)?.Chat.Conversation is { IsAvailable: true } conversation)
            {
                if (!conversation.IsActive)
                    conversation.Toggle();
                return;
            }
            await Task.Delay(250);
        }
        Log.Info("Superviseur : la session n'est pas prête à temps, conversation abandonnée.");
    }

    private Session Find(Guid id) => store.Sessions.FirstOrDefault(session => session.Id == id)
        ?? throw new InvalidOperationException("The session no longer exists.");
}
