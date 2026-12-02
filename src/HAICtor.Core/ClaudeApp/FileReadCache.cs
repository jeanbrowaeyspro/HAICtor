namespace HAICtor.Core.ClaudeApp;

/// <summary>
/// Ce qui a été tiré de chaque fichier, relu seulement quand sa date d'écriture ou sa taille a changé. Utilisable depuis
/// plusieurs fils : la lecture en arrière-plan du dossier de l'application et le renommage sur le fil de l'interface.
/// </summary>
internal sealed class FileReadCache<T>(Func<string, T> read)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTime WrittenAt, long Length, T Value)> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    public T Get(FileInfo file)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(file.FullName, out var cached)
                || cached.WrittenAt != file.LastWriteTimeUtc
                || cached.Length != file.Length)
            {
                cached = (file.LastWriteTimeUtc, file.Length, read(file.FullName));
                _entries[file.FullName] = cached;
            }
            return cached.Value;
        }
    }

    /// <summary>Oublie les fichiers qui ne sont pas dans <paramref name="kept"/>.</summary>
    public void KeepOnly(IReadOnlySet<string> kept)
    {
        lock (_gate)
        {
            foreach (var gone in _entries.Keys.Where(k => !kept.Contains(k)).ToList())
                _entries.Remove(gone);
        }
    }
}
