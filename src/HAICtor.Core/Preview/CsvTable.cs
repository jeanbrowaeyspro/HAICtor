using System.Text;

namespace HAICtor.Core.Preview;

/// <summary>
/// Tableau lu dans un fichier CSV : séparateur deviné sur la première ligne (point-virgule, virgule ou tabulation),
/// champs entre guillemets avec guillemets doublés et sauts de ligne, première ligne en en-tête.
/// </summary>
public sealed record CsvTable(IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows, int TotalRows)
{
    /// <summary>Lignes gardées au plus pour l'affichage.</summary>
    public const int MaxRows = 5000;

    /// <summary>Lignes non montrées au-delà de <see cref="MaxRows"/>.</summary>
    public int HiddenRows => TotalRows - Rows.Count;

    public static CsvTable Parse(string text, char? separator = null)
    {
        var records = Records(text, separator ?? Separator(text));
        if (records.Count == 0)
            return new CsvTable([], [], 0);
        var columns = records.Max(record => record.Count);
        var header = Pad(records[0], columns, index => $"{index + 1}");
        var rows = records.Skip(1).Take(MaxRows).Select(record => Pad(record, columns, _ => "")).ToList();
        return new CsvTable(header, rows, records.Count - 1);
    }

    /// <summary>Séparateur le plus présent hors guillemets sur la première ligne ; virgule par défaut.</summary>
    internal static char Separator(string text)
    {
        char[] candidates = [';', ',', '\t'];
        var counts = new int[candidates.Length];
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
                quoted = !quoted;
            else if (!quoted && c is '\n' or '\r')
                break;
            else if (!quoted && Array.IndexOf(candidates, c) is var index and >= 0)
                counts[index]++;
        }
        var best = Array.IndexOf(counts, counts.Max());
        return counts[best] > 0 ? candidates[best] : ',';
    }

    private static List<List<string>> Records(string text, char separator)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var fieldStarted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                    field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                    field.Append(text[++i]);
                else
                    quoted = false;
            }
            else if (c == '"' && field.Length == 0)
            {
                quoted = true;
                fieldStarted = true;
            }
            else if (c == separator)
            {
                record.Add(field.ToString());
                field.Clear();
                fieldStarted = true;
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                EndRecord();
            }
            else
            {
                field.Append(c);
                fieldStarted = true;
            }
        }
        EndRecord();
        return records;

        void EndRecord()
        {
            if (fieldStarted || field.Length > 0 || record.Count > 0)
            {
                record.Add(field.ToString());
                records.Add(record);
            }
            record = [];
            field.Clear();
            fieldStarted = false;
        }
    }

    private static List<string> Pad(List<string> record, int columns, Func<int, string> filler)
    {
        var padded = new List<string>(columns);
        for (var i = 0; i < columns; i++)
            padded.Add(i < record.Count && (record[i].Length > 0 || filler(i).Length == 0) ? record[i] : filler(i));
        return padded;
    }
}
