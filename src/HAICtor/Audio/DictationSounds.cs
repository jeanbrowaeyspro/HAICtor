using HAICtor.Core.Chat;

namespace HAICtor.Audio;

/// <summary>
/// Sons de la dictée (Ressources\dictation-*.wav, générés par make_dictation_sounds.py) : début réel de l'écoute, fin de
/// l'écoute, échec du démarrage. Joués seulement si le réglage les demande.
/// </summary>
public sealed class DictationSounds(Func<bool> enabled) : IDisposable
{
    private readonly Dictionary<DictationCue, EmbeddedSound> _sounds = Enum.GetValues<DictationCue>().ToDictionary(cue => cue, cue => new EmbeddedSound(NameOf(cue)));

    /// <summary>Nom du son d'un moment de la dictée.</summary>
    public static string NameOf(DictationCue cue) => "dictation-" + cue switch
    {
        DictationCue.Started => "start",
        DictationCue.Stopped => "stop",
        _ => "fail",
    };

    public void Play(DictationCue cue)
    {
        if (enabled())
            _sounds[cue].Play();
    }

    public void Dispose()
    {
        foreach (var sound in _sounds.Values)
            sound.Dispose();
    }
}
