using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Chat;

/// <summary>État de la dictée montré par le bouton micro.</summary>
public enum DictationState
{
    /// <summary>Au repos.</summary>
    Idle,

    /// <summary>Enregistrement : la touche de la dictée est maintenue dans Claude Code.</summary>
    Recording,

    /// <summary>Enregistrement arrêté : attente du texte final, puis vidage de la saisie de Claude Code.</summary>
    Waiting,
}

/// <summary>Moments de la dictée signalés par un son.</summary>
public enum DictationCue
{
    /// <summary>Claude Code écoute vraiment : on peut parler.</summary>
    Started,

    /// <summary>L'écoute s'est arrêtée, quelle qu'en soit la cause.</summary>
    Stopped,

    /// <summary>La dictée n'a pas démarré.</summary>
    Failed,
}

/// <summary>
/// Dictée de Claude Code reprise dans la saisie de HAICtor : pendant l'enregistrement, la touche de la dictée (mode hold)
/// est répétée dans le terminal ; le texte dicté, lu dans la saisie de Claude Code à chaque changement de l'écran,
/// remplace le passage dicté de la saisie de HAICtor, au curseur de départ. Au texte final, la saisie de Claude Code est
/// vidée (un Ctrl+U par ligne d'écran) et la saisie de HAICtor rendue modifiable.
/// </summary>
/// <param name="console">Terminal de la session.</param>
/// <param name="clock">Horloge des minuteries.</param>
/// <param name="getDraft">Lecture de la saisie de HAICtor.</param>
/// <param name="setDraft">Écriture de la saisie de HAICtor.</param>
public sealed class ChatDictation(ISessionConsole console, TimeProvider clock, Func<string> getDraft, Action<string> setDraft)
    : ObservableObject, IDisposable
{
    /// <summary>Intervalle de répétition de la touche, comme une touche maintenue.</summary>
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(40);

    /// <summary>Attente de l'écoute après l'arrêt de l'enregistrement, quand Claude Code ne l'a pas encore montrée.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(1.5);

    /// <summary>Attente du texte final après l'arrêt de l'enregistrement.</summary>
    public static readonly TimeSpan FinalTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Ctrl+U renvoyé à cet intervalle tant que la saisie de Claude Code n'est pas vide.</summary>
    public static readonly TimeSpan ClearRetry = TimeSpan.FromMilliseconds(300);

    /// <summary>Durée au-delà de laquelle le vidage de la saisie de Claude Code est abandonné.</summary>
    public static readonly TimeSpan ClearTimeout = TimeSpan.FromSeconds(3);

    private const string NotStartedMessage = "Claude Code did not start the dictation. Its message, if any, is shown in the terminal.";
    private const string TimeoutMessage = "The dictated text did not arrive in time and was removed.";

    private enum Phase
    {
        Idle,
        Recording,
        Stopping,
        Clearing,
    }

    private Phase _phase;
    private ITimer? _repeat;
    private ITimer? _deadline;
    private string _before = "";
    private string _after = "";
    private int _caretEnd;
    private bool _listened;
    private string? _screenText;
    private string? _clearedText;
    private DateTimeOffset _clearUntil;
    private bool? _accountAllows;
    private bool _canDictate;
    private bool _isAvailable;
    private int _level = -1;
    private string? _message;

    /// <summary>Dictée terminée : position du curseur, à la fin du passage dicté.</summary>
    public event Action<int>? Finished;

    /// <summary>Début réel de l'écoute, fin de l'écoute ou échec du démarrage.</summary>
    public event Action<DictationCue>? Cue;

    /// <summary>État montré par le bouton micro.</summary>
    public DictationState State => _phase switch
    {
        Phase.Idle => DictationState.Idle,
        Phase.Recording => DictationState.Recording,
        _ => DictationState.Waiting,
    };

    /// <summary>Dictée en cours : la saisie de HAICtor est en lecture seule et ne part pas.</summary>
    public bool IsActive => _phase != Phase.Idle;

    /// <summary>Niveau du micro pendant l'enregistrement, de 0 à 7 ; -1 hors écoute.</summary>
    public int Level
    {
        get => _level;
        private set
        {
            if (SetField(ref _level, value))
                OnPropertyChanged(nameof(LevelGlyph));
        }
    }

    /// <summary>Niveau du micro montré par le bouton (caractère ▁ à █ de Claude Code), vide hors écoute.</summary>
    public string LevelGlyph => Level >= 0 && Level < Voice.LevelChars.Length ? Voice.LevelChars[Level].ToString() : "";

    /// <summary>Message d'échec montré sous la saisie, null sans échec.</summary>
    public string? Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    /// <summary>Le compte de la session permet la dictée ; faux pour un compte sans dictée, null tant que ce n'est pas connu.</summary>
    public bool? AccountAllows
    {
        get => _accountAllows;
        set
        {
            if (SetField(ref _accountAllows, value))
            {
                OnPropertyChanged(nameof(NeedsClaudeAiAccount));
                UpdateAvailability();
            }
        }
    }

    /// <summary>Le compte de la session ne permet pas la dictée : il faut un compte Claude.ai.</summary>
    public bool NeedsClaudeAiAccount => AccountAllows == false;

    /// <summary>Une dictée peut démarrer, ou celle en cours continuer.</summary>
    public bool IsAvailable
    {
        get => _isAvailable;
        private set => SetField(ref _isAvailable, value);
    }

    /// <summary>
    /// Claude Code écoute sa saisie (lancé, prêt, ni menu ni question à la place de la saisie). Un menu qui apparaît
    /// pendant l'enregistrement l'arrête : la touche répétée y choisirait une option.
    /// </summary>
    public void Refresh(bool canDictate)
    {
        _canDictate = canDictate;
        UpdateAvailability();
    }

    private void UpdateAvailability()
    {
        IsAvailable = _canDictate && AccountAllows != false;
        if (!IsAvailable && _phase == Phase.Recording)
            Stop();
    }

    /// <summary>Démarre l'enregistrement, le passage dicté s'insérant à la position <paramref name="caret"/> de la saisie.</summary>
    public void Start(int caret)
    {
        if (_phase != Phase.Idle || !IsAvailable)
            return;
        var draft = getDraft();
        caret = Math.Clamp(caret, 0, draft.Length);
        (_before, _after, _caretEnd) = (draft[..caret], draft[caret..], caret);
        _listened = false;
        _screenText = null;
        Message = null;
        SetPhase(Phase.Recording);
        Log.Info("Dictée : début de l'enregistrement.");
        Send(Voice.HoldKey);
        _repeat = clock.CreateUiTimer(() => Send(Voice.HoldKey), RepeatInterval, RepeatInterval);
    }

    /// <summary>Arrête l'enregistrement : le texte final est attendu, puis la saisie de Claude Code vidée.</summary>
    public void Stop()
    {
        if (_phase != Phase.Recording)
            return;
        DisposeTimer(ref _repeat);
        Level = -1;
        SetPhase(Phase.Stopping);
        Log.Info("Dictée : fin de l'enregistrement, attente du texte final.");
        _deadline = clock.CreateUiTimer(OnDeadline, _listened ? FinalTimeout : StartGrace, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Démarre ou arrête la dictée (geste "clic / clic").</summary>
    public void Toggle(int caret)
    {
        if (_phase == Phase.Recording)
            Stop();
        else
            Start(caret);
    }

    /// <summary>Claude Code s'est arrêté : la dictée s'arrête là, la saisie garde le texte déjà reçu.</summary>
    public void Cancel()
    {
        if (_phase == Phase.Idle)
            return;
        DisposeTimers();
        Level = -1;
        SetPhase(Phase.Idle);
    }

    /// <summary>Écran de Claude Code relu : texte dicté, écoute, niveau du micro, fin sans parole, saisie vidée.</summary>
    public void OnScreen(TerminalScreen screen)
    {
        var dictation = screen.Dictation;
        _screenText = dictation?.Text;
        switch (_phase)
        {
            case Phase.Recording or Phase.Stopping when dictation is { NoSpeech: true }:
                Log.Info("Dictée : aucune parole reconnue.");
                Show("");
                BeginClearing();
                break;
            case Phase.Recording or Phase.Stopping:
                OnDictation(dictation);
                break;
            case Phase.Clearing:
                ContinueClearing();
                break;
        }
    }

    private void OnDictation(DictationScreen? dictation)
    {
        if (dictation is { Listening: true } && !_listened)
        {
            _listened = true;
            if (_phase == Phase.Stopping)
                RestartDeadline(FinalTimeout);
            else
                Cue?.Invoke(DictationCue.Started);
        }
        if (_phase == Phase.Recording)
            Level = dictation?.Level ?? -1;
        if (!_listened)
            return;
        if (dictation is { Text.Length: > 0 })
            Show(dictation.Text);
        if (_phase == Phase.Stopping && dictation is not { Listening: true } && (dictation?.Level ?? -1) < 0)
        {
            Log.Info("Dictée : texte final reçu.");
            BeginClearing();
        }
    }

    /// <summary>Passage dicté écrit dans la saisie entre le texte d'avant et celui d'après, séparé par une espace au besoin.</summary>
    private void Show(string text)
    {
        var start = text.Length > 0 && _before.Length > 0 && !char.IsWhiteSpace(_before[^1]) ? _before + " " : _before;
        var end = text.Length > 0 && _after.Length > 0 && !char.IsWhiteSpace(_after[0]) ? " " + _after : _after;
        _caretEnd = start.Length + text.Length;
        setDraft(start + text + end);
    }

    /// <summary>Vidage de la saisie de Claude Code : un Ctrl+U tout de suite, puis un à chaque ligne effacée.</summary>
    private void BeginClearing()
    {
        DisposeTimers();
        Level = -1;
        SetPhase(Phase.Clearing);
        _clearedText = _screenText;
        _clearUntil = clock.GetUtcNow() + ClearTimeout;
        Send(Voice.ClearLine);
        if (_screenText is not { Length: > 0 })
            Finish();
        else
            _deadline = clock.CreateUiTimer(OnClearRetry, ClearRetry, ClearRetry);
    }

    private void ContinueClearing()
    {
        if (_screenText is not { Length: > 0 } text)
            Finish();
        else if (text != _clearedText)
        {
            _clearedText = text;
            Send(Voice.ClearLine);
        }
    }

    private void OnClearRetry()
    {
        if (_phase != Phase.Clearing)
            return;
        if (_screenText is not { Length: > 0 })
            Finish();
        else if (clock.GetUtcNow() >= _clearUntil)
        {
            Log.Warning("Dictée : la saisie de Claude Code ne s'est pas vidée.");
            Finish();
        }
        else
            Send(Voice.ClearLine);
    }

    private void OnDeadline()
    {
        if (_phase != Phase.Stopping)
            return;
        Log.Warning(_listened ? "Dictée : texte final non reçu, passage dicté retiré." : "Dictée : Claude Code n'a pas commencé l'écoute.");
        Message = Localizer.Instance[_listened ? TimeoutMessage : NotStartedMessage];
        if (!_listened)
            Cue?.Invoke(DictationCue.Failed);
        Show("");
        BeginClearing();
    }

    private void Finish()
    {
        DisposeTimers();
        SetPhase(Phase.Idle);
        Finished?.Invoke(_caretEnd);
    }

    private void RestartDeadline(TimeSpan delay)
    {
        DisposeTimer(ref _deadline);
        _deadline = clock.CreateUiTimer(OnDeadline, delay, Timeout.InfiniteTimeSpan);
    }

    private void SetPhase(Phase phase)
    {
        if (_phase == phase)
            return;
        var wasActive = IsActive;
        var state = State;
        var listening = _phase == Phase.Recording && _listened;
        _phase = phase;
        if (listening)
            Cue?.Invoke(DictationCue.Stopped);
        if (State != state)
            OnPropertyChanged(nameof(State));
        if (IsActive != wasActive)
            OnPropertyChanged(nameof(IsActive));
    }

    private void Send(string keys) => console.SendTextAsync(keys, submit: false).Forget();

    private static void DisposeTimer(ref ITimer? timer)
    {
        timer?.Dispose();
        timer = null;
    }

    private void DisposeTimers()
    {
        DisposeTimer(ref _repeat);
        DisposeTimer(ref _deadline);
    }

    public void Dispose() => DisposeTimers();
}
