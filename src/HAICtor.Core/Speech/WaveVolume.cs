using System.Buffers.Binary;
using System.Text;

namespace HAICtor.Core.Speech;

/// <summary>Volume d'un son WAV PCM 16 bits, appliqué aux échantillons (le volume de Windows n'est pas touché).</summary>
public static class WaveVolume
{
    /// <summary>Échantillons du bloc "data" multipliés par <paramref name="volume"/> / 100, bornés ; le fichier est modifié sur place.</summary>
    public static byte[] Apply(byte[] wave, int volume)
    {
        var factor = Math.Clamp(volume, 0, 100) / 100.0;
        if (factor >= 1 || wave.Length < 12 || Encoding.ASCII.GetString(wave, 0, 4) != "RIFF")
            return wave;
        var position = 12;
        while (position + 8 <= wave.Length)
        {
            var id = Encoding.ASCII.GetString(wave, position, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(position + 4)), (uint)(wave.Length - position - 8));
            if (id == "data")
            {
                var data = wave.AsSpan(position + 8, size - size % 2);
                for (var i = 0; i < data.Length; i += 2)
                {
                    var sample = BinaryPrimitives.ReadInt16LittleEndian(data[i..]);
                    BinaryPrimitives.WriteInt16LittleEndian(data[i..], (short)Math.Clamp(Math.Round(sample * factor), short.MinValue, short.MaxValue));
                }
                break;
            }
            position += 8 + size + size % 2;
        }
        return wave;
    }
}
