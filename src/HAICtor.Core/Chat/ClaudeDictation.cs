using HAICtor.Core.Activity;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.Threading;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Chat;

/// <summary>
/// Dictée de Claude Code : pendant l'enregistrement, la touche de la dictée (mode hold) est répétée dans le terminal ; le
/// texte dicté, lu dans la saisie de Claude Code à chaque changement de l'écran, est repris dans la saisie de HAICtor. Au
/// texte final, la saisie de Claude Code est vidée (un Ctrl+U par ligne d'écran).
/// </summary>
/// <param name="console">Terminal de la session.</param>
public sealed class ClaudeDictation(ISessionConsole console, TimeProvider clock, Func<string> getDraft, Action<string> setDraft)
    : ChatDictation(clock, getDraft, setDraft)
{
    /// <summary>Intervalle de répétition de la touche, comme une touche maintenue.</summary>
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(40);

    /// <summary>Attente de l'écoute après l'arrêt de l'enregistrement, quand Claude Code ne l'a pas encore montrée.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(1.5);

    /// <summary>Ctrl+U renvoyé à cet intervalle tant que la saisie de Claude Code n'est pas vide.</summary>
    public static readonly TimeSpan ClearRetry = TimeSpan.FromMilliseconds(300);

    /// <summary>Durée au-delà de laquelle le vidage de la saisie de Claude Code est abandonné.</summary>
    public static readonly TimeSpan ClearTimeout = TimeSpan.FromSeconds(3);

    private const string NotStartedMessage = "Claude Code did not start the dictation. Its message, if any, is shown in the terminal.";

    private ITimer? _repeat;
    private string? _screenText;
    private string? _clearedText;
    private DateTimeOffset _clearUntil;

    protected override void BeginRecording()
    {
        _screenText = null;
        Send(Voice.HoldKey);
        _repeat = Clock.CreateUiTimer(() => Send(Voice.HoldKey), RepeatInterval, RepeatInterval);
    }

    protected override void EndRecording()
    {
        DisposeTimer(ref _repeat);
        SetDeadline(OnDeadline, Listened ? FinalTimeout : StartGrace);
    }

    /// <summary>Écran de Claude Code relu : texte dicté, écoute, niveau du micro, fin sans parole, saisie vidée.</summary>
    public override void OnScreen(TerminalScreen screen)
    {
        var dictation = screen.Dictation;
        _screenText = dictation?.Text;
        switch (CurrentPhase)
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
        if (dictation is { Listening: true } && !Listened)
        {
            Listening();
            if (CurrentPhase == Phase.Stopping)
                SetDeadline(OnDeadline, FinalTimeout);
        }
        if (CurrentPhase == Phase.Recording)
            Level = dictation?.Level ?? -1;
        if (!Listened)
            return;
        if (dictation is { Text.Length: > 0 })
            Show(dictation.Text);
        if (CurrentPhase == Phase.Stopping && dictation is not { Listening: true } && (dictation?.Level ?? -1) < 0)
        {
            Log.Info("Dictée : texte final reçu.");
            BeginClearing();
        }
    }
    /// <summary>Vidage de la saisie de Claude Code : un Ctrl+U tout de suite, puis un à chaque ligne effacée.</summary>
    private void BeginClearing()
    {
        DisposeTimers();
        Level = -1;
        SetPhase(Phase.Clearing);
        _clearedText = _screenText;
        _clearUntil = Clock.GetUtcNow() + ClearTimeout;
        Send(Voice.ClearLine);
        if (_screenText is not { Length: > 0 })
            Finish();
        else
            SetDeadline(_ => OnClearRetry(), ClearRetry, ClearRetry);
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
        if (CurrentPhase != Phase.Clearing)
            return;
        if (_screenText is not { Length: > 0 })
            Finish();
        else if (Clock.GetUtcNow() >= _clearUntil)
        {
            Log.Warning("Dictée : la saisie de Claude Code ne s'est pas vidée.");
            Finish();
        }
        else
            Send(Voice.ClearLine);
    }

    private void OnDeadline(object? state)
    {
        if (CurrentPhase != Phase.Stopping)
            return;
        Log.Warning(Listened ? "Dictée : texte final non reçu, passage dicté retiré." : "Dictée : Claude Code n'a pas commencé l'écoute.");
        Expire(Localizer.Instance[NotStartedMessage]);
        BeginClearing();
    }

    private void Send(string keys) => console.SendTextAsync(keys, submit: false).Forget();

    protected override void DisposeTimers()
    {
        DisposeTimer(ref _repeat);
        base.DisposeTimers();
    }
}
