using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;

namespace HAICtor.Sessions;

/// <summary>
/// Changement de fournisseur d'une session en cours (modèle d'un autre fournisseur choisi dans la barre) : la
/// conversation est résumée en arrière-plan par le plus petit modèle de l'agent en cours, puis le message suivant part
/// au nouvel agent précédé du résumé. Le fil d'avant reste affiché au-dessus.
/// </summary>
internal sealed partial class SessionManager
{
    /// <summary>Modèle Claude qui résume une session Claude avant le passage à un autre agent : le plus petit.</summary>
    private const string ClaudeSummaryModel = "haiku";

    /// <summary>Sessions dont le résumé avant bascule est en cours.</summary>
    private readonly HashSet<Guid> _switching = [];

    /// <summary>
    /// Sessions arrêtées relancées sur un modèle d'un autre fournisseur : modèle visé et message saisi, qui attend la
    /// bascule une fois l'agent d'avant prêt.
    /// </summary>
    private readonly Dictionary<Guid, (string Model, string? Prompt)> _switchOnReady = [];

    /// <summary>Message saisi avant la bascule, qui attend le résumé.</summary>
    private readonly Dictionary<Guid, string> _heldMessages = [];

    /// <summary>
    /// Modèle choisi d'une session déjà lancée qui appartient à un autre fournisseur, null sinon. Un modèle absent du
    /// catalogue (liste d'un agent pas encore lue) ne dit rien du fournisseur.
    /// </summary>
    private string? OtherProviderModel(Session session)
    {
        var model = _store.ChosenOptionsOf(session).Model;
        return model.Length > 0 && ModelCatalog.Models.Any(choice => choice.Value == model)
            && ModelCatalog.ProviderOf(model) != session.Provider ? model : null;
    }

    /// <summary>Agent d'avant prêt : la bascule vers le modèle choisi à l'arrêt commence.</summary>
    private void SwitchOnReady(IRunningSession running)
    {
        if (!_switchOnReady.Remove(running.Session.Id, out var wanted))
            return;
        if (wanted.Prompt is { } prompt)
            _heldMessages[running.Session.Id] = prompt;
        running.Controls.Model = wanted.Model;
        PrepareSwitchAsync(running).Forget();
    }

    private void WatchProviderSwitch(IRunningSession running) =>
        running.Controls.ProviderSwitchRequested += (_, _) => PrepareSwitchAsync(running).Forget();

