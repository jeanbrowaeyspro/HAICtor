using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Sessions;

/// <summary>
/// Sessions Codex : modèles, forfait et sessions créées hors de HAICtor lus par un codex app-server lancé pour l'occasion,
/// nom, archivage et suppression transmis à Codex (le commun est dans SessionManager.Agents.cs).
/// </summary>
internal sealed partial class SessionManager
{
    /// <summary>Forfait ChatGPT.</summary>
    public PlanUsage<CodexPlanUsage> CodexPlan { get; } = new("Forfait ChatGPT");

    /// <summary>Seules les jauges réellement reçues sont datées dans l'historique.</summary>
    public event Action<CodexPlanUsage, DateTimeOffset>? CodexPlanRead;

    internal void SetCodexPlan(CodexPlanUsage? usage, bool partial)
    {
        CodexPlan.Set(partial ? usage?.Over(CodexPlan.Current) : usage);
        if (usage is not null)
            CodexPlanRead?.Invoke(usage, DateTimeOffset.Now);
    }

    /// <summary>Modèles, forfait et sessions de Codex, relus même quand une session Codex tourne : elle n'en voit pas d'autres.</summary>
    public BackgroundReading CodexReading => _codexReading ??= new BackgroundReading("Codex", TimeSpan.FromMinutes(5), Dispatcher,
        () => CodexPath() is not null, ReadCodexAsync);

    private BackgroundReading? _codexReading;

    /// <summary>Chemin de codex, null s'il n'est pas installé ; remplaçable pour les tests.</summary>
    internal Func<string?> CodexPath { get; init; } = () => ExternalTools.Shared.Codex;

    /// <summary>Accès à Codex ; remplaçable pour les tests.</summary>
    internal UpdateGate CodexGate { get; init; } = CodexProcess.Gate;

    /// <summary>Processus de Codex du poste, lancés par HAICtor ou non ; remplaçable pour les tests.</summary>
    internal Func<IReadOnlyList<int>> CodexProcessIds { get; init; } = CodexProcess.FindAll;

    /// <summary>Micro et liaison vocale des sessions Codex, null sans voix.</summary>
    internal Func<IVoicePeer>? CreateVoicePeer { get; init; }

    /// <summary>Phrase dite par l'utilisateur dans la conversation d'une session.</summary>
    public event Action<string>? ConversationHeard;

    /// <summary>La conversation d'une session s'ouvre : celle du superviseur doit rendre le micro.</summary>
    public event Action? ConversationOpened;

    /// <summary>Ferme la conversation des sessions, avant celle du superviseur.</summary>
    public void CloseConversations()
    {
        foreach (var conversation in Running.Select(running => running.Chat.Conversation).Where(conversation => conversation is { IsActive: true }).ToList())
            conversation!.Toggle();
    }

