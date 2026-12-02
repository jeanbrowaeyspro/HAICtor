using System.Security.Cryptography;
using HAICtor.Core.Diff;

namespace HAICtor.Core.Extensions;

/// <summary>
/// Surveille la liste des plugins installés de chaque dossier de config de Claude Code
/// (<c>plugins\installed_plugins.json</c>) : plugin installé, mis à jour ou désinstallé hors de HAICtor (autre session,
/// terminal). <see cref="Changed"/> est levé avec le dossier de config, une fois les écritures finies
/// (<see cref="SettleDelay"/>), seulement si le contenu du fichier a changé.
/// </summary>
public sealed class PluginInstallWatcher : IDisposable
{
    public const string FileName = "installed_plugins.json";

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _disposed;

    /// <summary>Attente après la dernière écriture avant de relire le fichier.</summary>
    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Plugins installés changés dans ce dossier de config (levé hors du fil de l'interface).</summary>
    public event Action<string>? Changed;

    /// <summary>Surveille le dossier de config, s'il ne l'est pas déjà ; sans effet s'il n'a pas de dossier plugins.</summary>
    public void Watch(string configDirectory)
    {
        var folder = Path.Combine(configDirectory, "plugins");
        lock (_lock)
        {
            if (_disposed || _entries.ContainsKey(configDirectory) || !Directory.Exists(folder))
                return;
            var entry = new Entry(configDirectory, Hash(Path.Combine(folder, FileName)));
            entry.Watcher = new FolderWatcher(folder, SettleDelay, FileName, includeSubdirectories: false);
            entry.Watcher.Changed += (_, _) => Check(entry);
            _entries.Add(configDirectory, entry);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var entry in _entries.Values)
                entry.Watcher?.Dispose();
            _entries.Clear();
        }
    }

    private void Check(Entry entry)
    {
        var file = Path.Combine(entry.ConfigDirectory, "plugins", FileName);
        var hash = Hash(file);
        // Fichier encore ouvert par Claude Code : relu plus tard.
        if (hash is null && File.Exists(file))
        {
            entry.Watcher?.Schedule();
            return;
        }
        lock (_lock)
        {
            if (_disposed || hash is null || hash == entry.Hash)
                return;
            entry.Hash = hash;
        }
        Changed?.Invoke(entry.ConfigDirectory);
    }

    /// <summary>Empreinte du contenu du fichier, null s'il est absent ou en cours d'écriture.</summary>
    private static string? Hash(string file)
    {
        try
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class Entry(string configDirectory, string? hash)
    {
        public string ConfigDirectory { get; } = configDirectory;
        public string? Hash { get; set; } = hash;
        public FolderWatcher? Watcher { get; set; }
    }
}
