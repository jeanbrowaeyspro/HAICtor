using HAICtor.Core.Providers.Common;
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
    private readonly CommonSource? _source;

    private MemoryScope(IReadOnlyList<MemoryFile> fixedFiles, string? memoryFolder, IReadOnlyList<WatchedFolder> watched,
        CommonSource? source = null)
    {
        _fixedFiles = fixedFiles;
        _memoryFolder = memoryFolder;
        _source = source;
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

    /// <summary>
    /// Utilisateur : HAICtor.md et règles de la source commune des agents si elle existe, CLAUDE.md du dossier de config
    /// de Claude Code, puis la mémoire commune.
    /// </summary>
    public static MemoryScope ForUser(string configDirectory, CommonSource? source = null) =>
        new([new MemoryFile(Path.Combine(configDirectory, "CLAUDE.md"), "CLAUDE.md", false)], source?.MemoryDirectory,
            [new WatchedFolder(configDirectory, false), .. source is null ? Array.Empty<WatchedFolder>() : [new WatchedFolder(source.Directory, true)]],
            source);

    /// <summary>Fichiers présents, dans l'ordre d'affichage.</summary>
    public IReadOnlyList<MemoryFile> ListFiles()
    {
        var files = new List<MemoryFile>();
        if (_source is { Exists: true })
        {
            files.Add(new MemoryFile(_source.InstructionsFile, CommonSource.InstructionsName, false));
            files.AddRange(_source.Rules().Select(rule => new MemoryFile(rule, Path.GetRelativePath(_source.Directory, rule), false)));
        }
        files.AddRange(_fixedFiles.Where(file => File.Exists(file.Path)));
        if (_memoryFolder is not null && Directory.Exists(_memoryFolder))
        {
            files.AddRange(Directory.EnumerateFiles(_memoryFolder, "*.md", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(_memoryFolder, path))
                .OrderBy(name => !name.Equals(MemoryIndexName, StringComparison.OrdinalIgnoreCase))
                .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => new MemoryFile(Path.Combine(_memoryFolder, name), name, true)));
        }
        return files;
    }
}
