using HAICtor.Core.Diff;

namespace HAICtor.Core.Preview;

/// <summary>
/// Lignes non commitées d'un fichier Markdown, situées dans son texte actuel : lignes ajoutées ou modifiées (de 0) et
/// lignes supprimées, rangées devant la ligne actuelle qui les suit (le nombre de lignes du texte : en fin de fichier).
/// </summary>
public sealed class MarkdownChanges
{
    private MarkdownChanges(HashSet<int> added, Dictionary<int, IReadOnlyList<string>> removed, int removedCount)
    {
        Added = added;
        Removed = removed;
        RemovedCount = removedCount;
    }

    public IReadOnlySet<int> Added { get; }

    public IReadOnlyDictionary<int, IReadOnlyList<string>> Removed { get; }

    public int AddedCount => Added.Count;

    public int RemovedCount { get; }

    /// <summary>
    /// Modifications d'un fichier suivi par git ; null sans diff texte, ou pour un fichier nouveau dont tout le texte
    /// serait marqué.
    /// </summary>
    public static MarkdownChanges? From(FileDiff? diff)
    {
        if (diff is null || diff.Body != DiffBody.Text || diff.Change is FileChangeKind.Added or FileChangeKind.Untracked or FileChangeKind.Deleted)
            return null;
        var added = new HashSet<int>();
        var removed = new Dictionary<int, IReadOnlyList<string>>();
        var pending = new List<string>();
        var removedCount = 0;
        var lastNew = 0;

        void Flush(int anchor)
        {
            if (pending.Count == 0)
                return;
            removed[anchor] = removed.TryGetValue(anchor, out var before) ? [.. before, .. pending] : pending.ToList();
            pending.Clear();
        }

        foreach (var line in diff.Lines)
        {
            switch (line.Kind)
            {
                case DiffLineKind.Removed:
                    pending.Add(line.Text);
                    removedCount++;
                    break;
                case DiffLineKind.Context or DiffLineKind.Added when line.NewNumber is { } number:
                    Flush(number - 1);
                    lastNew = number;
                    if (line.Kind == DiffLineKind.Added)
                        added.Add(number - 1);
                    break;
                case DiffLineKind.Hunk:
                    Flush(lastNew);
                    break;
            }
        }
        Flush(lastNew);
        return added.Count == 0 && removedCount == 0 ? null : new MarkdownChanges(added, removed, removedCount);
    }
}
