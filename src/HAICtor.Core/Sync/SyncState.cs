using HAICtor.Core.Storage;

namespace HAICtor.Core.Sync;

/// <summary>
/// État de la synchronisation propre au poste : dépôt choisi, activation, dernière synchronisation, empreintes des
/// fichiers lors de la dernière synchronisation (base du calcul de ce qui a changé de chaque côté), conflits en cours.
/// Ne contient jamais de jeton : l'identification reste dans le stockage de GitHub CLI.
/// </summary>
public sealed class SyncState
{
    public bool Enabled { get; set; } = true;

    /// <summary>Dépôt GitHub "propriétaire/nom", null tant qu'aucun n'est choisi.</summary>
    public string? Repository { get; set; }

    public DateTime? LastSync { get; set; }

    /// <summary>Empreinte SHA-256 de chaque fichier lors de la dernière synchronisation réussie, par clé du dépôt.</summary>
    public Dictionary<string, string> Base { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fichiers modifiés des deux côtés depuis la dernière synchronisation : rien n'a été écrasé.</summary>
    public List<string> Conflicts { get; set; } = [];

    public static string FileOf(string syncDirectory) => Path.Combine(syncDirectory, "state.json");

    public static SyncState Load(string syncDirectory)
    {
        var state = JsonFile.Load(FileOf(syncDirectory), () => new SyncState());
        state.Base = new Dictionary<string, string>(state.Base, StringComparer.OrdinalIgnoreCase);
        return state;
    }

    public void Save(string syncDirectory) => JsonFile.Save(FileOf(syncDirectory), this);
}
