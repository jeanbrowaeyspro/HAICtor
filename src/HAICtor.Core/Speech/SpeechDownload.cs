using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Speech;

/// <summary>
/// Téléchargement des fichiers vocaux à l'activation (annonce vocale : Piper et la voix, mot clé : Vosk et son modèle),
/// un seul à la fois, avec son avancement et son état pour la fenêtre Paramètres. Partagé par toute l'application : il
/// continue après la fermeture des Paramètres.
/// </summary>
public sealed class SpeechDownload(SpeechFiles files, HttpClient http) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _closing = new();
    private bool _isRunning;
    private bool _failed;
    private double _progress;
    private string? _status;

    public SpeechFiles Files => files;

    /// <summary>Téléchargement en cours.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        private set => SetField(ref _isRunning, value);
    }

    /// <summary>Dernier téléchargement en échec : "Réessayer" affiché.</summary>
    public bool Failed
    {
        get => _failed;
        private set => SetField(ref _failed, value);
    }

    /// <summary>Avancement, de 0 à 1.</summary>
    public double Progress
    {
        get => _progress;
        private set => SetField(ref _progress, value);
    }

    /// <summary>"Téléchargement des fichiers vocaux…", "Échec du téléchargement : ...", null au repos.</summary>
    public string? Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    /// <summary>Fichiers manquants pour les réglages : Piper et la voix si l'annonce ou le superviseur est actif, Vosk et son modèle si le mot clé l'est.</summary>
    public IReadOnlyList<SpeechAsset> Missing(AppSettings settings, bool french) =>
    [
        .. settings.Announce != AnnounceMode.None || settings.SupervisorEnabled ? files.MissingPiper(SpeechFiles.VoiceFor(settings.AnnounceVoice)) : [],
        .. settings.WakeWordEnabled ? files.MissingVosk(french) : [],
    ];

    /// <summary>
    /// Télécharge ce qui manque ; vrai si tout est présent à la fin. Rien n'est lancé pendant un autre téléchargement
    /// (faux). Échec : état affiché dans les Paramètres, aucune fenêtre.
    /// </summary>
    public async Task<bool> InstallAsync(IReadOnlyList<SpeechAsset> assets)
    {
        if (assets.Count == 0)
            return true;
        if (IsRunning)
            return false;
        IsRunning = true;
        Failed = false;
        Progress = 0;
        Status = Localizer.Instance["Downloading the voice files…"];
        try
        {
            await files.InstallAsync(http, assets, new Progress<double>(value => Progress = Math.Max(Progress, value)), _closing.Token);
            Progress = 1;
            Status = null;
            return true;
        }
        catch (OperationCanceledException)
        {
            Status = null;
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error("Téléchargement des fichiers vocaux en échec", exception);
            Status = Localizer.Instance.Format("Download failed: {0}", exception.Message);
            Failed = true;
            return false;
        }
        finally
        {
            IsRunning = false;
        }
    }

    /// <summary>Arrête le téléchargement en cours (fermeture de HAICtor).</summary>
    public void Dispose()
    {
        _closing.Cancel();
        _closing.Dispose();
    }
}
