using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Model;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Sessions;

/// <summary>Terminal d'une session en cours : texte ou touches envoyés à Claude Code.</summary>
public interface ISessionConsole
{
    /// <summary>Envoie le texte, suivi de Entrée si <paramref name="submit"/>.</summary>
    Task SendTextAsync(string text, bool submit);

    /// <summary>Commande de Claude Code validée sans passer pour un message : la session ne paraît pas au travail.</summary>
    Task SendQuietCommandAsync(string command) => SendTextAsync(command, submit: true);
}

/// <summary>
/// Session qui change ses réglages (mode, modèle, effort) par son propre protocole, sans touches ni commandes tapées :
/// <see cref="SessionControls"/> l'appelle à la place de Maj+Tab, /model et /effort.
/// </summary>
public interface ISessionOptionsTarget
{
    Task SetPermissionModeAsync(PermissionMode mode);

    Task SetModelAsync(string model);

    Task SetEffortAsync(string effort);
}

/// <summary>
/// Mode de permission, modèle, effort et contexte d'une session en cours. Un changement de choix est envoyé à
/// Claude Code (Maj+Tab, /model, /effort), dans l'ordre, un envoi après l'autre.
/// </summary>
public sealed class SessionControls : ObservableObject
{
    private readonly ISessionConsole _console;
    private PermissionMode _permissionMode;
    private PermissionMode _sentPermissionMode;
    private DateTimeOffset? _permissionModeReadAt;
    private string _model;
    private string _effort;
    private double? _contextPercent;
    private BackgroundCompaction? _compaction;
    private bool _loginRequired;
    private DateTimeOffset? _loginReportedAt;
    private DateTimeOffset? _loginHandledAt;
    private Task _sending = Task.CompletedTask;

