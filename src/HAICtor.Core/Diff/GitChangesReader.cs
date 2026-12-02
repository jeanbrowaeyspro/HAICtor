using System.Collections.Concurrent;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Diff;

/// <summary>Résultat d'une lecture des modifications d'un dossier.</summary>
public enum ChangesState
{
    /// <summary>Aucune lecture encore faite.</summary>
    Loading,
    NoFolder,
    GitMissing,
    NotRepository,
    Clean,
    Changed,
    Failed,
}

/// <summary>Modifications lues : état, fichiers modifiés, message de git en cas d'échec.</summary>
public sealed record ChangesResult(ChangesState State, IReadOnlyList<FileDiff> Files, string Message = "")
{
    public static ChangesResult Of(ChangesState state, string message = "") => new(state, [], message);
}

/// <summary>
/// Lit par git, sans fenêtre, les modifications non commitées d'un dossier de travail : fichiers suivis (indexés ou
/// non, par rapport au dernier commit) et fichiers non suivis (hors fichiers ignorés), limités au dossier et à ses
/// sous-dossiers, chemins relatifs à ce dossier (<see cref="GitProcess"/>).
/// </summary>
public sealed class GitChangesReader(IProcessRunner runner, ExecutableLocator locator)
{
    /// <summary>Taille au-delà de laquelle un fichier non suivi n'est pas affiché.</summary>
    public const long MaxUntrackedBytes = 1024 * 1024;

    /// <summary>Arbre vide de git : base du diff d'un dépôt sans commit.</summary>
    private static readonly string[] EmptyTreeArguments = ["hash-object", "-t", "tree", "--stdin"];

    private readonly GitProcess _git = new(runner, locator);
    private readonly ConcurrentDictionary<string, (long Length, DateTime WrittenAt, FileDiff Diff)> _untracked = new(StringComparer.OrdinalIgnoreCase);

    public static GitChangesReader CreateDefault() => new(ExternalTools.Shared.Runner, ExternalTools.Shared.Locator);

    public async Task<ChangesResult> ReadAsync(string workingDirectory, CancellationToken cancellation = default)
    {
        if (!Directory.Exists(workingDirectory))
            return ChangesResult.Of(ChangesState.NoFolder);
        if (!_git.Exists)
            return ChangesResult.Of(ChangesState.GitMissing);

        var inside = await RunAsync(workingDirectory, ["rev-parse", "--is-inside-work-tree"], cancellation);
        if (!inside.Succeeded || inside.Output.Trim() != "true")
            return ChangesResult.Of(ChangesState.NotRepository);

        var head = await RunAsync(workingDirectory, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellation);
        var baseCommit = head.Succeeded ? "HEAD" : (await RunAsync(workingDirectory, EmptyTreeArguments, cancellation)).Output.Trim();

        var diff = await RunAsync(workingDirectory,
            ["diff", baseCommit, "--relative", "--no-color", "--no-ext-diff", "--find-renames", "--src-prefix=a/", "--dst-prefix=b/"], cancellation);
        if (!diff.Succeeded)
            return Failure(diff);
        var untracked = await RunAsync(workingDirectory, ["ls-files", "--others", "--exclude-standard", "-z"], cancellation);
        if (!untracked.Succeeded)
            return Failure(untracked);

        var files = UnifiedDiffParser.Parse(diff.Output).ToList();
        var untrackedPaths = untracked.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        files.AddRange(untrackedPaths.Select(path => ReadUntrackedCached(workingDirectory, path)));
        foreach (var gone in _untracked.Keys.Where(key => key.StartsWith(workingDirectory + "|", StringComparison.OrdinalIgnoreCase))
            .Except(untrackedPaths.Select(path => CacheKey(workingDirectory, path)), StringComparer.OrdinalIgnoreCase).ToList())
            _untracked.TryRemove(gone, out _);
        files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return new ChangesResult(files.Count == 0 ? ChangesState.Clean : ChangesState.Changed, files);
    }

    /// <summary>
    /// Fichier non suivi, relu seulement quand sa taille ou sa date d'écriture a changé : un rafraîchissement ne relit
    /// pas, ne découpe pas et n'analyse pas à nouveau chaque fichier non suivi.
    /// </summary>
    internal FileDiff ReadUntrackedCached(string workingDirectory, string path)
    {
        var key = CacheKey(workingDirectory, path);
        FileInfo info;
        try
        {
            info = new FileInfo(FullPath(workingDirectory, path));
            if (_untracked.TryGetValue(key, out var cached) && cached.Length == info.Length && cached.WrittenAt == info.LastWriteTimeUtc)
                return cached.Diff;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReadUntracked(workingDirectory, path);
        }
        var diff = ReadUntracked(workingDirectory, path);
        _untracked[key] = (info.Length, info.LastWriteTimeUtc, diff);
        return diff;
    }

    /// <summary>Un même chemin relatif peut venir de deux dossiers de travail (dépôt et sous-dossier) : la clé garde les deux.</summary>
    private static string CacheKey(string workingDirectory, string path) => workingDirectory + "|" + path;

    private static string FullPath(string workingDirectory, string path) =>
        Path.Combine(workingDirectory, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Fichier non suivi : toutes ses lignes ajoutées, comme le donnerait git diff --no-index.</summary>
    internal static FileDiff ReadUntracked(string workingDirectory, string path)
    {
        var fullPath = FullPath(workingDirectory, path);
        byte[] bytes;
        try
        {
            if (new FileInfo(fullPath).Length > MaxUntrackedBytes)
                return new FileDiff(path, FileChangeKind.Untracked, [], DiffBody.TooLarge);
            bytes = File.ReadAllBytes(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileDiff(path, FileChangeKind.Untracked, []);
        }
        if (FileContent.IsBinary(bytes))
            return new FileDiff(path, FileChangeKind.Untracked, [], DiffBody.Binary);

        var text = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('﻿');
        var content = text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();
        if (content.Count > 0 && content[^1].Length == 0)
            content.RemoveAt(content.Count - 1);
        var lines = new List<DiffLine>();
        if (content.Count > 0)
            lines.Add(new DiffLine(DiffLineKind.Hunk, $"@@ -0,0 +1,{content.Count} @@"));
        lines.AddRange(content.Select((line, index) => new DiffLine(DiffLineKind.Added, line, null, index + 1)));
        return new FileDiff(path, FileChangeKind.Untracked, lines);
    }

    private static ChangesResult Failure(ProcessResult result) =>
        ChangesResult.Of(ChangesState.Failed, result.FailureMessage("git"));

    private Task<ProcessResult> RunAsync(string workingDirectory, IEnumerable<string> arguments, CancellationToken cancellation) =>
        _git.RunAsync(workingDirectory, arguments, cancellation);
}
