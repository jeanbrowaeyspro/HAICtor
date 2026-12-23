using System.Collections.ObjectModel;
using System.Windows.Input;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Supervision;

/// <summary>Superviseur vocal vu par le mot clé.</summary>
public interface IWakeWordSupervisor
{
    bool IsActive { get; }

    /// <summary>Activé, abonnement ChatGPT connecté et sous sa limite. Sinon le mot clé garde son effet d'origine.</summary>
    bool IsAvailable { get; }

    /// <summary>Ouvre la conversation, ou la referme.</summary>
    void Toggle();
}

/// <summary>Suivi affiché, avec son annulation.</summary>
public sealed class SupervisorWatchItem(SupervisorWatch watch, Action<SupervisorWatch> cancel)
{
    public SupervisorWatch Watch => watch;

    public string Text { get; } = watch.ThenSession is { } next
        ? Localizer.Instance.Format("{0}, then {1}", watch.Session, next)
        : watch.Session;

    public ICommand CancelCommand { get; } = new RelayCommand(() => cancel(watch));
}

/// <summary>
/// Superviseur vocal : une conversation avec un petit modèle de l'abonnement ChatGPT, qui connaît les sessions par
/// <see cref="SupervisorTools"/>. Hors conversation, seule la surveillance locale (<see cref="SupervisorWatcher"/>) travaille,
/// sans appel au modèle. À appeler sur le fil de l'interface.
/// </summary>
public sealed class Supervisor : ObservableObject, IWakeWordSupervisor, IDisposable
{
    /// <summary>Lignes du journal affichées.</summary>
    public const int ShownEntries = 50;

    /// <summary>Attente de la fin des derniers mots avant de fermer à la demande du modèle.</summary>
    public static readonly TimeSpan EndDelay = TimeSpan.FromSeconds(4);

    /// <summary>Limite signalée par Codex sans heure de retour connue : nouvel essai possible après ce délai.</summary>
    public static readonly TimeSpan UnknownLimit = TimeSpan.FromMinutes(15);

    private const int ReturnWordLimit = 8;

    private readonly ISupervisorHost _host;
    private readonly SupervisorMemory _memory;
    private readonly Func<SupervisorSettings> _settings;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly Queue<string> _notices = [];
    private SupervisorTools? _tools;
    private ISupervisorVoice? _voice;
    private ITimer? _idle;
    private ITimer? _ending;
    private ITimer? _limitEnd;
    private ConversationState _state;
    private CodexPlanUsage? _plan;
    private DateTimeOffset? _reportedLimit;
    private bool? _speaker;
    private bool _handedOver;
    private bool _isSoundOff;
    private string? _message;
    private bool _isLimitShown;

    /// <param name="post">Retour sur le fil de l'interface.</param>
    public Supervisor(ISupervisorHost host, SupervisorMemory memory, Func<SupervisorSettings> settings, TimeProvider clock, Action<Action> post)
    {
        _host = host;
        _memory = memory;
        _settings = settings;
        _clock = clock;
        _post = post;
        Watcher = new SupervisorWatcher(host, memory, () => _settings().Action, () => _settings().Interrupt, clock);
        Watcher.Notice += Announce;
        Watcher.Changed += Refresh;
        ToggleCommand = new RelayCommand(Toggle);
        SilenceCommand = new RelayCommand(() => Watcher.SetSilent(!IsSilent));
        SoundCommand = new RelayCommand(() => IsSoundOff = !IsSoundOff);
        Refresh();
    }

    /// <summary>Nouvelle conversation chez le fournisseur, null s'il n'est pas installé.</summary>
    public Func<ISupervisorVoice>? CreateVoice { get; set; }

    /// <summary>Lecture d'une phrase hors conversation (Piper).</summary>
    public Action<string> Speak { get; set; } = _ => { };

    /// <summary>Appelé avant d'ouvrir le micro : ferme la conversation d'une session, un seul usage du micro à la fois.</summary>
    public Action CloseOthers { get; set; } = () => { };