    private CodexSession CreateCodex(AgentSessionSetup setup)
    {
        var session = setup.Session;
        var codex = new CodexSession(setup, CreateVoicePeer);
        codex.Agent.PlanUsageChanged += update => SetCodexPlan(update, partial: true);
        // Codex n'enregistre un fil qu'à son premier message : le nom choisi avant lui est donné ensuite.
        var named = false;
        codex.Agent.TurnCompleted += (_, _) =>
        {
            if (!named && session.NameChosen && codex.Agent.Transcript.Title != session.Name)
                TellCodexAsync(session, "nom", (_, _) => codex.Agent.RenameAsync(session.Name)).Forget();
            named = true;
            ResponseFinished?.Invoke(this, EventArgs.Empty);
        };
        if (codex.Chat.Conversation is { } conversation)
        {
            conversation.Cue += cue => DictationCue?.Invoke(this, cue);
            conversation.Heard += text => ConversationHeard?.Invoke(text);
            // Une seule conversation à la fois : deux sessions se répondraient l'une à l'autre.
            conversation.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(ChatConversation.IsActive) || !conversation.IsActive)
                    return;
                ConversationOpened?.Invoke();
                foreach (var other in Running.Select(running => running.Chat.Conversation).Where(other => other is { IsActive: true } && other != conversation).ToList())
                    other!.Toggle();
            };
        }
        codex.Chat.Duplicate = message => DuplicateCodexAsync(codex, message!).Forget();
        return codex;
    }

    /// <summary>
    /// Résumé de fin de tour d'une session Codex, fait par son plus petit modèle quel que soit celui réglé pour Claude. La copie du
    /// fil ne contient pas la demande en attente : elle est ajoutée à la consigne.
    /// </summary>
    private void Summarize(CodexSession codex)
    {
        var pending = codex.Agent.Permissions.FirstOrDefault();
        SummarizeAsync(codex, (summarizer, done) => summarizer.SummarizeAsync(codex.Session.Id, codex.WaitReason, async (_, prompt, cancellation) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TurnSummarizer.RunTimeout);
            return await codex.Agent.AskOnCopyAsync(pending is null ? prompt
                : $"{prompt}\nYou are waiting for the user's answer to this request: {pending.Tool} {pending.InputJson}", timeout.Token);
        }, done)).Forget();
    }

    private async Task ReadCodexAsync()
    {
        var read = await RunCodexAsync("Lecture de Codex", async client =>
        {
            if (await client.GetAccountAsync() is null)
                return null;
            return new CodexReadings(await client.GetModelsAsync(), await client.GetPlanUsageAsync(),
                await client.GetThreadsAsync(), await client.GetThreadsAsync(archived: true));
        });
        if (read is null)
        {
            Log.Info("Codex : compte ChatGPT non connecté");
            return;
        }
        ModelCatalog.SetCodex(read.Models);
        SetCodexPlan(read.Plan, partial: false);
        if (new CodexThreadImport(_store).Apply(read.Threads, read.Archived))
            _sidebar.Rebuild();
    }

    private sealed record CodexReadings(IReadOnlyList<CodexModel> Models, CodexPlanUsage? Plan, IReadOnlyList<CodexThread> Threads,
        IReadOnlyList<CodexThread> Archived);

    /// <summary>Demande faite à un codex app-server lancé pour l'occasion, hors du fil de l'interface.</summary>
    private Task<T> RunCodexAsync<T>(string label, Func<CodexClient, Task<T>> action)
    {
        var codex = CodexPath() ?? throw new InvalidOperationException(Localizer.Instance.Format("{0} is not installed.", "Codex"));
        return Task.Run(() => CodexProcess.RunAsync(codex, label, action));
    }

    /// <summary>Changement fait dans HAICtor transmis à Codex pour le fil en cours de la session ; un échec est seulement journalisé.</summary>
    /// <param name="what">Ce qui change, pour le journal.</param>
    private async Task TellCodexAsync(Session session, string what, Func<CodexClient, string, Task> tell)
    {
        if (session.CodexThreadId is not { } thread)
            return;
        try
        {
            await (FindAgent(session) is CodexSession codex ? codex.Agent.AskAsync(client => tell(client, thread))
                : RunCodexAsync($"Codex, {what}", async client =>
                {
                    await tell(client, thread);
                    return true;
                }));
        }
        catch (Exception exception) when (BackgroundReading.IsAgentFailure(exception))
        {
            Log.Info($"Session Codex \"{session.Name}\" : {what} non transmis à Codex ({exception.Message})");
        }
    }

    private void OnCodexArchivedChanged(object? sender, Session session)
    {
        if (session.Provider == SessionProvider.Codex)
            TellCodexAsync(session, "archivage", (client, thread) => client.ArchiveAsync(thread, session.IsArchived)).Forget();
    }

    /// <summary>Sessions supprimées dans HAICtor : leurs fils le sont aussi dans Codex, parties d'avant une bascule comprises.</summary>
    private async void OnSessionsDeleted(object? sender, IReadOnlyCollection<Session> sessions)
    {
        var threads = sessions.SelectMany(session => session.CodexThreads()).Except(_store.Sessions.SelectMany(session => session.CodexThreads())).ToList();
        if (threads.Count == 0 || CodexPath() is null)
            return;
        try
        {
            await RunCodexAsync("Codex, suppression", async client =>
            {
                foreach (var thread in threads)
                    await client.DeleteAsync(thread);
                return true;
            });
        }
        catch (Exception exception) when (BackgroundReading.IsAgentFailure(exception))
        {
            // Retenues comme supprimées : elles ne reviennent pas dans l'arborescence.
            Log.Info($"Codex : session supprimée dans HAICtor seulement ({exception.Message})");
        }
    }

    /// <summary>"Dupliquer ici" : copie du fil jusqu'à la réponse au message, reprise dans une nouvelle session rangée sous elle.</summary>
    private async Task DuplicateCodexAsync(CodexSession codex, string message)
    {
        try
        {
            _sidebar.StartDuplicate(codex.Session, await codex.Agent.DuplicateAsync(message));
        }
        catch (Exception exception) when (BackgroundReading.IsAgentFailure(exception))
        {
            _dialogs.ShowError(Localizer.Instance["Duplicate here"], exception.Message);
        }
    }

    /// <summary>Session créée hors de HAICtor et jamais ouverte ici : son fil est demandé à Codex, qui n'est pas lancé pour la reprendre.</summary>
    private async Task ReadCodexThreadAsync(Session session, string thread)
    {
        try
        {
            var entries = await RunCodexAsync("Codex, historique", async client =>
            {
                var transcript = new CodexTranscript();
                transcript.Replay(await client.ReadThreadAsync(thread));
                transcript.Flush();
                return transcript.TakeReady();
            });
            if (entries.Count == 0)
                return;
            KindOf(SessionProvider.Codex).Threads.Save(thread, entries);
            RefreshHistory(session);
        }
        catch (Exception exception) when (BackgroundReading.IsAgentFailure(exception))
        {
            Log.Info($"Session Codex \"{session.Name}\" : historique non lu ({exception.Message})");
        }
    }
}
