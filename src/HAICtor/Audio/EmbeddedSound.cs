using System.Media;

namespace HAICtor.Audio;

/// <summary>Son WAV intégré aux ressources de HAICtor (Ressources\&lt;nom&gt;.wav), joué sans attendre sa fin.</summary>
public sealed class EmbeddedSound(string name) : IDisposable
{
    private SoundPlayer? _player;

    /// <summary>Son intégré <paramref name="name"/>, lu dans les ressources de HAICtor.</summary>
    public static Stream Open(string name) => typeof(EmbeddedSound).Assembly.GetManifestResourceStream($"HAICtor.{name}.wav")!;

    public void Play()
    {
        _player ??= new SoundPlayer(Open(name));
        _player.Play();
    }

    public void Dispose()
    {
        _player?.Stream?.Dispose();
        _player?.Dispose();
    }
}
