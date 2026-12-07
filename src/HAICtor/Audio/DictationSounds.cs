using System.Media;
using HAICtor.Core.Chat;
using HAICtor.Core.Speech;

namespace HAICtor.Audio;

/// <summary>
/// Sons de la dictée (Ressources\dictation-*.wav, générés par make_dictation_sounds.py) : début réel de l'écoute, fin de
/// l'écoute, échec du démarrage. Joués seulement si le réglage les demande, au volume réglé.
/// </summary>
public sealed class DictationSounds(Func<bool> enabled, Func<int> volume) : IDisposable
{
    private readonly Dictionary<DictationCue, (int Volume, SoundPlayer Player)> _players = [];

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
            Player(cue, volume()).Play();
    }

    /// <summary>Joue un son au volume donné, sans regarder le réglage (essai depuis les Paramètres).</summary>
    public void Preview(DictationCue cue, int level) => Player(cue, level).Play();

    /// <summary>Lecteur du son au volume demandé, refait seulement quand le volume change.</summary>
    private SoundPlayer Player(DictationCue cue, int level)
    {
        if (_players.TryGetValue(cue, out var current) && current.Volume == level)
            return current.Player;
        if (current.Player is { } old)
        {
            old.Stream?.Dispose();
            old.Dispose();
        }
        using var source = EmbeddedSound.Open(NameOf(cue));
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        var player = new SoundPlayer(new MemoryStream(WaveVolume.Apply(copy.ToArray(), level)));
        _players[cue] = (level, player);
        return player;
    }

    public void Dispose()
    {
        foreach (var (_, player) in _players.Values)
        {
            player.Stream?.Dispose();
            player.Dispose();
        }
        _players.Clear();
    }
}
