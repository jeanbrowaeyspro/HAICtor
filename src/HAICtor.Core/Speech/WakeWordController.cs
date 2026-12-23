using System.ComponentModel;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Supervision;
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

    /// <summary>Conversation vocale de la session affichée, null si son agent n'en a pas.</summary>
    ChatConversation? Conversation { get; }

    /// <summary>Superviseur vocal, null s'il n'existe pas.</summary>
    IWakeWordSupervisor? Supervisor => null;

    /// <summary>Ramène HAICtor au premier plan, sur la session affichée.</summary>
    void BringToFront();

    /// <summary>Démarre la dictée de la session affichée, au curseur de la saisie.</summary>
    void StartDictation();

    /// <summary>Relance Claude Code de la session affichée s'il est arrêté, sans message. Faux s'il tourne ou n'a pas pu démarrer.</summary>
    bool Relaunch();

    /// <summary>Retire de la fin de la saisie les mots de commande que la dictée de Claude Code a aussi écrits.</summary>
    void RemoveCommandWords(IReadOnlyList<string> words);

    /// <summary>Envoie la saisie de la session affichée, comme Entrée.</summary>
    void Send();

    /// <summary>Son d'échec : la dictée ne peut pas démarrer.</summary>
    void PlayFailed();
}

/// <summary>
/// Réveil de la dictée par mot clé : le mot clé démarre la dictée de la session affichée (en relançant d'abord son Claude
/// Code s'il est arrêté), qui s'arrête sur un silence ou sur "Stop" ; le mot clé suivi de "envoie" ("hector envoie"), à tout moment, envoie la saisie, en finissant d'abord la
/// dictée en cours. Pas de réveil pendant une annonce, une dictée déjà en cours, ou quand le micro est pris par une autre
/// application. Session dont l'agent converse à voix haute : le mot clé seul ouvre la conversation au lieu de la dictée, et la
/// referme. Superviseur vocal disponible : le mot clé seul ouvre sa conversation, quel que soit l'écran, et la referme.
/// </summary>
/// <param name="host">État et actions de HAICtor.</param>
/// <param name="keyword">Mot clé réglé.</param>
/// <param name="sensitivity">Sensibilité réglée, de 0 à 100.</param>
/// <param name="voiceSend">Envoi à la voix réglé.</param>
/// <param name="french">Langue du modèle de reconnaissance.</param>
public sealed class WakeWordController(IWakeWordHost host, TimeProvider clock, Func<string> keyword, Func<int> sensitivity,
    Func<bool> voiceSend, bool french) : IDisposable
{
    /// <summary>Silence après la parole qui arrête la dictée : de quoi respirer ou chercher ses mots dans une phrase.</summary>
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(5);

    /// <summary>Attente de la première parole une fois l'écoute commencée, avant d'arrêter la dictée.</summary>
    public static readonly TimeSpan FirstWordLimit = TimeSpan.FromSeconds(5);

    /// <summary>Attente d'une session relancée par le mot clé, avant d'abandonner sa dictée.</summary>
    public static readonly TimeSpan LaunchLimit = TimeSpan.FromSeconds(60);

    private ChatDictation? _dictation;
    private ChatDictation? _launching;
    private bool _listening;
    private bool _speaking;
    private IReadOnlyList<string>? _commandWords;
    private bool _sendAfter;
    private ITimer? _timer;

    /// <summary>Une dictée démarrée ou reprise par le mot clé est en cours.</summary>
    public bool IsDictating => _dictation is not null;

    /// <summary>Phrase finale reconnue par le moteur, avec la confiance du mot attendu le moins sûr.</summary>
    public void OnResult(string text, double confidence)
    {
        if (text.Length == 0 || confidence < WakeWords.MinimumConfidence(sensitivity()))
            return;
        if (voiceSend() && WakeWords.EndsWith(text, WakeWords.SendWords(keyword(), french)))
            SendByVoice();
        else if (IsDictating && WakeWords.EndsWith(text, [WakeWords.Stop]))
        {
            Log.Info("Mot clé : \"stop\" entendu, fin de la dictée.");
            _commandWords ??= [WakeWords.Stop];
            _dictation?.Stop();
        }
        else if (!IsDictating && text == WakeWords.Phrase(keyword()))
            Wake();
    }

    /// <summary>
    /// "hector envoie" : envoie la saisie, ou, si une dictée est en cours (même démarrée à la main), l'arrête et envoie
    /// quand son texte est arrivé, sans les mots de la commande.
    /// </summary>
    private void SendByVoice()
    {
        var words = WakeWords.SendWords(keyword(), french);
        if (!IsDictating && host.Dictation is { IsActive: true } running)
            Follow(running);
        if (_dictation is { } dictation)
        {
            Log.Info("Mot clé : envoi à la voix, après la fin de la dictée.");
            _commandWords = words;
            _sendAfter = true;
            dictation.Stop();
            return;
        }
        Log.Info("Mot clé : envoi à la voix.");
        host.Send();
    }

    /// <summary>Début ou fin de parole entendue au micro.</summary>
    public void OnVoice(bool speaking)
    {
        _speaking = speaking;
        if (!IsDictating || !_listening)
            return;
        if (speaking)
            StopTimer();
        else
            StartTimer(SilenceLimit, StopDictation);
    }

    private void Wake()
    {
        if (host.Conversation is { IsActive: true } running)
        {
            Log.Info("Mot clé entendu : fin de la conversation vocale.");
            running.Toggle();
            return;
        }
        if (host.Supervisor is { IsActive: true } active)
        {
            Log.Info("Mot clé entendu : fin de la conversation avec le superviseur.");
            active.Toggle();
            return;
        }
        if (host.IsSpeaking || host.MicrophoneBusy || _launching is not null)
            return;
        if (host.Supervisor is { IsAvailable: true } supervisor && host.Dictation is not { IsActive: true })
        {
            Log.Info("Mot clé entendu : conversation avec le superviseur.");
            supervisor.Toggle();
            return;
        }
        if (host.Dictation is not { } dictation || dictation.IsActive)
            return;
        Reset();
        if (dictation.IsAvailable)
            Listen(dictation);
        else if (host.Relaunch() && host.Dictation is { } launched)
            AwaitLaunch(launched);
        else
        {
            Log.Info("Mot clé entendu, dictée impossible dans la session affichée.");
            host.PlayFailed();
        }
    }

    /// <summary>Session prête : conversation vocale si son agent en a une, sinon dictée.</summary>
    private void Listen(ChatDictation dictation)
    {
        if (host.Conversation is not { IsAvailable: true } conversation)
        {
            Dictate(dictation);
            return;
        }
        Log.Info("Mot clé entendu : conversation vocale dans la session affichée.");
        host.BringToFront();
        conversation.Toggle();
    }

    private void Dictate(ChatDictation dictation)
    {
        Log.Info("Mot clé entendu : dictée de la session affichée.");
        Follow(dictation);
        host.BringToFront();
        host.StartDictation();
        if (!dictation.IsActive)
            Reset();
    }

    /// <summary>Session relancée par le mot clé : la dictée démarre dès que Claude Code accepte la saisie.</summary>
    private void AwaitLaunch(ChatDictation dictation)
    {
        Log.Info("Mot clé entendu : relance de la session affichée, dictée dès qu'elle est prête.");
        _launching = dictation;
        dictation.PropertyChanged += OnLaunchProgress;
        host.BringToFront();
        StartTimer(LaunchLimit, () =>
        {
            Log.Info("Mot clé : la session relancée n'est pas prête à temps, dictée abandonnée.");
            Reset();
            host.PlayFailed();
        });
    }

    private void OnLaunchProgress(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatDictation.IsAvailable) || _launching is not { IsAvailable: true } dictation)
            return;
        Reset();
        if (host.Dictation != dictation || dictation.IsActive)
            Log.Info("Mot clé : session relancée prête, mais plus affichée ou déjà en dictée.");
        else
            Listen(dictation);
    }

    /// <summary>Suit la dictée : début et fin de l'écoute, arrivée du texte.</summary>
    private void Follow(ChatDictation dictation)
    {
        _dictation = dictation;
        _dictation.Cue += OnCue;
        _dictation.Finished += OnFinished;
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
        if (_commandWords is { } words)
            host.RemoveCommandWords(words);
        var send = _sendAfter;
        Reset();
        if (send)
            host.Send();
    }

    private void StopDictation() => _dictation?.Stop();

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
        if (_launching is not null)
        {
            _launching.PropertyChanged -= OnLaunchProgress;
            _launching = null;
        }
        _listening = false;
        _commandWords = null;
        _sendAfter = false;
    }

    public void Dispose() => Reset();
}
