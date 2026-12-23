namespace HAICtor.Core.Providers.Common;

/// <summary>
/// Fichier d'un agent changé par HAICtor : <paramref name="HadOriginal"/>, une copie d'origine est gardée ;
/// <paramref name="WrittenHash"/>, empreinte de ce que HAICtor a écrit (null : fichier retiré).
/// </summary>
public sealed record ManagedFile(string Agent, string Path, bool HadOriginal, string? WrittenHash);

/// <summary>Activation de la source commune, propre au poste, et fichiers à rétablir à la désactivation.</summary>
public sealed class CommonSourceState
{
    public bool Enabled { get; set; }

    /// <summary>Dossier de la proposition de découpage en attente de validation, null sans proposition.</summary>
    public string? Proposal { get; set; }

    public List<ManagedFile> Files { get; set; } = [];
}
