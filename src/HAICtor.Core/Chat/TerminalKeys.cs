using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Sessions;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Chat;

/// <summary>
/// Menu du terminal caché piloté au clavier, comme à la main : chaque touche part sur un nouvel écran
/// (<see cref="OnScreen"/>), après lecture de ce qu'il montre, rien n'est tapé à l'aveugle. Écran trop long à venir
/// ou touches trop nombreuses : échec (<see cref="OnFailed"/>), le menu reste ouvert dans le terminal.
/// </summary>
public abstract class TerminalKeys
{
    /// <summary>Attente au plus d'un nouvel écran après une touche.</summary>
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Touches de déplacement envoyées au plus.</summary>
    public const int MaxSteps = 300;

    public const string Up = "\u001b[A";
    public const string Down = "\u001b[B";

    private readonly ISessionConsole _console;
    private readonly TimeProvider _clock;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private int _steps;
    private ITimer? _deadline;

    protected TerminalKeys(ISessionConsole console, TimeProvider clock)
    {
        _console = console;
        _clock = clock;
    }

    /// <summary>Fini, réussi ou non : plus aucune touche ne part.</summary>
    protected bool IsFinished { get; private set; }

    /// <summary>Abandon sans rien envoyer (session arrêtée, question refermée).</summary>
    public void Cancel()
    {
        IsFinished = true;
        Disarm();
    }

    /// <summary>Nouvel écran du terminal : une touche au plus par état de l'écran.</summary>
    public abstract void OnScreen(TerminalScreen screen);

    /// <summary>Échec : le menu reste à finir dans le terminal.</summary>
    protected abstract void OnFailed();

    /// <summary>Touche de déplacement, comptée.</summary>
    protected void Step(string key)
    {
        if (++_steps > MaxSteps)
            Fail();
        else
            Press(key);
    }

    /// <summary>Entrée.</summary>
    protected void Enter() => Send("", submit: true);

    /// <summary>Texte ou touche sans Entrée, puis attente du prochain écran.</summary>
    protected void Press(string text) => Send(text, submit: false);

    /// <summary>Texte ou touche envoyés hors pilotage, sans attente d'écran.</summary>
    protected void SendNow(string text) => _console.SendTextAsync(text, submit: false).Forget();

    /// <summary>Fin réussie : plus d'attente.</summary>
    protected void Succeed()
    {
        Disarm();
        IsFinished = true;
    }

    protected void Fail()
    {
        if (IsFinished)
            return;
        Disarm();
        IsFinished = true;
        OnFailed();
    }

    /// <summary>Envoi qui attend le prochain écran (<see cref="StepTimeout"/>).</summary>
    protected void Send(string text, bool submit)
    {
        Arm();
        _console.SendTextAsync(text, submit).Forget();
    }

    /// <summary>Délai d'attente du prochain écran ; sa fin revient au fil qui a lancé le pilotage.</summary>
    private void Arm()
    {
        Disarm();
        _deadline = _clock.CreateTimer(_ => _context.Run(Fail), null, StepTimeout, Timeout.InfiniteTimeSpan);
    }

    private void Disarm()
    {
        _deadline?.Dispose();
        _deadline = null;
    }
}
