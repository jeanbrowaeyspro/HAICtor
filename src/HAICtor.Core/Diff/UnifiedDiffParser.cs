using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HAICtor.Core.Diff;

/// <summary>
/// Analyse la sortie de <c>git diff</c> (format unifié, préfixes a/ et b/) : un <see cref="FileDiff"/> par fichier,
/// lignes numérotées dans l'ancienne et la nouvelle version.
/// </summary>
public static partial class UnifiedDiffParser
{
    private const string NullPath = "/dev/null";

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkHeader();

    public static IReadOnlyList<FileDiff> Parse(string text)
    {
        var files = new List<FileDiff>();
        FileBuilder? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                current?.AddTo(files);
                current = new FileBuilder(line["diff --git ".Length..]);
            }
            else
            {
                current?.Read(line);
            }
        }
        current?.AddTo(files);
        return files;
    }

    /// <summary>Retire les guillemets et les échappements de git (\t, \", \\, octets en octal pour les caractères non ASCII).</summary>
    internal static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"')
            return path;
        var bytes = new List<byte>();
        for (var i = 1; i < path.Length - 1; i++)
        {
            var c = path[i];
            if (c != '\\' || i + 1 >= path.Length - 1)
            {
                var length = char.IsHighSurrogate(c) && i + 1 < path.Length - 1 ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(path.Substring(i, length)));
                i += length - 1;
                continue;
            }
            var next = path[++i];
            if (next is >= '0' and <= '7' && i + 2 < path.Length - 1)
            {
                bytes.Add((byte)Convert.ToInt32(path.Substring(i, 3), 8));
                i += 2;
                continue;
            }
            bytes.Add((byte)(next switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                'a' => '\a',
                'b' => '\b',
                'f' => '\f',
                'v' => '\v',
                _ => next,
            }));
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>Chemin d'une ligne ---/+++ ou rename : guillemets retirés, préfixe a/ ou b/ enlevé, null pour /dev/null.</summary>
    private static string? CleanPath(string value, bool hasPrefix)
    {
        var tab = value.IndexOf('\t');
        if (tab >= 0 && !value.StartsWith('"'))
            value = value[..tab];
        var path = Unquote(value);
        if (path == NullPath)
            return null;
        return hasPrefix && path.Length > 2 && path[1] == '/' ? path[2..] : path;
    }

    /// <summary>Fichier en cours de lecture : en-têtes puis blocs.</summary>
    private sealed class FileBuilder(string header)
    {
        private readonly List<DiffLine> _lines = [];
        private string? _oldPath;
        private string? _newPath;
        private bool _oldIsNull;
        private bool _newIsNull;
        private bool _renamed;
        private bool _binary;
        private int _oldNumber;
        private int _newNumber;
        private int _oldLeft;
        private int _newLeft;

        public void Read(string line)
        {
            if (line.StartsWith("@@", StringComparison.Ordinal) && HunkHeader().Match(line) is { Success: true } match)
            {
                _oldNumber = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                _newNumber = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                _oldLeft = Count(match.Groups[2]);
                _newLeft = Count(match.Groups[4]);
                _lines.Add(new DiffLine(DiffLineKind.Hunk, line));
                return;
            }
            if (_oldLeft > 0 || _newLeft > 0 || line.StartsWith('\\'))
            {
                ReadHunkLine(line);
                return;
            }
            ReadHeader(line);
        }

        /// <summary>Nombre de lignes annoncé par l'en-tête du bloc (1 quand il est omis).</summary>
        private static int Count(Group group) =>
            group.Success ? int.Parse(group.Value, CultureInfo.InvariantCulture) : 1;

        private void ReadHunkLine(string line)
        {
            // Une ligne vide est une ligne de contexte dont l'espace initiale a été retirée.
            var text = line.Length == 0 ? "" : line[1..];
            switch (line.Length == 0 ? ' ' : line[0])
            {
                case ' ':
                    _lines.Add(new DiffLine(DiffLineKind.Context, text, _oldNumber++, _newNumber++));
                    _oldLeft--;
                    _newLeft--;
                    break;
                case '+':
                    _lines.Add(new DiffLine(DiffLineKind.Added, text, null, _newNumber++));
                    _newLeft--;
                    break;
                case '-':
                    _lines.Add(new DiffLine(DiffLineKind.Removed, text, _oldNumber++));
                    _oldLeft--;
                    break;
                case '\\':
                    _lines.Add(new DiffLine(DiffLineKind.Note, line[2..]));
                    break;
            }
        }

        private void ReadHeader(string line)
        {
            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                _oldPath = CleanPath(line[4..], hasPrefix: true);
                _oldIsNull = _oldPath is null;
            }
            else if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                _newPath = CleanPath(line[4..], hasPrefix: true);
                _newIsNull = _newPath is null;
            }
            else if (line.StartsWith("rename from ", StringComparison.Ordinal))
            {
                _renamed = true;
                _oldPath = CleanPath(line["rename from ".Length..], hasPrefix: false);
            }
            else if (line.StartsWith("rename to ", StringComparison.Ordinal))
            {
                _renamed = true;
                _newPath = CleanPath(line["rename to ".Length..], hasPrefix: false);
            }
            else if (line.StartsWith("new file mode", StringComparison.Ordinal))
            {
                _oldIsNull = true;
            }
            else if (line.StartsWith("deleted file mode", StringComparison.Ordinal))
            {
                _newIsNull = true;
            }
            else if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line == "GIT binary patch")
            {
                _binary = true;
            }
        }

        public void AddTo(List<FileDiff> files)
        {
            var (headerOld, headerNew) = SplitHeader(header);
            var oldPath = _oldPath ?? headerOld;
            var newPath = _newPath ?? headerNew;
            var change = _oldIsNull ? FileChangeKind.Added
                : _newIsNull ? FileChangeKind.Deleted
                : _renamed || (oldPath is not null && newPath is not null && oldPath != newPath) ? FileChangeKind.Renamed
                : FileChangeKind.Modified;
            var path = (change == FileChangeKind.Deleted ? oldPath ?? newPath : newPath ?? oldPath) ?? "";
            files.Add(new FileDiff(
                path,
                change,
                _lines,
                _binary ? DiffBody.Binary : DiffBody.Text,
                change == FileChangeKind.Renamed ? oldPath : null));
        }

        /// <summary>Chemins de la ligne "diff --git a/x b/y" : seul recours pour un fichier binaire ou un changement de mode.</summary>
        private static (string? Old, string? New) SplitHeader(string value)
        {
            if (value.StartsWith('"'))
            {
                var end = value.IndexOf("\" ", 1, StringComparison.Ordinal);
                if (end < 0)
                    return (null, null);
                return (CleanPath(value[..(end + 1)], true), CleanPath(value[(end + 2)..], true));
            }
            if (value.EndsWith('"'))
            {
                var start = value.LastIndexOf(" \"", StringComparison.Ordinal);
                if (start < 0)
                    return (null, null);
                return (CleanPath(value[..start], true), CleanPath(value[(start + 1)..], true));
            }
            // Sans guillemets, les deux chemins sont identiques hors renommage : "a/X b/X".
            if (value.Length >= 5 && (value.Length - 5) % 2 == 0)
            {
                var length = (value.Length - 5) / 2;
                var first = value.Substring(2, length);
                var second = value.Substring(length + 5, length);
                if (first == second)
                    return (first, second);
            }
            return (null, null);
        }
    }
}
