using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Memory;

/// <summary>Fichier affiché : chemin complet et nom lisible ; <see cref="InMemoryFolder"/> range le fichier sous le nœud "Mémoire".</summary>
public sealed record MemoryFile(string Path, string Label, bool InMemoryFolder);

/// <summary>
/// Fichiers d'instructions et de mémoire à afficher, et dossiers à surveiller pour les relire :
/// projet (CLAUDE.md du dossier de travail et mémoire du projet) ou utilisateur (CLAUDE.md global).
/// </summary>
public sealed class MemoryScope
{
    public const string MemoryIndexName = "MEMORY.md";

    private readonly IReadOnlyList<MemoryFile> _fixedFiles;
    private readonly string? _memoryFolder;

    private MemoryScope(IReadOnlyList<MemoryFile> fixedFiles, string? memoryFolder, IReadOnlyList<WatchedFolder> watched)
    {
        _fixedFiles = fixedFiles;
        _memoryFolder = memoryFolder;
        WatchedFolders = watched;
    }

    /// <summary>Dossier surveillé : fichiers .md, avec ou sans ses sous-dossiers.</summary>
    public sealed record WatchedFolder(string Path, bool IncludeSubdirectories);

    /// <summary>Dossiers dont un fichier .md modifié déclenche une relecture.</summary>
    public IReadOnlyList<WatchedFolder> WatchedFolders { get; }

    /// <summary>
    /// Projet : CLAUDE.md, .claude\CLAUDE.md et CLAUDE.local.md du dossier de travail, puis les fichiers .md du
    /// dossier memory du stockage du projet (&lt;projects&gt;\&lt;dossier encodé&gt;\memory), MEMORY.md en tête.
    /// </summary>
    public static MemoryScope ForProject(string workingDirectory, string projectsRoot)
    {
        var storage = Path.Combine(projectsRoot, TranscriptLocator.EncodeFolder(workingDirectory));
        var files = new[]
        {
            new MemoryFile(Path.Combine(workingDirectory, "CLAUDE.md"), "CLAUDE.md", false),
            new MemoryFile(Path.Combine(workingDirectory, ".claude", "CLAUDE.md"), Path.Combine(".claude", "CLAUDE.md"), false),
            new MemoryFile(Path.Combine(workingDirectory, "CLAUDE.local.md"), "CLAUDE.local.md", false),
        };
        // Le stockage du projet est suivi avec ses sous-dossiers : la création du dossier memory y est vue.
        return new MemoryScope(files, Path.Combine(storage, "memory"),
        [
            new WatchedFolder(workingDirectory, false),
            new WatchedFolder(Path.Combine(workingDirectory, ".claude"), false),
            new WatchedFolder(storage, true),
        ]);
    }

    /// <summary>Utilisateur : CLAUDE.md du dossier de config de Claude Code.</summary>
    public static MemoryScope ForUser(string configDirectory) =>
        new([new MemoryFile(Path.Combine(configDirectory, "CLAUDE.md"), "CLAUDE.md", false)], null,
            [new WatchedFolder(configDirectory, false)]);

    /// <summary>Fichiers présents, dans l'ordre d'affichage.</summary>
    public IReadOnlyList<MemoryFile> ListFiles()
    {
        var files = _fixedFiles.Where(file => File.Exists(file.Path)).ToList();
        if (_memoryFolder is not null && Directory.Exists(_memoryFolder))
        {
            files.AddRange(Directory.EnumerateFiles(_memoryFolder, "*.md")
                .Select(path => Path.GetFileName(path))
                .OrderBy(name => !name.Equals(MemoryIndexName, StringComparison.OrdinalIgnoreCase))
                .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => new MemoryFile(Path.Combine(_memoryFolder, name), name, true)));
        }
        return files;
    }
}
