using HAICtor.Core.Diagnostics;
using HAICtor.Core.Model;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Sessions;
using HAICtor.Dialogs;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>
/// Session Mistral Vibe en cours : vibe-acp piloté par ACP. La barre de session propose les modes, modèles et niveaux de
/// réflexion que Vibe accepte.
/// </summary>
internal sealed class VibeSession : AgentSession
{
    private int _suggestionVersion;
    private bool _leaving;

    public VibeSession(AgentSessionSetup setup) : base(setup)
    {
        Launch(process => new VibeAgent(((VibeProcess)process).Client, setup.WorkingDirectory,
            action => setup.Dispatcher.BeginInvoke(action), imageDirectory: setup.PastedImages?.Directory));
        Agent.OptionsChanged += (_, _) => OnOptionsChanged();
    }

    /// <summary>Réglage "Suggérer le prochain message des sessions Mistral" : un prompt de plus sur le forfait à chaque tour.</summary>
    public Func<bool> Suggests { get; init; } = () => false;

    public new VibeAgent Agent => (VibeAgent)base.Agent;

    protected override string AgentName => "Mistral Vibe";

    protected override string LoginMessageKey => "Mistral Vibe is not connected to your Mistral account.";

    /// <summary>Quota du forfait relu après un tour.</summary>
    public event EventHandler<VibePlanUsage?>? PlanUsageChanged;

    protected override AgentProcess StartProcess() =>
        // Dictée activée pour les seules sessions de HAICtor, sans toucher à la configuration de Vibe.
        new VibeProcess(Setup.Executable, Setup.WorkingDirectory,
            new Dictionary<string, string>(Setup.Variables) { ["VIBE_VOICE_MODE_ENABLED"] = "true" }, Label);

    protected override TerminalLaunchSpec ConsoleSpec(IReadOnlyDictionary<string, string?> variables) =>
        new(Core.Prerequisites.ExternalTools.Shared.Vibe ?? "vibe", ["--resume", Agent.SessionId!], Setup.WorkingDirectory, variables);

    protected override Task OpenAgentAsync(string? sessionId) => Agent.OpenAsync(sessionId, AboutContent.Version);

    protected override Task ReopenAgentAsync(AgentProcess process) =>
        Agent.ReopenAsync(((VibeProcess)process).Client, AboutContent.Version);

    protected override Task LoginAgentAsync() => Agent.LoginAsync();

    protected override bool IsLoginRequired(RpcException exception) => exception.Code == AcpClient.AuthRequiredCode;

    protected override void OnOpened() => RefreshPlanUsageAsync().Forget();

    protected override async Task SubmitAsync(string text)
    {
        var suggestionVersion = Interlocked.Increment(ref _suggestionVersion);
        ShowSuggestion(suggestionVersion, null);
        var stop = await Agent.PromptAsync(text);
        await RefreshPlanUsageAsync();
        if (stop == "end_turn" && Suggests())
            RefreshSuggestionAsync(suggestionVersion).Forget();
    }

    public override Task SendQuietCommandAsync(string command) =>
        IsDisposed || InTerminal ? Task.CompletedTask : Agent.QuietCommandAsync(command);

    public override Task SetPermissionModeAsync(PermissionMode mode)
    {
        var available = Agent.Options.FirstOrDefault(option => option.Id == VibeModes.ConfigId)?.Choices.Select(c => c.Value).ToList() ?? [];
        // Chaque choix est transmis, y compris pendant un tour : l'agent le garde et l'envoie à la pause suivante
        // (VibeAgent.SetOptionAsync), un retour au mode en vigueur annulant un choix en attente.
        return VibeModes.Choose(mode, available) is { } value ? SetAsync(VibeModes.ConfigId, value) : Task.CompletedTask;
    }

    public override Task SetModelAsync(string model)
    {
        if (_leaving)
            return Task.CompletedTask;
        return SetChoiceAsync(VibeAgent.ModelConfigId, model);
    }

    /// <summary>
    /// Résumé de la conversation par le plus petit modèle Mistral, sans rien montrer dans le fil, avant le passage à
    /// l'autre fournisseur : la barre ne suit pas les choix de Vibe pendant ce temps. Null sur un échec. Le modèle
    /// d'avant revient dans tous les cas.
    /// </summary>
    public override async Task<string?> SummarizeAsync(string request)
    {
        if (IsDisposed || InTerminal)
            return null;
        _leaving = true;
        string? summary = null;
        try
        {
            if (ModelCatalog.SmallestMistral() is { } smallest)
                await SetChoiceAsync(VibeAgent.ModelConfigId, smallest);
            var reply = await Agent.QuietCommandAsync(request);
            summary = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Error($"{Label} : résumé en échec", exception);
        }
        // Modèle d'avant remis, ou le modèle Mistral choisi pendant le résumé (bascule abandonnée).
        if ((Controls.ModelBeforeSwitch ?? Controls.Model) is { Length: > 0 } back && !IsDisposed)
        {
            try
            {
                await SetChoiceAsync(VibeAgent.ModelConfigId, back);
            }
            catch (Exception exception) when (exception is RpcException or IOException)
            {
                Log.Info($"{Label} : modèle d'avant le résumé non remis ({exception.Message})");
            }
        }
        _leaving = false;
        if (!IsDisposed)
            OnOptionsChanged();
        return summary;
    }

