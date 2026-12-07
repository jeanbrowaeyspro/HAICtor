using System.Windows.Threading;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;
using HAICtor.Core.ViewModels;

namespace HAICtor.Audio;

/// <summary>
/// Écoute du mot clé : micro, détection de la parole et reconnaissance Vosk sur le fil du micro, décisions du
/// <see cref="WakeWordController"/> sur le fil de l'interface. Active si le réglage est coché et le modèle de la langue
/// de l'interface téléchargé ; coupée par l'utilisateur jusqu'à ce qu'il la rallume ou au prochain démarrage.
/// </summary>
internal sealed class WakeWordService(AppSettings settings, SpeechFiles files, IWakeWordHost host, Dispatcher dispatcher)
    : ObservableObject, IDisposable
{
    private readonly object _lock = new();
    private int _generation;
    private Microphone? _microphone;
    private VoskRecognizer? _recognizer;
    private WakeWordController? _controller;
    private bool _listening;
    private bool _paused;

    /// <summary>Réglage coché : l'icône du micro est affichée.</summary>
    public bool IsEnabled => settings.WakeWordEnabled;

    /// <summary>Le micro écoute le mot clé.</summary>
    public bool IsListening
    {
        get => _listening;
        private set
        {
            SetField(ref _listening, value);
            OnPropertyChanged(nameof(ToolTipText));
        }
    }

    /// <summary>Infobulle de l'icône du micro.</summary>
    public string ToolTipText => Localizer.Instance[_paused
        ? "Keyword listening stopped. Click to listen again."
        : _listening
            ? "Listening for the keyword. Click to stop listening."
            : "Keyword listening unavailable: voice files missing or no microphone."];

    /// <summary>(Re)démarre l'écoute d'après les réglages : au démarrage, après les Paramètres, après un téléchargement.</summary>
    public void Restart()
    {
        Stop();
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(ToolTipText));
        var french = Localizer.Instance.IsFrench;
        if (!settings.WakeWordEnabled || _paused || !files.HasVosk(french))
            return;
        var generation = _generation;
        var keyword = settings.WakeWord;
        Task.Run(() => Open(generation, french, keyword));
    }

    /// <summary>Clic sur l'icône du micro : coupe l'écoute, ou la rallume.</summary>
    public void Toggle()
    {
        _paused = !_paused;
        Log.Info(_paused ? "Mot clé : écoute coupée par l'utilisateur." : "Mot clé : écoute rallumée.");
        Restart();
    }

    private void Open(int generation, bool french, string keyword)
    {
        try
        {
            var recognizer = VoskRecognizer.Create(files, french, keyword);
            if (recognizer is null)
            {
                Log.Info("Mot clé : modèle de reconnaissance indisponible.");
                return;
            }
            var activity = new VoiceActivity();
            lock (_lock)
            {
                // Micro ouvert sous le verrou : Stop ne peut pas libérer le moteur pendant qu'il reçoit déjà du son.
                if (generation != _generation
                    || Microphone.Open(block => OnBlock(generation, recognizer, activity, block)) is not { } microphone)
                {
                    recognizer.Dispose();
                    return;
                }
                _recognizer = recognizer;
                _microphone = microphone;
            }
            dispatcher.BeginInvoke(() =>
            {
                if (generation != _generation)
                    return;
                _controller = new WakeWordController(host, TimeProvider.System, () => settings.WakeWord,
                    () => settings.WakeWordSensitivity, () => settings.VoiceSend, french);
                IsListening = true;
                Log.Info($"Mot clé : écoute de \"{WakeWords.Phrase(keyword)}\".");
            });
        }
        catch (Exception exception)
        {
            Log.Error("Mot clé : démarrage de l'écoute en échec", exception);
        }
    }

    /// <summary>Bloc de son, sur le fil du micro.</summary>
    private void OnBlock(int generation, VoskRecognizer recognizer, VoiceActivity activity, byte[] block)
    {
        if (activity.Update(block))
        {
            var speaking = activity.Speaking;
            dispatcher.BeginInvoke(() => Current(generation)?.OnVoice(speaking));
        }
        if (recognizer.Accept(block) is not { } json)
            return;
        var (text, confidence) = WakeWords.Parse(json);
        if (text.Length > 0)
            dispatcher.BeginInvoke(() => Current(generation)?.OnResult(text, confidence));
    }

    private WakeWordController? Current(int generation) => generation == _generation ? _controller : null;

    private void Stop()
    {
        Microphone? microphone;
        VoskRecognizer? recognizer;
        lock (_lock)
        {
            _generation++;
            microphone = _microphone;
            recognizer = _recognizer;
            _microphone = null;
            _recognizer = null;
        }
        // Micro arrêté d'abord : plus aucun bloc n'est remis au moteur quand on le libère.
        microphone?.Dispose();
        recognizer?.Dispose();
        _controller?.Dispose();
        _controller = null;
        IsListening = false;
    }

    public void Dispose() => Stop();
}