    /// <summary>
    /// Session sans échange : le nouvel agent est lancé tout de suite, sans résumé, même pendant le démarrage de
    /// l'agent en cours. Sinon résumé pris dès le choix du modèle, à la fin du tour en cours. Pendant ce temps la
    /// pastille du bouton Compacter est verte et le message saisi attend ; résumé prêt, il part (ou le suivant) au
    /// nouvel agent. Retour à un modèle de l'agent en cours entre-temps : la bascule est abandonnée.
    /// </summary>
    private async Task PrepareSwitchAsync(IRunningSession running)
    {
        var session = running.Session;
        if (!_switching.Add(session.Id))
            return;
        var controls = running.Controls;
        _heldMessages.Remove(session.Id, out var held);
        bool Abandoned() => ModelCatalog.ProviderOf(controls.Model) == session.Provider;
        try
        {
            if (!HasConversation(running))
            {
                // Après le choix dans la liste déroulante, pas pendant : la barre change de session.
                _ = Dispatcher.BeginInvoke(() => CompleteSwitch(running, null, held ?? running.Chat.UnsentMessages));
                return;
            }
            controls.SwitchDot = SessionState.Running;
            running.Chat.Starting(held);
            while (FindRunning(session) == running && !IsIdle(running) && !Abandoned())
                await Task.Delay(500);
            if (FindRunning(session) != running)
                return;
            var summary = Abandoned() ? null : await SummarizeAsync(running);
            if (FindRunning(session) != running)
                return;
            if (Abandoned())
            {
                running.Chat.Ready();
                return;
            }
            if (summary is null)
            {
                controls.CancelSwitch();
                running.Chat.Ready();
                _dialogs.ShowError(Localizer.Instance["Model"],
                    Localizer.Instance["The conversation could not be summarized for the new model: the session keeps its model."]);
                return;
            }
            controls.SwitchDot = SessionState.Finished;
            var previousSwitch = running.Chat.Switch;
            running.Chat.Switch = text =>
            {
                if (Abandoned())
                {
                    running.Chat.Switch = previousSwitch;
                    return previousSwitch?.Invoke(text) == true;
                }
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith('/') || trimmed.StartsWith('!'))
                    return previousSwitch?.Invoke(text) == true;
                Dispatcher.BeginInvoke(() => CompleteSwitch(running, summary, text));
                return true;
            };
            running.Chat.Ready();
        }
        finally
        {
            _switching.Remove(session.Id);
        }
    }

    private static bool IsIdle(IRunningSession running) => running switch
    {
        ActiveSession active => active.Activity.State is SessionState.Idle or SessionState.Finished,
        AgentSession agent => agent.State == SessionState.Idle,
        _ => true,
    };

    /// <summary>
    /// La conversation a déjà un échange : sinon rien à résumer. Session Claude : une réponse dans son .jsonl (pas
    /// encore lu : supposée), ou un message envoyé depuis le lancement. Un .jsonl qui n'a que le nom de la session ne
    /// compte pas.
    /// </summary>
    private static bool HasConversation(IRunningSession running) => running switch
    {
        ActiveSession active => active.Source() is not null
            && (active.Activity.PromptSentAt is not null || active.Activity.Transcript is not { ContextTokens: null }),
        AgentSession agent => agent.HasThread,
        _ => false,
    };

    /// <summary>Résumé par le plus petit modèle du fournisseur en cours ; null sur un échec.</summary>
    private async Task<string?> SummarizeAsync(IRunningSession running)
    {
        if (running is AgentSession agent)
            return await agent.SummarizeAsync(BackgroundCompaction.SummaryRequest);
        if (running is not ActiveSession active || active.Source() is not { } source)
            return null;
        // Haiku d'abord ; conversation trop longue pour lui : le modèle par défaut de Claude Code.
        foreach (var model in new[] { ClaudeSummaryModel, null })
        {
            var result = await BackgroundClaude.RunAsync(
                BackgroundClaudeRequest.Fork(source, model, BackgroundCompaction.SummaryRequest, BackgroundCompaction.RunTimeout),
                CancellationToken.None);
            if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output))
                return result.Output.Trim();
            Log.Warning($"Résumé avant changement d'agent par {model ?? "le modèle par défaut"} en échec (code {result.ExitCode})");
        }
        return null;
    }

    /// <summary>
    /// Bascule : l'agent en cours est arrêté, sa partie retenue pour l'affichage, puis le nouvel agent est lancé avec le
    /// message précédé du résumé. Retour vers Claude : le résumé est écrit dans le .jsonl de la session comme un
    /// compactage et la conversation reprend sous le même identifiant. Vers un autre agent : nouvelle session chez lui.
    /// </summary>
    private void CompleteSwitch(IRunningSession running, string? summary, string? message)
    {
        var session = running.Session;
        var target = ModelCatalog.ProviderOf(running.Controls.Model);
        if (FindRunning(session) != running || target == session.Provider)
            return;
        var draft = running.Chat.DraftMessage;
        var part = session.Provider == SessionProvider.Claude
            ? new SessionPart(SessionProvider.Claude, session.ClaudeSessionId.ToString())
            : session.AgentSessionId is { } id ? new SessionPart(session.Provider, id) : null;
        if (part is not null && !session.Parts.Contains(part))
            session.Parts.Add(part);
        Log.Info($"Session \"{session.Name}\" : passage de {session.Provider} à {target}");
        if (running is ActiveSession active)
            End(active);
        else if (running is AgentSession agent)
            EndAgent(agent);
        _store.SetProvider(session, target);
        var prompt = summary is null || message is null ? message : BackgroundCompaction.ResumePrompt(summary, message);
        if (target != SessionProvider.Claude)
        {
            session.AgentSessionId = null;
            _store.SaveSessions();
            Start(session, prompt);
        }
        else
        {
            var info = _store.GetLaunchInfo(session);
            var transcript = TranscriptPath(info);
            if (summary is not null && File.Exists(transcript))
            {
                try
                {
                    CompactionLines.Append(transcript, summary);
                    prompt = message;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Résumé donné avec le message à la place.
                    Log.Error("Écriture du résumé dans la session Claude en échec", exception);
                }
            }
            _store.SaveSessions();
            Start(session, prompt, justStopped: true);
        }
        if (draft is not null)
            FindRunning(session)?.Chat.SetDraft(draft);
        _sidebar.Rebuild();
    }
}
