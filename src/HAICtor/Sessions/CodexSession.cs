using HAICtor.Core.Diagnostics;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Sessions;
using HAICtor.Dialogs;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>Session Codex en cours : codex app-server piloté sans fenêtre, avec le compte ChatGPT de l'utilisateur.</summary>
internal sealed class CodexSession : AgentSession
{
    private readonly bool _hasVoice;

    /// <param name="createPeer">Micro et liaison vocale de la dictée et de la conversation, null sans voix.</param>
    public CodexSession(AgentSessionSetup setup, Func<IVoicePeer>? createPeer) : base(setup)
    {
        _hasVoice = createPeer is not null;
        var model = ModelCatalog.ProviderOf(setup.Options.Model) == SessionProvider.Codex ? setup.Options.Model : "";
        var settings = new CodexSettings(setup.Options.PermissionMode, model, ModelCatalog.NearestEffort(setup.Options.Effort, model));
        Launch(process => new CodexAgent(((CodexProcess)process).Client, setup.WorkingDirectory, settings,
            action => setup.Dispatcher.BeginInvoke(action), createPeer) { OpenPage = page => ShellLauncher.Open(page) });
        Controls.PermissionModeChoices = SessionCommands.PermissionModes;
        Agent.SettingsChanged += (_, _) => OnSettingsChanged();
    }

    /// <summary>Réglages en vigueur chez Codex vers la barre, listes d'abord : une valeur absente de sa liste ne serait pas montrée.</summary>
    private void OnSettingsChanged()
    {
        var settings = Agent.Settings;
        // Bascule demandée : les listes affichées sont celles du modèle choisi chez l'autre fournisseur.
        if (Controls.ModelBeforeSwitch is null)
        {
            Controls.ModelChoices = ModelCatalog.ChoicesFor(settings.Model);
            Controls.EffortChoices = ModelCatalog.EffortsFor(settings.Model);
        }
        Controls.SyncApplied(settings.Mode, settings.Model, settings.Effort);
    }

    public new CodexAgent Agent => (CodexAgent)base.Agent;

    protected override string AgentName => "Codex";

    protected override IVoiceConversation? Conversation => _hasVoice ? Agent.Conversation : null;

    protected override string LoginMessageKey => "Codex is not connected to your ChatGPT account.";

    protected override AgentProcess StartProcess() =>
        new CodexProcess(Setup.Executable, Setup.WorkingDirectory, Setup.Variables, Label);

    protected override TerminalLaunchSpec ConsoleSpec(IReadOnlyDictionary<string, string?> variables) =>
        new(ExternalTools.Shared.Codex ?? "codex", ["resume", Agent.SessionId!], Setup.WorkingDirectory, variables);

    protected override async Task OpenAgentAsync(string? sessionId)
    {
        try
        {
            await Agent.OpenAsync(sessionId, AboutContent.Version);
        }
        // Codex n'enregistre un fil qu'à son premier message : session ouverte puis refermée sans rien envoyer.
        catch (RpcException exception) when (sessionId is not null && !IsLoginRequired(exception) && Thread.Count == 0)
        {
            Log.Info($"{Label} : fil sans message perdu par Codex, nouveau fil ({exception.Message})");
            await Agent.OpenThreadAsync(null);
        }
    }

    protected override Task ReopenAgentAsync(AgentProcess process) =>
        Agent.ReopenAsync(((CodexProcess)process).Client, AboutContent.Version);

    protected override Task LoginAgentAsync() => Agent.LoginAsync(page => ShellLauncher.Open(page));

    protected override bool IsLoginRequired(RpcException exception) => exception.Code == CodexClient.AuthRequiredCode;

    protected override Task SubmitAsync(string text) => Agent.SendAsync(text);

    /// <summary>Codex n'a pas de commandes : les réglages passent par <see cref="ISessionOptionsTarget"/>.</summary>
    public override Task SendQuietCommandAsync(string command) => Task.CompletedTask;

    /// <summary>Une conversation vocale en cours serait coupée par l'arrêt.</summary>
    public override bool IsAtRest => base.IsAtRest && !Agent.Conversation.IsActive;

    protected override void OnEnteringTerminal()
    {
        base.OnEnteringTerminal();
        Agent.DropVoice();
    }

    public override Task SetPermissionModeAsync(PermissionMode mode) => ApplyAsync(Agent.Settings with { Mode = mode });

    public override Task SetModelAsync(string model) =>
        ApplyAsync(Agent.Settings with { Model = model, Effort = ModelCatalog.NearestEffort(Agent.Settings.Effort, model) });

    public override Task SetEffortAsync(string effort) => ApplyAsync(Agent.Settings with { Effort = effort });

    private Task ApplyAsync(CodexSettings settings) => IsDisposed || InTerminal ? Task.CompletedTask : Agent.ApplyAsync(settings);

    public override async Task<string?> SummarizeAsync(string request)
    {
        if (IsDisposed || InTerminal)
            return null;
        try
        {
            return await Agent.AskOnCopyAsync(request) is { Length: > 0 } summary ? summary : null;
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Error($"{Label} : résumé en échec", exception);
            return null;
        }
    }
}
