using System.Text;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Lecture incrémentale d'un fichier .jsonl en cours d'écriture : chaque appel rend les lignes complètes ajoutées
/// depuis le précédent. Une dernière ligne sans fin de ligne est gardée jusqu'à ce qu'elle soit complète.
/// </summary>
public sealed class TranscriptTailReader(string path)
{
    private const int BufferSize = 64 * 1024;

    private readonly MemoryStream _pending = new();
    private long _offset;

    public string Path { get; } = path;

    /// <summary>Le fichier a raccourci (réécrit ou remplacé) : la lecture est repartie du début.</summary>
    public bool Restarted { get; private set; }

    /// <summary>Vrai dès qu'une partie du fichier a été lue.</summary>
    public bool HasRead => _offset > 0;

    /// <summary>Lignes complètes ajoutées depuis le dernier appel ; vide si le fichier n'existe pas.</summary>
    public IReadOnlyList<string> ReadNewLines()
    {
        Restarted = false;
        var lines = new List<string>();
        FileStream stream;
        try
        {
            stream = SharedFile.OpenRead(Path, FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return lines;
        }

        using (stream)
        {
            if (stream.Length < _offset)
            {
                _offset = 0;
                _pending.SetLength(0);
                Restarted = true;
            }
            if (stream.Length == _offset)
                return lines;

            stream.Position = _offset;
            var buffer = new byte[BufferSize];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                _offset += read;
                Split(buffer.AsSpan(0, read), lines);
            }
        }
        return lines;
    }

    /// <summary>Découpe aux fins de ligne ; le reste sans fin de ligne attend la lecture suivante.</summary>
    private void Split(ReadOnlySpan<byte> data, List<string> lines)
    {
        int newLine;
        while ((newLine = data.IndexOf((byte)'\n')) >= 0)
        {
            _pending.Write(data[..newLine]);
            var line = Encoding.UTF8.GetString(_pending.GetBuffer(), 0, (int)_pending.Length).TrimEnd('\r');
            _pending.SetLength(0);
            if (line.Length > 0)
                lines.Add(line);
            data = data[(newLine + 1)..];
        }
        _pending.Write(data);
    }
}
