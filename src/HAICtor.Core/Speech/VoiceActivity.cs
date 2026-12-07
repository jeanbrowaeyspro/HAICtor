namespace HAICtor.Core.Speech;

/// <summary>
/// Parole ou silence au micro, d'après l'énergie de chaque bloc de son (PCM 16 bits) comparée au bruit de fond, qui
/// s'adapte au niveau ambiant.
/// </summary>
public sealed class VoiceActivity
{
    /// <summary>Niveau en dessous duquel tout est silence, même dans une pièce très calme.</summary>
    public const double MinimumLevel = 300;

    /// <summary>Rapport au bruit de fond à partir duquel le bloc est de la parole.</summary>
    public const double SpeechRatio = 3;

    private double _floor = MinimumLevel / SpeechRatio;

    /// <summary>Parole entendue dans le dernier bloc.</summary>
    public bool Speaking { get; private set; }

    /// <summary>Analyse un bloc ; vrai si l'état parole / silence a changé.</summary>
    public bool Update(ReadOnlySpan<byte> pcm)
    {
        var level = Level(pcm);
        var speaking = level > Math.Max(MinimumLevel, _floor * SpeechRatio);
        // Hors parole le bruit de fond suit vite le niveau. Pendant la parole il monte très lentement : un bruit continu
        // (ventilateur) finit en bruit de fond au bout d'une vingtaine de secondes, une phrase ne le déplace presque pas.
        _floor = level < _floor ? 0.8 * _floor + 0.2 * level
            : speaking ? 0.998 * _floor + 0.002 * level
            : 0.98 * _floor + 0.02 * level;
        if (speaking == Speaking)
            return false;
        Speaking = speaking;
        return true;
    }

    /// <summary>Niveau efficace (RMS) d'un bloc PCM 16 bits.</summary>
    public static double Level(ReadOnlySpan<byte> pcm)
    {
        var count = pcm.Length / 2;
        if (count == 0)
            return 0;
        double sum = 0;
        for (var index = 0; index < count; index++)
        {
            double sample = (short)(pcm[2 * index] | pcm[2 * index + 1] << 8);
            sum += sample * sample;
        }
        return Math.Sqrt(sum / count);
    }
}