    /// <param name="options">Choix passés au lancement de Claude Code, donc déjà en vigueur.</param>
    public SessionControls(ISessionConsole console, SessionOptions options)
    {
        _console = console;
        _permissionMode = _sentPermissionMode = options.PermissionMode;
        _model = options.Model;
        _modelChoices = ModelCatalog.ChoicesFor(_model);
        _effort = options.Effort;
        _effortChoices = ModelCatalog.EffortsFor(_model);
        CompactCommand = new RelayCommand(Compact);
        LoginCommand = new RelayCommand(() => LoginRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>
    /// Choix d'une session arrêtée, montrés dans la barre de session : rien n'est envoyé, un choix changé vaut pour
    /// son prochain lancement (<see cref="OptionsChanged"/>), le bouton Compacter est grisé.
    /// </summary>
    public static SessionControls Stopped(SessionOptions options, SessionProvider provider = SessionProvider.Claude) =>
        new(StoppedConsole.Instance, options) { IsStopped = true, Provider = provider };

    /// <summary>Session arrêtée (<see cref="Stopped"/>).</summary>
    public bool IsStopped { get; private init; }

    /// <summary>Compactage en arrière-plan de la session ; sans lui, le bouton Compacter envoie /compact dans le terminal.</summary>
    public BackgroundCompaction? Compaction
    {
        get => _compaction;
        set
        {
            if (_compaction is { } previous)
                previous.PropertyChanged -= OnCompactionChanged;
            if (!SetField(ref _compaction, value))
                return;
            if (value is not null)
                value.PropertyChanged += OnCompactionChanged;
            OnPropertyChanged(nameof(CanCompact));
            OnPropertyChanged(nameof(CompactionDot));
        }
    }

    /// <summary>
    /// Bouton Compacter actif : grisé pour une session arrêtée, pendant le résumé en arrière-plan et une fois la
    /// bascule demandée. Résumé prêt, il fait la bascule.
    /// </summary>
    public bool CanCompact => !IsStopped && _switchDot is null && _compaction?.CanPress != false;

    /// <summary>
    /// Pastille du bouton Compacter, même aspect que celle d'une session : verte pulsée pendant le résumé, bleue
    /// résumé prêt, null sinon.
    /// </summary>
    public SessionState? CompactionDot => _switchDot ?? _compaction?.State switch
    {
        CompactionState.Running => SessionState.Running,
        CompactionState.Ready => SessionState.Finished,
        _ => null,
    };

    /// <summary>Un choix a changé (depuis HAICtor ou lu dans le fichier de la session) : à mémoriser.</summary>
    public event EventHandler? OptionsChanged;

    /// <summary>Attente entre deux appuis sur Maj+Tab, le temps que Claude Code change de mode.</summary>
    public TimeSpan KeyDelay { get; init; } = TimeSpan.FromMilliseconds(150);

    public SessionOptions Options => new() { PermissionMode = _permissionMode, Model = _model, Effort = _effort };

    public PermissionMode PermissionMode
    {
        get => _permissionMode;
        set
        {
            if (!SetField(ref _permissionMode, value))
                return;
            var steps = PermissionModes.CycleSteps(_sentPermissionMode, value);
            _sentPermissionMode = value;
            if (_console is ISessionOptionsTarget target)
                Enqueue(() => target.SetPermissionModeAsync(value));
            else
                Enqueue(async () =>
            {
                for (var step = 0; step < steps; step++)
                {
                    if (step > 0 && KeyDelay > TimeSpan.Zero)
                        await Task.Delay(KeyDelay);
                    await _console.SendTextAsync(SessionCommands.CyclePermissionModeKey, submit: false);
                }
            });
            OptionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Modèle de la session. Un modèle de l'autre fournisseur, sur une session en cours, n'est pas envoyé à l'agent :
    /// <see cref="ProviderSwitchRequested"/> fait la bascule.
    /// </summary>
    public string Model
    {
        get => _model;
        set
        {
            // Liste remplacée sous la liste déroulante : elle rend null, ce n'est pas un choix.
            if (value is null)
                return;
            if (IsStopped || ModelCatalog.ProviderOf(value) == Provider)
            {
                // Retour à un modèle de l'agent en cours : la bascule demandée est abandonnée.
                ModelBeforeSwitch = null;
                SwitchDot = null;
                SetOption(ref _model, value, SessionCommands.Model, target => target.SetModelAsync);
                EffortChoices = ModelCatalog.EffortsFor(_model);
                return;
            }
            var previous = _model;
            if (!SetField(ref _model, value))
                return;
            ModelBeforeSwitch ??= previous;
            EffortChoices = ModelCatalog.EffortsFor(_model);
            OptionsChanged?.Invoke(this, EventArgs.Empty);
            ProviderSwitchRequested?.Invoke(this, value);
        }
    }

    /// <summary>Modèle de l'agent en cours avant la demande de bascule, null sans bascule demandée.</summary>
    public string? ModelBeforeSwitch { get; private set; }

    /// <summary>Bascule abandonnée (résumé en échec) : le modèle d'avant revient, sans rien envoyer.</summary>
    public void CancelSwitch()
    {
        SwitchDot = null;
        if (ModelBeforeSwitch is not { } previous)
            return;
        ModelBeforeSwitch = null;
        if (!SetField(ref _model, previous, nameof(Model)))
            return;
        EffortChoices = ModelCatalog.EffortsFor(_model);
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pastille de la bascule vers l'autre fournisseur : verte pulsée pendant le résumé, bleue résumé prêt.</summary>
    public SessionState? SwitchDot
    {
        get => _switchDot;
        set
        {
            if (!SetField(ref _switchDot, value))
                return;
            OnPropertyChanged(nameof(CompactionDot));
            OnPropertyChanged(nameof(CanCompact));
        }
    }

    private SessionState? _switchDot;

    /// <summary>Fournisseur de l'agent en cours : un modèle de l'autre fournisseur demande une bascule.</summary>
    public SessionProvider Provider { get; init; } = SessionProvider.Claude;

    /// <summary>
    /// Agent qui reçoit le prochain message : celui de la session, ou sur une session arrêtée celui du modèle choisi
    /// pour la relance quand il est d'un autre fournisseur (la relance bascule alors d'agent).
    /// </summary>
    public SessionProvider NextProvider =>
        IsStopped && _model.Length > 0 && ModelCatalog.Models.Any(choice => choice.Value == _model) ? ModelCatalog.ProviderOf(_model) : Provider;

    /// <summary>Modèle de l'autre fournisseur choisi sur la session en cours : résumé puis bascule (SessionManager).</summary>
    public event EventHandler<string>? ProviderSwitchRequested;

    /// <summary>Liste des modèles relue (<see cref="ModelCatalog.Changed"/>), niveaux de réflexion du modèle en cours.</summary>
    public void RefreshModels()
    {
        ModelChoices = ModelCatalog.ChoicesFor(_model);
        EffortChoices = ModelCatalog.EffortsFor(_model);
    }

    public string Effort
    {
        get => _effort;
        set => SetOption(ref _effort, value ?? "", SessionCommands.Effort, target => target.SetEffortAsync);
    }

    /// <summary>Modes proposés par la barre : ceux de Claude Code, ou ceux que l'agent de la session accepte.</summary>
    public IReadOnlyList<SessionChoice<PermissionMode>> PermissionModeChoices
    {
        get => _permissionModeChoices;
        set => SetField(ref _permissionModeChoices, value);
    }

    /// <summary>Modèles proposés par la barre. Une liste identique ne remplace rien : la liste déroulante ouverte garde son choix.</summary>
    public IReadOnlyList<SessionChoice<string>> ModelChoices
    {
        get => _modelChoices;
        set
        {
            if (!_modelChoices.SequenceEqual(value))
                SetField(ref _modelChoices, value);
        }
    }

    /// <summary>Niveaux d'effort (de réflexion) proposés par la barre.</summary>
    public IReadOnlyList<SessionChoice<string>> EffortChoices
    {
        get => _effortChoices;
        set => SetField(ref _effortChoices, value);
    }

    private IReadOnlyList<SessionChoice<PermissionMode>> _permissionModeChoices = SessionCommands.PermissionModes;
    private IReadOnlyList<SessionChoice<string>> _modelChoices;
    private IReadOnlyList<SessionChoice<string>> _effortChoices;

    /// <summary>
    /// Réglages appliqués par l'agent de la session (réponse à un changement, reprise) : adoptés sans rien renvoyer.
    /// Bascule demandée : le modèle et l'effort choisis pour l'autre fournisseur restent, le modèle de l'agent en
    /// cours est seulement retenu pour un abandon.
    /// </summary>
    public void SyncApplied(PermissionMode? mode, string? model, string? effort)
    {
        var changed = false;
        if (mode is { } applied)
        {
            _sentPermissionMode = applied;
            changed |= SetField(ref _permissionMode, applied, nameof(PermissionMode));
        }
        if (ModelBeforeSwitch is not null)
        {
            ModelBeforeSwitch = model ?? ModelBeforeSwitch;
        }
        else
        {
            if (model is not null)
                changed |= SetField(ref _model, model, nameof(Model));
            if (effort is not null)
                changed |= SetField(ref _effort, effort, nameof(Effort));
        }
        if (changed)
            OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Remplissage du contexte en %, null tant qu'il n'est pas connu : mesuré par la barre d'état, sinon estimé
    /// d'après l'historique. Seul le remplissage mesuré déclenche le compactage automatique (SessionManager).
    /// </summary>
    public double? ContextPercent
    {
        get => _contextPercent;
        set => SetField(ref _contextPercent, value);
    }

    /// <summary>Message du bandeau de connexion (clé de traduction), propre à l'agent de la session.</summary>
    public string LoginMessageKey { get; init; } = "Claude Code is not connected to your account, or the connection has expired.";

    public string LoginMessage => Localization.Localizer.Instance[LoginMessageKey];

    /// <summary>Heure du dernier échange de la session (<see cref="HAICtor.Core.Model.Session.LastExchangeAt"/>), null si elle n'est pas connue.</summary>
    public DateTimeOffset? LastExchangeAt
    {
        get => _lastExchangeAt;
        set => SetField(ref _lastExchangeAt, value);
    }

    /// <summary>L'agent travaille (tour en cours, travail de fond).</summary>
    public bool IsWorking
    {
        get => _isWorking;
        set => SetField(ref _isWorking, value);
    }

    private DateTimeOffset? _lastExchangeAt;
    private bool _isWorking;

    /// <summary>Lance le compactage en arrière-plan, ou envoie /compact s'il n'y en a pas.</summary>
    public ICommand CompactCommand { get; }

    /// <summary>Claude Code n'est pas connecté à son compte ou sa connexion a expiré : bandeau "Se connecter".</summary>
    public bool LoginRequired
    {
        get => _loginRequired;
        private set => SetField(ref _loginRequired, value);
    }

    /// <summary>Bouton "Se connecter" du bandeau.</summary>
    public ICommand LoginCommand { get; }

    /// <summary>L'utilisateur demande à connecter Claude Code.</summary>
    public event EventHandler? LoginRequested;

    /// <summary>
    /// Dossier où la session sera déplacée à la prochaine pause de l'agent (projet passé sur un autre dossier), null
    /// sans déplacement en attente : bandeau avec "Déplacer maintenant".
    /// </summary>
    public string? PendingMoveTo
    {
        get => _pendingMoveTo;
        set
        {
            if (!SetField(ref _pendingMoveTo, value))
                return;
            OnPropertyChanged(nameof(HasPendingMove));
            OnPropertyChanged(nameof(PendingMoveMessage));
        }
    }

    public bool HasPendingMove => _pendingMoveTo is not null;

    private string? _pendingMoveTo;

    public string PendingMoveMessage => _pendingMoveTo is null
        ? ""
        : Localization.Localizer.Instance.Format("This session will be moved to {0} at the agent's next pause.", _pendingMoveTo);

    /// <summary>Bouton "Déplacer maintenant" du bandeau.</summary>
    public ICommand MoveNowCommand => _moveNowCommand ??= new RelayCommand(() => MoveNowRequested?.Invoke(this, EventArgs.Empty));

    private ICommand? _moveNowCommand;

    /// <summary>L'utilisateur demande à déplacer la session sans attendre la pause de Claude.</summary>
    public event EventHandler? MoveNowRequested;

    /// <summary>Maj+Tab dans la saisie du chat : mode de permission suivant, comme dans le terminal.</summary>
    public void CyclePermissionMode()
    {
        if (ReferenceEquals(_permissionModeChoices, SessionCommands.PermissionModes))
        {
            PermissionMode = PermissionModes.Next(PermissionMode);
            return;
        }
        var modes = _permissionModeChoices.Select(choice => choice.Value).ToList();
        if (modes.Count > 0)
            PermissionMode = modes[(modes.IndexOf(PermissionMode) + 1) % modes.Count];
    }

    /// <summary>Message de connexion vu dans le terminal à <paramref name="at"/>.</summary>
    public void ReportLoginRequired(DateTimeOffset at)
    {
        _loginReportedAt = at;
        LoginRequired = true;
    }

    /// <summary>Connexion faite à <paramref name="at"/> : le bandeau disparaît, une erreur plus ancienne ne le rappelle pas.</summary>
    public void ReportLoggedIn(DateTimeOffset at)
    {
        _loginHandledAt = at;
        LoginRequired = false;
    }

    /// <summary>
    /// État lu dans le fichier de la session (ligne de <paramref name="at"/>) : une erreur de connexion postérieure à
    /// la dernière connexion affiche le bandeau, une réponse postérieure au message du terminal l'efface.
    /// </summary>
    public void SyncLogin(bool required, DateTimeOffset? at)
    {
        if (required)
        {
            if (_loginHandledAt is null || at > _loginHandledAt)
                LoginRequired = true;
        }
        else if (_loginReportedAt is null || at > _loginReportedAt)
        {
            LoginRequired = false;
        }
    }

    /// <summary>Envois en cours (pour attendre leur fin).</summary>
    public Task Sending => _sending;

    /// <summary>
    /// Mode lu dans le fichier de la session, adopté sans rien envoyer s'il vient d'une ligne nouvelle
    /// (changé par Maj+Tab dans le terminal) : une ligne déjà vue ne défait pas un choix plus récent fait dans HAICtor.
    /// </summary>
    public void SyncPermissionMode(string? name, DateTimeOffset? at)
    {
        if (at is null || at == _permissionModeReadAt || PermissionModes.Parse(name) is not { } mode)
            return;
        _permissionModeReadAt = at;
        _sentPermissionMode = mode;
        if (SetField(ref _permissionMode, mode, nameof(PermissionMode)))
            OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetOption(ref string field, string value, Func<string, string> command,
        Func<ISessionOptionsTarget, Func<string, Task>> set, [CallerMemberName] string? name = null)
    {
        if (!SetField(ref field, value, name))
            return;
        if (_console is ISessionOptionsTarget target)
            Enqueue(() => set(target)(value));
        else
            SendCommand(command(value));
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Compact()
    {
        if (_compaction is { State: CompactionState.Ready } ready)
            ready.RequestSwitch();
        else if (_compaction is { } compaction)
            compaction.StartAsync().Forget();
        else
            Send(SessionCommands.Compact, submit: true);
    }

    /// <summary>
    /// Commande de Claude Code validée (/model, /effort, /rename...), envoyée après celles déjà en file, sans
    /// passer pour un message.
    /// </summary>
    public void SendCommand(string command) => Enqueue(() => _console.SendQuietCommandAsync(command));

    private void Send(string text, bool submit) => Enqueue(() => _console.SendTextAsync(text, submit));

    private void OnCompactionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackgroundCompaction.CanPress))
            OnPropertyChanged(nameof(CanCompact));
        else if (e.PropertyName == nameof(BackgroundCompaction.State))
            OnPropertyChanged(nameof(CompactionDot));
    }

    private void Enqueue(Func<Task> send)
    {
        var previous = _sending;
        _sending = Run();

        async Task Run()
        {
            await previous;
            try
            {
                await send();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException
                                                  or Providers.Acp.AcpException)
            {
                // Terminal fermé entre-temps, ou réglage refusé par l'agent : l'envoi n'a plus lieu d'être, les suivants partent.
            }
        }
    }

    /// <summary>Terminal d'une session arrêtée : rien à envoyer.</summary>
    private sealed class StoppedConsole : ISessionConsole
    {
        public static readonly StoppedConsole Instance = new();

        public Task SendTextAsync(string text, bool submit) => Task.CompletedTask;
    }
}
