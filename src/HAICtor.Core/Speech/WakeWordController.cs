using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Speech;

/// <summary>Ce que le réveil par mot clé demande à HAICtor et ce qu'il lit de son état.</summary>
public interface IWakeWordHost
{
    /// <summary>Une annonce vocale est en cours de lecture : HAICtor ne doit pas se réveiller lui-même.</summary>
    bool IsSpeaking { get; }

    /// <summary>Une autre application se sert du micro (visio).</summary>
    bool MicrophoneBusy { get; }

    /// <summary>Dictée de la session affichée, null si aucune session n'est affichée (tableau de bord à l'écran).</summary>
    ChatDictation? Dictation { get; }

    /// <summary>Ramène HAICtor au premier plan, sur la session affichée.</summary>
    void BringToFront();

    /// <summary>Démarre la dictée de la session affichée, au curseur de la saisie.</summary>
    void StartDictation();

    /// <summary>Retire de la fin de la saisie le mot de commande que la dictée de Claude Code a aussi écrit.</summary>
    void RemoveCommandWord(string word);

    /// <summary>Envoie la saisie de la session affichée, comme Entrée.</summary>
    void Send();

    /// <summary>Son d'échec : la dictée ne peut pas démarrer.</summary>
    void PlayFailed();
}

/// <summary>
/// Réveil de la dictée par mot clé : le mot clé démarre la dictée de la session affichée, qui s'arrête sur un silence ou
/// sur "Stop" ; "Envoie" prononcé juste après envoie le texte. Rien pendant une annonce, une dictée déjà en cours, ou
/// quand le micro est pris par une autre application.
/// </summary>
/// <param name="host">État et actions de HAICtor.</param>
/// <param name="keyword">Mot clé réglé.</param>
/// <param name="sensitivity">Sensibilité réglée, de 0 à 100.</param>
/// <param name="voiceSend">Envoi à la voix réglé.</param>
/// <param name="french">Langue du modèle de reconnaissance.</param>
public sealed class WakeWordController(IWakeWordHost host, TimeProvider clock, Func<string> keyword, Func<int> sensitivity,
    Func<bool> voiceSend, bool french) : IDisposable
{
    /// <summary>Silence après la parole qui arrête la dictée.</summary>
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(1.5);

    /// <summary>Attente de la première parole une fois l'écoute commencée, avant d'arrêter la dictée.</summary>
    public static readonly TimeSpan FirstWordLimit = TimeSpan.FromSeconds(5);

    /// <summary>Délai pour dire "Envoie" après l'arrivée du texte dans la saisie.</summary>
    public static readonly TimeSpan SendWindow = TimeSpan.FromSeconds(5);

    private enum Phase
    {
        Listening,
        Dictating,
        AwaitingSend,
    }

    private Phase _phase;
    private ChatDictation? _dictation;
    private bool _listening;
    private bool _speaking;
    private bool _stoppedByWord;
    private ITimer? _timer;

    /// <summary>Une dictée démarrée par le mot clé est en cours.</summary>
    public bool IsDictating => _phase == Phase.Dictating;

    /// <summary>Phrase finale reconnue par le moteur, avec la confiance du mot attendu le moins sûr.</summary>
    public void OnResult(string text, double confidence)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || confidence < WakeWords.MinimumConfidence(sensitivity()))
            return;
        switch (_phase)
        {
            case Phase.Dictating when words[^1] == WakeWords.Stop:
                Log.Info("Mot clé : \"stop\" entendu, fin de la dictée.");
                _stoppedByWord = true;
                _dictation?.Stop();
                break;
            case Phase.AwaitingSend when words[^1] == WakeWords.Send(french):
                Log.Info("Mot clé : envoi à la voix.");
                Reset();
                host.Send();
                break;
            case Phase.Listening or Phase.AwaitingSend when text == WakeWords.Phrase(keyword()):
                Wake();
                break;
        }
    }

    /// <summary>Début ou fin de parole entendue au micro.</summary>
    public void OnVoice(bool speaking)
    {
        _speaking = speaking;
        if (_phase != Phase.Dictating || !_listening)
            return;
        if (speaking)
            StopTimer();
        else
            StartTimer(SilenceLimit, StopDictation);
    }

    private void Wake()
    {
        if (host.IsSpeaking || host.MicrophoneBusy)
            return;
        if (host.Dictation is not { } dictation || dictation.IsActive)
            return;
        Reset();
        if (!dictation.IsAvailable)
        {
            Log.Info("Mot clé entendu, dictée impossible dans la session affichée.");
            host.PlayFailed();
            return;
        }
        Log.Info("Mot clé entendu : dictée de la session affichée.");
        _dictation = dictation;
        _dictation.Cue += OnCue;
        _dictation.Finished += OnFinished;
        _phase = Phase.Dictating;
        host.BringToFront();
        host.StartDictation();
        if (!dictation.IsActive)
            Reset();
    }

    private void OnCue(DictationCue cue)
    {
        switch (cue)
        {
            case DictationCue.Started:
                _listening = true;
                StartTimer(_speaking ? Timeout.InfiniteTimeSpan : FirstWordLimit, StopDictation);
                break;
            case DictationCue.Stopped:
                StopTimer();
                _listening = false;
                break;
            case DictationCue.Failed:
                Reset();
                break;
        }
    }

    private void OnFinished(int caret)
    {
        if (_stoppedByWord)
            host.RemoveCommandWord(WakeWords.Stop);
        Reset();
        if (!voiceSend())
            return;
        _phase = Phase.AwaitingSend;
        StartTimer(SendWindow, Reset);
    }

    private void StopDictation()
    {
        if (_phase == Phase.Dictating)
            _dictation?.Stop();
    }

    private void StartTimer(TimeSpan due, Action action)
    {
        StopTimer();
        if (due != Timeout.InfiniteTimeSpan)
            _timer = clock.CreateUiTimer(action, due, Timeout.InfiniteTimeSpan);
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Retour à l'écoute du mot clé.</summary>
    private void Reset()
    {
        StopTimer();
        if (_dictation is not null)
        {
            _dictation.Cue -= OnCue;
            _dictation.Finished -= OnFinished;
            _dictation = null;
        }
        _phase = Phase.Listening;
        _listening = false;
        _stoppedByWord = false;
    }

    public void Dispose() => Reset();
}
