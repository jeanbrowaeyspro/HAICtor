using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Chat;

/// <summary>État de la dictée montré par le bouton micro.</summary>
public enum DictationState
{
    /// <summary>Au repos.</summary>
    Idle,

    /// <summary>Enregistrement : l'agent écoute le micro.</summary>
    Recording,

    /// <summary>Enregistrement arrêté : attente du texte final, puis fin de la dictée.</summary>
    Waiting,
}

/// <summary>Moments de la dictée signalés par un son.</summary>
public enum DictationCue
{
    /// <summary>L'agent écoute vraiment : on peut parler.</summary>
    Started,

    /// <summary>L'écoute s'est arrêtée, quelle qu'en soit la cause.</summary>
    Stopped,

    /// <summary>La dictée n'a pas démarré.</summary>
    Failed,
}

/// <summary>
/// Dictée de l'agent de la session reprise dans la saisie de HAICtor : le passage dicté s'écrit en direct au curseur de
/// départ, la saisie est en lecture seule jusqu'au texte final. L'écoute elle-même est faite par la classe dérivée.
/// </summary>
/// <param name="clock">Horloge des minuteries.</param>
/// <param name="getDraft">Lecture de la saisie de HAICtor.</param>
/// <param name="setDraft">Écriture de la saisie de HAICtor.</param>
public abstract class ChatDictation(TimeProvider clock, Func<string> getDraft, Action<string> setDraft)
    : ObservableObject, IDisposable
{
    /// <summary>Attente du texte final après l'arrêt de l'enregistrement.</summary>
    public static readonly TimeSpan FinalTimeout = TimeSpan.FromSeconds(10);

    private const string TimeoutMessage = "The dictated text did not arrive in time and was removed.";

    protected enum Phase
    {
        Idle,
        Recording,
        Stopping,
        Clearing,
    }

    private Phase _phase;
    private ITimer? _deadline;
    private string _before = "";
    private string _after = "";
    private int _caretEnd;
    private bool? _accountAllows;
    private bool _canDictate;
    private bool _isAvailable;
    private int _level = -1;
    private string? _message;

    /// <summary>Dictée terminée : position du curseur, à la fin du passage dicté.</summary>
    public event Action<int>? Finished;

    /// <summary>Début réel de l'écoute, fin de l'écoute ou échec du démarrage.</summary>
    public event Action<DictationCue>? Cue;

    protected TimeProvider Clock => clock;

    protected Phase CurrentPhase => _phase;

    /// <summary>L'agent a commencé à écouter depuis le dernier démarrage.</summary>
    protected bool Listened { get; private set; }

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
        protected set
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
        protected set => SetField(ref _message, value);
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
    /// L'agent peut écouter (lancé, prêt, ni menu ni question à la place de la saisie). Un menu qui apparaît pendant
    /// l'enregistrement l'arrête.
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
        Listened = false;
        Message = null;
        SetPhase(Phase.Recording);
        Log.Info("Dictée : début de l'enregistrement.");
        BeginRecording();
    }

    /// <summary>Arrête l'enregistrement : le texte final est attendu.</summary>
    public void Stop()
    {
        if (_phase != Phase.Recording)
            return;
        Level = -1;
        SetPhase(Phase.Stopping);
        Log.Info("Dictée : fin de l'enregistrement, attente du texte final.");
        EndRecording();
    }

    /// <summary>Démarre ou arrête la dictée (geste "clic / clic").</summary>
    public void Toggle(int caret)
    {
        if (_phase == Phase.Recording)
            Stop();
        else
            Start(caret);
    }

    /// <summary>L'agent s'est arrêté : la dictée s'arrête là, la saisie garde le texte déjà reçu.</summary>
    public virtual void Cancel()
    {
        if (_phase == Phase.Idle)
            return;
        DisposeTimers();
        Level = -1;
        SetPhase(Phase.Idle);
    }

    /// <summary>Écran du terminal relu ; sans effet pour un agent sans terminal.</summary>
    public virtual void OnScreen(TerminalScreen screen)
    {
    }

    /// <summary>Lance l'écoute.</summary>
    protected abstract void BeginRecording();

    /// <summary>Arrête l'écoute et attend le texte final.</summary>
    protected abstract void EndRecording();

    /// <summary>L'agent écoute : on peut parler.</summary>
    protected void Listening()
    {
        if (Listened)
            return;
        Listened = true;
        if (_phase == Phase.Recording)
            Cue?.Invoke(DictationCue.Started);
    }

    /// <summary>La dictée n'a pas démarré.</summary>
    protected void Fail() => Cue?.Invoke(DictationCue.Failed);

    /// <summary>Texte final non reçu dans le délai : passage dicté retiré.</summary>
    /// <param name="notStarted">Message d'une écoute qui n'a jamais commencé.</param>
    protected void Expire(string notStarted)
    {
        Message = Listened ? Localizer.Instance[TimeoutMessage] : notStarted;
        if (!Listened)
            Fail();
        Show("");
    }

    /// <summary>Passage dicté écrit dans la saisie entre le texte d'avant et celui d'après, séparé par une espace au besoin.</summary>
    protected void Show(string text)
    {
        var start = text.Length > 0 && _before.Length > 0 && !char.IsWhiteSpace(_before[^1]) ? _before + " " : _before;
        var end = text.Length > 0 && _after.Length > 0 && !char.IsWhiteSpace(_after[0]) ? " " + _after : _after;
        _caretEnd = start.Length + text.Length;
        setDraft(start + text + end);
    }

    protected void Finish()
    {
        DisposeTimers();
        Level = -1;
        SetPhase(Phase.Idle);
        Finished?.Invoke(_caretEnd);
    }

    /// <summary>Minuterie d'attente remplacée.</summary>
    protected void SetDeadline(TimerCallback callback, TimeSpan delay, TimeSpan? period = null)
    {
        DisposeTimer(ref _deadline);
        _deadline = clock.CreateUiTimer(() => callback(null), delay, period ?? Timeout.InfiniteTimeSpan);
    }

    protected void SetPhase(Phase phase)
    {
        if (_phase == phase)
            return;
        var wasActive = IsActive;
        var state = State;
        var listening = _phase == Phase.Recording && Listened;
        _phase = phase;
        if (listening)
            Cue?.Invoke(DictationCue.Stopped);
        if (State != state)
            OnPropertyChanged(nameof(State));
        if (IsActive != wasActive)
            OnPropertyChanged(nameof(IsActive));
    }

    protected static void DisposeTimer(ref ITimer? timer)
    {
        timer?.Dispose();
        timer = null;
    }

    protected virtual void DisposeTimers() => DisposeTimer(ref _deadline);

    public void Dispose() => DisposeTimers();
}
