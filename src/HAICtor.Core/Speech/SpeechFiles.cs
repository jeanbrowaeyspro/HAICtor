using System.IO.Compression;
using System.Net.Http.Headers;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Speech;

/// <summary>Fichier téléchargé : adresse, chemin relatif au dossier des fichiers vocaux (dossier d'extraction pour une archive zip).</summary>
public sealed record SpeechAsset(Uri Url, string RelativePath, bool IsZip = false);

/// <summary>Voix Piper : nom (ex. fr_FR-siwis-medium), libellé, langue de l'interface à laquelle elle convient.</summary>
public sealed record PiperVoice(string Name, string Label, bool French)
{
    /// <summary>Voix et sa description, sur le dépôt des voix de Piper (rhasspy/piper-voices).</summary>
    public IReadOnlyList<SpeechAsset> Assets
    {
        get
        {
            // fr_FR-siwis-medium → fr/fr_FR/siwis/medium/fr_FR-siwis-medium.onnx
            var parts = Name.Split('-');
            var folder = $"{parts[0][..2]}/{parts[0]}/{parts[1]}/{parts[2]}/";
            return [.. new[] { ".onnx", ".onnx.json" }.Select(extension =>
                new SpeechAsset(new Uri(SpeechFiles.VoicesUrl + folder + Name + extension), Path.Combine("voices", Name + extension)))];
        }
    }
}

/// <summary>
/// Fichiers de l'annonce vocale (Piper et ses voix) et du mot clé (Vosk et son modèle), téléchargés à l'activation dans le
/// dossier local de HAICtor, jamais livrés avec l'installeur.
/// </summary>
public sealed class SpeechFiles(string root)
{
    public const string PiperUrl = "https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip";

    public const string VoicesUrl = "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/";

    public const string VoskUrl = "https://github.com/alphacep/vosk-api/releases/download/v0.3.45/vosk-win64-0.3.45.zip";

    public const string VoskFolder = "vosk-win64-0.3.45";

    /// <summary>Modèles Vosk réduits (environ 40 Mo), français et anglais.</summary>
    public static readonly IReadOnlyDictionary<bool, string> VoskModels = new Dictionary<bool, string>
    {
        [true] = "vosk-model-small-fr-0.22",
        [false] = "vosk-model-small-en-us-0.15",
    };

    public static readonly IReadOnlyList<PiperVoice> Voices =
    [
        new("fr_FR-siwis-medium", "Siwis (français)", true),
        new("fr_FR-tom-medium", "Tom (français)", true),
        new("fr_FR-upmc-medium", "UPMC (français)", true),
        new("en_US-lessac-medium", "Lessac (English)", false),
        new("en_US-amy-medium", "Amy (English)", false),
        new("en_GB-alba-medium", "Alba (English)", false),
    ];

    /// <summary>Dossier des fichiers vocaux.</summary>
    public string Root => root;

    /// <summary>Voix réglée, ou la première de la langue de l'interface si le réglage est vide ou inconnu.</summary>
    public static PiperVoice VoiceFor(string name) =>
        Voices.FirstOrDefault(voice => voice.Name == name) ?? Voices.First(voice => voice.French == Localizer.Instance.IsFrench);

    public string PiperExe => Path.Combine(root, "piper", "piper.exe");

    public string VoiceModel(PiperVoice voice) => Path.Combine(root, "voices", voice.Name + ".onnx");

    public string VoskLibrary => Path.Combine(root, "vosk", VoskFolder, "libvosk.dll");

    public string VoskModel(bool french) => Path.Combine(root, "vosk", VoskModels[french]);

    /// <summary>Piper et la voix sont présents.</summary>
    public bool HasPiper(PiperVoice voice) => File.Exists(PiperExe) && File.Exists(VoiceModel(voice)) && File.Exists(VoiceModel(voice) + ".json");

    /// <summary>Vosk et le modèle de la langue sont présents.</summary>
    public bool HasVosk(bool french) => File.Exists(VoskLibrary) && Directory.Exists(VoskModel(french));

    /// <summary>Fichiers manquants de Piper et de la voix.</summary>
    public IReadOnlyList<SpeechAsset> MissingPiper(PiperVoice voice) =>
        [.. new[] { new SpeechAsset(new Uri(PiperUrl), "", IsZip: true) }.Where(_ => !File.Exists(PiperExe))
            .Concat(voice.Assets.Where(asset => !File.Exists(Path.Combine(root, asset.RelativePath))))];

    /// <summary>Fichiers manquants de Vosk et du modèle de la langue.</summary>
    public IReadOnlyList<SpeechAsset> MissingVosk(bool french)
    {
        List<SpeechAsset> missing = [];
        if (!File.Exists(VoskLibrary))
            missing.Add(new SpeechAsset(new Uri(VoskUrl), "vosk", IsZip: true));
        if (!Directory.Exists(VoskModel(french)))
            missing.Add(new SpeechAsset(new Uri($"https://alphacephei.com/vosk/models/{VoskModels[french]}.zip"), "vosk", IsZip: true));
        return missing;
    }

    /// <summary>
    /// Télécharge les fichiers un par un ; une archive est extraite dans le dossier indiqué puis supprimée. Avancement global
    /// de 0 à 1.
    /// </summary>
    public async Task InstallAsync(HttpClient http, IReadOnlyList<SpeechAsset> assets, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        for (var index = 0; index < assets.Count; index++)
        {
            var asset = assets[index];
            var first = index;
            var step = new StepProgress(value => progress?.Report((first + value) / assets.Count));
            var target = Path.Combine(root, asset.RelativePath);
            var file = asset.IsZip ? Path.Combine(root, Path.GetFileName(asset.Url.LocalPath)) : target;
            var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("HAICtor", "1"));
            await HttpDownload.SaveAsync(http, request, file, 0, step, cancellationToken).ConfigureAwait(false);
            if (asset.IsZip)
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(file, target, overwriteFiles: true), cancellationToken).ConfigureAwait(false);
                File.Delete(file);
            }
        }
        progress?.Report(1);
    }

    /// <summary>Avancement d'un fichier reporté tout de suite dans l'avancement global (Progress&lt;T&gt; le différerait).</summary>
    private sealed class StepProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