    public override Task SetEffortAsync(string effort) => SetChoiceAsync(VibeAgent.ThinkingConfigId, effort);

    private async Task RefreshPlanUsageAsync()
    {
        if (IsDisposed || InTerminal)
            return;
        try
        {
            var usage = await Agent.RefreshPlanUsageAsync();
            PlanUsageChanged?.Invoke(this, usage);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"{Label} : quota du forfait non lu ({exception.Message})");
        }
    }

    /// <summary>Suggestion du prochain message, calculée sans attendre dans la session temporaire de <see cref="VibeAgent"/>.</summary>
    private async Task RefreshSuggestionAsync(int version)
    {
        if (IsDisposed || InTerminal || version != Volatile.Read(ref _suggestionVersion))
            return;
        try
        {
            var request = await Dispatcher.InvokeAsync(() => !IsDisposed && !InTerminal
                && version == Volatile.Read(ref _suggestionVersion) ? VibePromptSuggestion.Request(Thread) : null);
            if (request is null)
                return;
            var suggestion = VibePromptSuggestion.Clean(await Agent.SuggestAsync(request));
            ShowSuggestion(version, suggestion);
        }
        // Session fermée pendant le calcul : client disposé (ObjectDisposedException) ou demande annulée.
        catch (Exception exception) when (exception is RpcException or IOException or InvalidOperationException
                                              || (IsDisposed && exception is OperationCanceledException))
        {
            if (!IsDisposed)
                Log.Info($"{Label} : suggestion non générée ({exception.Message})");
        }
    }

    /// <summary>Affiche une suggestion seulement si le tour qui l'a produite est toujours le dernier.</summary>
    private void ShowSuggestion(int version, string? suggestion) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsDisposed && version == Volatile.Read(ref _suggestionVersion))
            Chat.SetSuggestion(suggestion);
    });

    /// <summary>Mode, modèle et réflexion voulus, envoyés seulement s'ils existent dans Vibe et diffèrent de l'actuel.</summary>
    protected override async Task ApplyWantedAsync()
    {
        try
        {
            if (VibeModes.FromVibe(Current(VibeModes.ConfigId)) != Setup.Options.PermissionMode)
                await SetPermissionModeAsync(Setup.Options.PermissionMode);
            await SetChoiceAsync(VibeAgent.ModelConfigId, Setup.Options.Model);
            await SetChoiceAsync(VibeAgent.ThinkingConfigId, ModelCatalog.NearestEffort(Setup.Options.Effort, Current(VibeAgent.ModelConfigId)));
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"{Label} : réglages non appliqués ({exception.Message})");
        }
    }

    /// <summary>
    /// Valeur proposée par Vibe envoyée si elle diffère de l'actuelle, ou si un autre choix de ce réglage attend la
    /// pause suivante (un retour à la valeur en vigueur pendant un tour l'annule, <see cref="VibeAgent.SetOptionAsync"/>).
    /// </summary>
    private Task SetChoiceAsync(string configId, string value)
    {
        var option = Agent.Options.FirstOrDefault(o => o.Id == configId);
        return option is not null && value.Length > 0 && option.Choices.Any(c => c.Value == value)
               && (value != option.Current || Agent.IsPending(configId))
            ? SetAsync(configId, value)
            : Task.CompletedTask;
    }

    private async Task SetAsync(string configId, string value)
    {
        if (!IsDisposed && !InTerminal)
            await Agent.SetOptionAsync(configId, value);
    }

    private string? Current(string configId) => Agent.Options.FirstOrDefault(option => option.Id == configId)?.Current;

    /// <summary>Réglages appliqués par Vibe vers la barre : listes proposées et valeurs en cours.</summary>
    private void OnOptionsChanged()
    {
        if (_leaving)
            return;
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeModes.ConfigId) is { } mode)
            Controls.PermissionModeChoices = VibeModes.Offered(mode.Choices.Select(c => c.Value))
                .Select(m => SessionCommands.PermissionModes.First(choice => choice.Value == m)).ToList();
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeAgent.ModelConfigId) is { } model)
        {
            ModelCatalog.SetMistral(model.Choices);
            Controls.ModelChoices = ModelCatalog.ChoicesFor(Controls.Model);
        }
        // Bascule demandée : les niveaux affichés sont ceux du modèle choisi chez l'autre fournisseur.
        if (Controls.ModelBeforeSwitch is null && Agent.Options.FirstOrDefault(o => o.Id == VibeAgent.ThinkingConfigId) is { } thinking)
            Controls.EffortChoices = thinking.Choices.Select(c => new SessionChoice<string>(c.Value, c.Name)).ToList();
        Controls.SyncApplied(VibeModes.FromVibe(Current(VibeModes.ConfigId)), Current(VibeAgent.ModelConfigId),
            Current(VibeAgent.ThinkingConfigId));
    }

    public override void Dispose()
    {
        Interlocked.Increment(ref _suggestionVersion);
        base.Dispose();
    }
}