    /// <summary>On peut parler, l'écoute s'est arrêtée ou la conversation a échoué : signalé par les sons de la dictée.</summary>
    public event Action<DictationCue>? Cue;

    /// <summary>Jauges reçues pendant une conversation.</summary>
    public event Action<CodexPlanUsage>? PlanUsageChanged;

    public SupervisorWatcher Watcher { get; }

    public ObservableCollection<SupervisorEntry> Journal { get; } = [];

    public ObservableCollection<SupervisorWatchItem> Watches { get; } = [];

    public bool HasWatches => Watches.Count > 0;

    public ICommand ToggleCommand { get; }

    public ICommand SilenceCommand { get; }

    public ICommand SoundCommand { get; }

    public bool IsEnabled => _settings().Enabled;

    public ConversationState State
    {
        get => _state;
        private set
        {
            var previous = _state;
            if (!SetField(ref _state, value))
                return;
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(CanToggle));
            if (value == ConversationState.Listening)
                Cue?.Invoke(DictationCue.Started);
            else if (previous == ConversationState.Listening)
                Cue?.Invoke(DictationCue.Stopped);
        }
    }

    public bool IsActive => State != ConversationState.Idle;

    public bool IsAvailable => IsEnabled && CreateVoice is not null && _plan is not null && LimitedUntil is null;

    public bool CanToggle => IsActive || IsAvailable;

    /// <summary>Annonces suspendues, évènements gardés pour le bilan.</summary>
    public bool IsSilent => _memory.IsSilent;

    /// <summary>Voix du superviseur coupée, micro inchangé.</summary>
    public bool IsSoundOff
    {
        get => _isSoundOff;
        private set
        {
            if (SetField(ref _isSoundOff, value))
                _voice?.PlaySound(!value);
        }
    }

    /// <summary>Message d'échec ou de limite, null sans message.</summary>
    public string? Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    /// <summary>Retour de l'abonnement quand sa limite de 5 h ou de la semaine est atteinte, null sinon.</summary>
    public DateTimeOffset? LimitedUntil
    {
        get
        {
            var now = _clock.GetUtcNow();
            var full = new[] { _plan?.FiveHours, _plan?.Week }.OfType<CodexGauge>().Where(gauge => gauge.UsedPercent >= 100)
                .Select(gauge => gauge.ResetsAt ?? DateTimeOffset.MaxValue).Append(_reportedLimit ?? DateTimeOffset.MinValue).Max();
            return full > now ? full : null;
        }
    }

    /// <summary>Réglages, installation ou heure de retour changés : disponibilité relue.</summary>
    public void RefreshAvailability()
    {
        if (_isLimitShown && LimitedUntil is null)
        {
            _isLimitShown = false;
            Message = null;
        }
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanToggle));
        if (!IsEnabled && IsActive)
            StopAsync().Forget();
    }

    /// <summary>Forfait ChatGPT relu, null quand le compte est déconnecté.</summary>
    public void OnPlan(CodexPlanUsage? plan)
    {
        _plan = plan;
        if (plan is null && IsActive)
            StopAsync().Forget();
        CheckLimit();
        RefreshAvailability();
    }

    /// <summary>Limite atteinte : conversation fermée, dit une seule fois avec l'heure de retour. Suivis et surveillance continuent.</summary>
    private void CheckLimit()
    {
        if (!IsEnabled || LimitedUntil is not { } until)
            return;
        if (IsActive)
            StopAsync().Forget();
        var text = until == DateTimeOffset.MaxValue ? Localizer.Instance["The ChatGPT subscription has reached its limit."]
            : Localizer.Instance.Format("The ChatGPT subscription has reached its limit, back on {0} at {1}.",
                until.ToLocalTime().ToString("dd/MM"), until.ToLocalTime().ToString("HH:mm"));
        Message = text;
        _isLimitShown = true;
        // Heure de retour passée : bouton et message remis sans attendre un relevé des jauges.
        _limitEnd?.Dispose();
        _limitEnd = until == DateTimeOffset.MaxValue ? null
            : _clock.CreateUiTimer(RefreshAvailability, until - _clock.GetUtcNow() + TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        // L'heure de retour bouge de quelques secondes d'une lecture à l'autre.
        if (_memory.AnnouncedLimit is { } announced && (announced - until).Duration() < UnknownLimit)
            return;
        _memory.AnnouncedLimit = until;
        if (!IsSilent)
            Speak(text);
    }

    public void Toggle()
    {
        if (IsActive)
            StopAsync().Forget();
        else if (IsAvailable)
            StartAsync().Forget();
    }

    public async Task StartAsync()
    {
        if (IsActive || !IsAvailable || CreateVoice is not { } create)
            return;
        Log.Info("Superviseur : conversation demandée.");
        CloseOthers();
        Message = null;
        _handedOver = false;
        _speaker = null;
        var settings = _settings();
        var tools = _tools = new SupervisorTools(_host, _memory, Watcher, () => _settings().Action, _clock);
        ISupervisorVoice? voice = null;
        State = ConversationState.Opening;
        try
        {
            voice = _voice = create();
            Follow(voice, tools);
            await voice.StartAsync(new SupervisorStart(SupervisorPrompt.Instructions(settings.Action), SupervisorPrompt.Context(tools.List(), _memory),
                SupervisorTools.Definitions, settings.Model, settings.VoiceModel));
            // Fermée pendant l'ouverture : StopAsync s'en est chargé.
            if (_voice != voice)
                return;
            if (IsSoundOff)
                voice.PlaySound(false);
            State = ConversationState.Listening;
            RestartIdle();
        }
        catch (Exception exception) when (exception is RpcException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (voice is null || _voice == voice)
                Fail(exception.Message);
        }
    }

    private void Follow(ISupervisorVoice voice, SupervisorTools tools)
    {
        void Post(Action action) => _post(() =>
        {
            if (_voice == voice)
                action();
        });
        voice.Speaking += byUser => Post(() => OnSpeaking(byUser));
        voice.Said += (byUser, text) => Post(() => OnSaid(byUser, text));
        voice.Ended += error => Post(() =>
        {
            // Pendant l'ouverture, l'erreur est rendue par StartAsync.
            if (State != ConversationState.Listening)
                return;
            if (string.IsNullOrEmpty(error))
                StopAsync().Forget();
            else
                Fail(error);
        });
        voice.LimitReached += () => Post(() =>
        {
            if (LimitedUntil is null)
                _reportedLimit = _clock.GetUtcNow() + UnknownLimit;
            CheckLimit();
            RefreshAvailability();
        });
        voice.PlanUsageChanged += usage => _post(() => PlanUsageChanged?.Invoke(usage));
        voice.Execute = call =>
        {
            var answer = new TaskCompletionSource<SupervisorAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            _post(async () =>
            {
                try
                {
                    // Conversation fermée entre-temps : aucune action ne part après coup.
                    answer.TrySetResult(_voice == voice ? await tools.ExecuteAsync(call) : new SupervisorAnswer(false, "The conversation is closed."));
                    RestartIdle();
                    Refresh();
                }
                catch (Exception exception)
                {
                    Log.Error($"Superviseur : outil {call.Tool}", exception);
                    answer.TrySetResult(new SupervisorAnswer(false, "Internal error."));
                }
            });
            return answer.Task;
        };
        tools.EndRequested += () => _ending = _clock.CreateUiTimer(() => StopAsync().Forget(), EndDelay, Timeout.InfiniteTimeSpan);
        tools.HandOverRequested += session => _post(() => HandOverAsync(session).Forget());
    }

    /// <summary>La parole passe à la session : sa conversation s'ouvre une fois le micro du superviseur rendu.</summary>
    private async Task HandOverAsync(Guid session)
    {
        await StopAsync();
        _handedOver = true;
        _host.Talk(session);
    }

    /// <summary>Phrase dite dans la conversation d'une session : "reviens au superviseur" rend la parole au superviseur.</summary>
    public void OnSessionHeard(string text)
    {
        if (!_handedOver || !IsReturn(text) || !IsAvailable)
            return;
        _handedOver = false;
        StartAsync().Forget();
    }

    /// <summary>Phrase courte qui demande le retour au superviseur, en français ou en anglais.</summary>
    public static bool IsReturn(string text)
    {
        var words = text.ToLowerInvariant().Split([' ', ',', '.', '!', '?', '-', '\'', '’'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length <= ReturnWordLimit && words.Any(word => word is "superviseur" or "supervisor")
            && words.Any(word => word is "reviens" or "revenir" or "retour" or "retourne" or "repasse" or "rends" or "back" or "return");
    }

    public async Task StopAsync()
    {
        var voice = _voice;
        _voice = null;
        DisposeTimers();
        State = ConversationState.Idle;
        Refresh();
        // Annonces qui attendaient la fin d'une phrase : dites par Piper.
        while (_notices.TryDequeue(out var notice))
            Speak(notice);
        if (voice is null)
            return;
        Log.Info("Superviseur : fin de la conversation.");
        await voice.StopAsync();
        voice.Dispose();
    }

    private void Fail(string error)
    {
        Log.Warning($"Superviseur : conversation interrompue ({error})");
        StopAsync().Forget();
        Message = Localizer.Instance.Format("The conversation with {0} stopped: {1}", Localizer.Instance["the supervisor"], error);
        Cue?.Invoke(DictationCue.Failed);
    }

    private void OnSpeaking(bool byUser)
    {
        _speaker = byUser;
        RestartIdle();
    }

    private void OnSaid(bool byUser, string text)
    {
        _speaker = null;
        _tools?.OnSaid(byUser);
        if (text.Trim() is { Length: > 0 } said)
            _memory.Add(new SupervisorEntry(_clock.GetUtcNow(), byUser ? SupervisorEntryKind.User : SupervisorEntryKind.Supervisor, said));
        RestartIdle();
        Refresh();
        // Après une phrase de l'utilisateur, la réponse passe d'abord.
        if (!byUser)
            SayNext();
    }

    /// <summary>Phrase dite d'elle-même : dans la conversation ouverte, sans parler par-dessus quelqu'un, sinon par Piper.</summary>
    public void Announce(string text)
    {
        if (IsSilent)
            return;
        if (State == ConversationState.Idle)
        {
            Speak(text);
            return;
        }
        _notices.Enqueue(text);
        if (State == ConversationState.Listening && _speaker is null)
            SayNext();
    }

    private void SayNext()
    {
        if (_voice is { } voice && _notices.TryDequeue(out var notice))
            SayAsync(voice, notice).Forget();
    }

    private async Task SayAsync(ISupervisorVoice voice, string notice)
    {
        try
        {
            await voice.SayAsync(notice);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Superviseur : annonce non dite dans la conversation ({exception.Message})");
            Speak(notice);
        }
    }

    /// <summary>Conversation refermée après une période sans parole ni outil ; la surveillance continue.</summary>
    private void RestartIdle()
    {
        _idle?.Dispose();
        _idle = null;
        if (State == ConversationState.Listening && _settings().IdleLimit is { Ticks: > 0 } limit)
            _idle = _clock.CreateUiTimer(() =>
            {
                Log.Info("Superviseur : conversation fermée, plus rien n'est dit.");
                StopAsync().Forget();
            }, limit, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Journal, suivis et mode silence relus.</summary>
    public void Refresh()
    {
        Journal.SyncTo([.. _memory.Journal.TakeLast(ShownEntries).Reverse()]);
        if (!Watches.Select(item => item.Watch).SequenceEqual(_memory.Watches))
        {
            Watches.Clear();
            foreach (var watch in _memory.Watches)
                Watches.Add(new SupervisorWatchItem(watch, Watcher.Cancel));
            OnPropertyChanged(nameof(HasWatches));
        }
        OnPropertyChanged(nameof(IsSilent));
    }

    private void DisposeTimers()
    {
        _idle?.Dispose();
        _ending?.Dispose();
        _idle = _ending = null;
    }

    public void Dispose()
    {
        DisposeTimers();
        _limitEnd?.Dispose();
        _voice?.Dispose();
        _voice = null;
    }
}
