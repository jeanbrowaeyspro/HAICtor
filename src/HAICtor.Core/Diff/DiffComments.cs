namespace HAICtor.Core.Diff;

/// <summary>Ligne commentée : fichier, côté (ligne supprimée ou non) et numéro dans ce côté.</summary>
public sealed record DiffCommentKey(string Path, bool Removed, int Number)
{
    public static DiffCommentKey? Of(string path, DiffLine line) =>
        line.IsCommentable && line.CommentNumber is { } number ? new(path, line.Kind == DiffLineKind.Removed, number) : null;
}

/// <summary>
/// Commentaires saisis dans la vue des modifications, conservés d'une relecture du diff à l'autre,
/// puis envoyés ensemble à Claude.
/// </summary>
public sealed class DiffCommentStore
{
    private readonly Dictionary<DiffCommentKey, string> _comments = [];

    /// <summary>Un commentaire a été ajouté, modifié, retiré, ou tous ont été effacés.</summary>
    public event EventHandler? Changed;

    public int Count => _comments.Count;

    public string Get(DiffCommentKey key) => _comments.GetValueOrDefault(key, "");

    /// <summary>Enregistre le commentaire ; un texte vide le retire.</summary>
    public void Set(DiffCommentKey key, string text)
    {
        bool changed;
        if (string.IsNullOrWhiteSpace(text))
        {
            changed = _comments.Remove(key);
        }
        else
        {
            changed = !_comments.TryGetValue(key, out var old) || old != text;
            _comments[key] = text;
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        if (_comments.Count == 0)
            return;
        _comments.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Texte tapé dans le terminal : une ligne "chemin:ligne commentaire" par commentaire, triés par fichier puis
    /// par ligne. Un commentaire sur plusieurs lignes est remis sur une seule.
    /// </summary>
    public string Format() => string.Join("\n", _comments
        .OrderBy(pair => pair.Key.Path, StringComparer.OrdinalIgnoreCase)
        .ThenBy(pair => pair.Key.Number)
        .ThenBy(pair => pair.Key.Removed)
        .Select(pair => $"{pair.Key.Path}:{pair.Key.Number} {OneLine(pair.Value)}"));

    private static string OneLine(string text) =>
        string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
